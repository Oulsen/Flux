using Flux.Audio;
using Flux.Beat;
using Flux.Hue;
using Flux.Midi;
using Flux.Rekordbox;
using Flux.Web.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Runtime.Versioning;
using Velopack;

namespace Flux.App;

/// <summary>
/// The host process, with the desktop shell around it. What it hosts can grow; the
/// executable that runs never changes.
///
/// The host is started and not run. The lights, the audio and the web server all live
/// in it and none of them need a window, so the process waits on the shell's message
/// loop instead, and the loop ends when the host is asked to stop. That order is what
/// lets the window close to the tray without taking the lights with it.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal static class Program {
  [STAThread]
  private static int Main(string[] args) {
    // First, ahead of the session and the window. Installing, updating and uninstalling
    // relaunch this executable with Velopack's own arguments, and Run serves those and
    // ends the process; a normal launch returns at once. A copy started for that must
    // not take the session from the one the user is running, nor open a window.
    VelopackApp.Build().Run();

    LaunchOptions launch = LaunchOptions.Parse(args);

    using SingleInstance instance = new SingleInstance();
    if(!instance.IsFirst) {
      instance.ShowFirst();
      return 0;
    }

    if(launch.Console) {
      ConsoleWindow.Open();
    }

    using FileLoggerProvider fileLog = new FileLoggerProvider(FluxPaths.Logs, DateTime.Now);
    ILogger startup = fileLog.CreateLogger("Flux.App");
    LogUnhandledFailures(startup, fileLog);

    ApplicationConfiguration.Initialize();

    WebApplication? started = StartHost(launch, fileLog, startup, instance);
    if(started is null) {
      return 1;
    }

    WebApplication app = started;
    Lazy<Task> stopped = StopHostOnce(app, startup);

    // The session is left before the stop, not after, for the reason the loop's own exit
    // leaves it first: a launch while the host stops has to be a real start. Here it
    // matters more, since this stop blocks the shell's thread, and a later copy that
    // found the session held would ask that thread to show a window it never gets to
    // and then leave, so End task followed by a relaunch would give no Flux at all.
    // Both callers are on this thread, which is the one that holds the session.
    void StopHost() {
      instance.Leave();
      stopped.Value.GetAwaiter().GetResult();
    }

#pragma warning disable CA2000 // Disposed by the using in RunShellThenStopHost, which the analyzer cannot follow across a call.
    ShellContext? shell = OpenShell(app, StopHost, stopped, launch, fileLog, startup, instance);
#pragma warning restore CA2000
    if(shell is null) {
      return 1;
    }

    // Taken before the container is disposed, and used after: a downloaded release is
    // applied only once everything above has stopped.
    UpdateService updates = app.Services.GetRequiredService<UpdateService>();

    RunShellThenStopHost(shell, app, stopped, instance);

    updates.ApplyOnExit();

    startup.LogInformation("Flux stopped.");

    return 0;
  }

  /// <summary>
  /// Puts every failure that would otherwise vanish into the log.
  ///
  /// Anything that escapes a thread-pool thread ends the process, and a window
  /// application has nowhere to print the reason. The log is the one record left, and
  /// it is flushed in the handler: logging only queues the line, and the process ends as
  /// soon as the handler returns, long before the writer would have got to it.
  /// </summary>
  private static void LogUnhandledFailures(ILogger startup, FileLoggerProvider fileLog) {
    AppDomain.CurrentDomain.UnhandledException += (_, e) => {
      startup.LogCritical(e.ExceptionObject as Exception, "Flux stopped on an unhandled exception.");
      fileLog.Dispose();
    };

    // A task nobody awaited that faulted is otherwise never heard of: the finalizer
    // reports it here, late and only once a collection happens to run, which is still
    // better than never.
    TaskScheduler.UnobservedTaskException += (_, e) => {
      startup.LogError(e.Exception, "A background task failed and nothing was waiting for it.");
      e.SetObserved();
    };

    // The same for the shell's own thread - a tray click, the window closing - where
    // WinForms would otherwise show its stock dialog with a Continue button and log
    // nothing. Logged and carried on from, as that dialog's Continue would: the lights
    // run on the host's threads, and a tray menu that threw once is no reason to cut them.
    Application.ThreadException += (_, e) =>
      startup.LogError(e.Exception, "The window or the tray failed on something it was doing.");
  }

  /// <summary>
  /// Builds and starts the host, or reports why it could not and returns null.
  /// </summary>
  private static WebApplication? StartHost(
    LaunchOptions launch,
    FileLoggerProvider fileLog,
    ILogger startup,
    SingleInstance instance) {
    WebApplication? app = null;

    try {
      app = BuildHost(launch, fileLog);

      // On the thread pool rather than this thread. Nothing has installed a UI
      // synchronization context yet, but blocking the one thread a later context
      // would post back to is how a startup deadlocks, and this costs nothing.
      Task.Run(app.StartFluxAsync).GetAwaiter().GetResult();

      return app;
    } catch(Exception ex) {
      startup.LogCritical(ex, "Flux could not start.");

      // Disposed before the message is shown, not after. Whatever did start - the audio
      // capture, the Link listener - would otherwise keep running behind a box nobody
      // has read yet, and a relaunch in the meantime would find this copy still holding
      // the session and quietly leave.
      if(app is not null) {
        Task.Run(() => app.DisposeAsync().AsTask()).GetAwaiter().GetResult();
      }

      instance.Leave();
      ReportStartupFailure(ex, fileLog.Path, launch.Console);

      return null;
    }
  }

  /// <summary>
  /// The host's stop, run once whoever asks first: the shell when the session ends, which
  /// has to wait for it there, or Main when the loop has ended. Off the calling thread for
  /// the reason the start was: the shell's synchronization context is installed there, and
  /// a continuation posted to a loop that is blocked or has ended would never run.
  ///
  /// A stop that fails is logged here and not rethrown, because both callers are on
  /// the way out: rethrown, it would escape a window message in the middle of the
  /// session ending, or skip the dispose after it and end the process on a crash that
  /// says nothing more than the log already does. A service that threw or overran
  /// the shutdown timeout has stopped as far as it ever will.
  /// </summary>
  private static Lazy<Task> StopHostOnce(WebApplication app, ILogger startup) {
    return new Lazy<Task>(() => Task.Run(async () => {
      try {
        await app.StopAsync().ConfigureAwait(false);
      } catch(Exception ex) {
        startup.LogError(ex, "Flux did not stop cleanly.");
      }
    }));
  }

  /// <summary>
  /// Creates the window, or reports why it could not, stops the host and returns null.
  ///
  /// The host is running by now, so a failure here is still a failed start and is
  /// reported as one: stopped and disposed before the message, rather than left to
  /// escape Main as a crash that only the log explains.
  /// </summary>
  private static ShellContext? OpenShell(
    WebApplication app,
    Action stopHost,
    Lazy<Task> stopped,
    LaunchOptions launch,
    FileLoggerProvider fileLog,
    ILogger startup,
    SingleInstance instance) {
    try {
      IHostApplicationLifetime lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
      Uri page = app.Services.GetRequiredService<IOptions<WebOptions>>().Value.LocalPageUri();
      ILogger shellLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Flux.App.Shell");

      return new ShellContext(page, FluxPaths.WebView2, lifetime, stopHost, shellLog);
    } catch(Exception ex) {
      startup.LogCritical(ex, "Flux could not open its window.");

      StopAndDispose(app, stopped);

      instance.Leave();
      ReportStartupFailure(ex, fileLog.Path, launch.Console);

      return null;
    }
  }

  /// <summary>
  /// Runs the window until it ends. In a finally, so a shell that throws out of its loop
  /// still stops the host properly rather than leaving the process to end with the stream
  /// to the bridge cut mid-frame.
  /// </summary>
  private static void RunShellThenStopHost(
    ShellContext shell,
    WebApplication app,
    Lazy<Task> stopped,
    SingleInstance instance) {
    try {
      using(shell) {
        try {
          instance.OnShowRequested(shell.OpenFromAnyThread);
          Application.Run(shell);
        } finally {
          // Before the shell is disposed, so no request from a later copy can reach it,
          // and before the host stops, so a launch while it does is a real start.
          instance.Leave();
        }
      }
    } finally {
      StopAndDispose(app, stopped);
    }
  }

  private static void StopAndDispose(WebApplication app, Lazy<Task> stopped) {
    Task.Run(async () => {
      await stopped.Value.ConfigureAwait(false);
      await app.DisposeAsync().ConfigureAwait(false);
    }).GetAwaiter().GetResult();
  }

  private static WebApplication BuildHost(LaunchOptions launch, FileLoggerProvider fileLog) {
    // The content root is pinned to the executable's own folder rather than left to
    // the working directory. An installed app is launched from a shortcut or the
    // tray, where the working directory is whatever Windows felt like - and a Flux
    // that silently ignores its own appsettings.json depending on how it was started
    // is a bug that only shows up after packaging. It decides where wwwroot is
    // found, too, which turns the same trap into a blank page.
    WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions {
      Args = launch.HostArguments,
      ContentRootPath = AppContext.BaseDirectory,
    });

    AddConfiguration(builder, launch);
    AddLogging(builder, launch, fileLog);
    AddCoreServices(builder);
    AddConsoleMonitors(builder, launch, fileLog);
    AddUpdates(builder);

    builder.AddFluxWeb();

    WebApplication app = builder.Build();
    app.MapFluxWeb();

    return app;
  }

  private static void AddConfiguration(WebApplicationBuilder builder, LaunchOptions launch) {
    // The command line again after the local file, so that it still has the last word.
    // The host reads it before this line, and a local file that spells out a setting -
    // even as null, which is how the recording paths are written there - would
    // otherwise quietly overrule what somebody typed for this one run.
    // Where this edition keeps its settings, for the projects that cannot see FluxPaths,
    // and a build run from source on a port of its own so it can run beside the installed
    // copy. Ahead of the local file and the command line, so either can still move the port.
    Dictionary<string, string?> edition = new Dictionary<string, string?> {
      ["Storage:Settings"] = FluxPaths.Settings,
    };

    if(!FluxEdition.Installed) {
      edition["Web:Port"] = FluxEdition.DevelopmentPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    builder.Configuration.AddInMemoryCollection(edition);
    builder.Configuration.AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: false);

    // And one beside the settings, which is the only one an installed copy can keep: an
    // update replaces the whole folder the executable runs from, local file included.
    builder.Configuration.AddJsonFile(
      Path.Combine(FluxPaths.Settings, "appsettings.local.json"),
      optional: true,
      reloadOnChange: false);
    builder.Configuration.AddCommandLine(launch.HostArguments);
  }

  private static void AddLogging(WebApplicationBuilder builder, LaunchOptions launch, FileLoggerProvider fileLog) {
    // The file always, the console only when there is one. The provider is owned by
    // Main rather than by the container, so the last lines of a shutdown are flushed
    // after everything that could log them has stopped.
    builder.Logging.ClearProviders();
    builder.Logging.AddProvider(fileLog);
    builder.Logging.AddDebug();

    if(launch.Console) {
      builder.Logging.AddConsole();

      Console.WriteLine($"Flux {FluxVersion.Current} - music in, light out.");
      Console.WriteLine("Ctrl+C here, or Quit in the tray, stops it.");
      Console.WriteLine();
    }
  }

  private static void AddCoreServices(WebApplicationBuilder builder) {
    // Registration order is start order, and the timer resolution has to be up
    // before the beat scheduler starts sleeping against it. The grid and scheduler
    // come next, then the sources that feed them.
    builder.Services.AddHostedService<TimerResolutionService>();
    builder.Services.AddBeatCore(builder.Configuration);
    builder.Services.AddAbletonLink(builder.Configuration);

    // Capture and analysis run whichever source is driving the beat, because the
    // spectrum they feed is the instrument everything downstream is checked against. A
    // spectrum that went dark because the DJ selected Link would switch itself off
    // exactly when it was the instrument checking the thing under test. Detection is
    // registered on top of them and publishes unconditionally: an unselected source
    // stays warm, so choosing audio takes effect on the next frame rather than after
    // however long the detector needs to find the tempo again.
    builder.Services.AddAudioCapture(builder.Configuration);
    builder.Services.AddAudioAnalysis();
    builder.Services.AddAudioSource();

    // The controller's cue button, read-only, as a downbeat marker. Not a source: it
    // registers nothing with the manager and has no opinion about tempo, it only says
    // where a bar starts - so it goes after the sources rather than among them.
    builder.Services.AddFlxObserver(builder.Configuration);

    // rekordbox, read-only from its memory and analysis files. A source like any other,
    // and also the downbeat whichever source is selected, since the bar it reads is the
    // track's own. Last among the sources, so the one that starts reading another
    // program's memory is the one a startup problem is least likely to be blamed on.
    builder.Services.AddRekordboxSource(builder.Configuration);
    builder.Services.AddSingleton<IDeckView>(provider => new RekordboxDeckView(provider.GetRequiredService<RekordboxSource>()));

    // The lights. Settings and the credential store only, for now: nothing here starts
    // a bridge conversation, and registering it this early is what makes a bad Hue
    // setting fail at startup with a message naming the key, rather than inside a
    // background loop where it would look like a bridge nobody switched on.
    builder.Services.AddHue(builder.Configuration);
  }

  private static void AddConsoleMonitors(WebApplicationBuilder builder, LaunchOptions launch, FileLoggerProvider fileLog) {
    // The per-beat console line is opt-in diagnostics, because the web app is the
    // visualizer: three lines a second, for nobody, on a default night.
    bool beatLog = builder.Configuration.GetValue("Console:BeatLog", defaultValue: false);

    // The same arrangement for the capture level, and for a sharper reason: a device
    // list can only show names, and on this rig the endpoint carrying the master mix
    // is called "Microfoon". Only a level that falls when the channel fader does can
    // tell the right device from the thirteen silent ones beside it.
    bool audioMeter = builder.Configuration.GetValue("Console:AudioMeter", defaultValue: false);

    if(launch.Console) {
      if(beatLog) {
        builder.Services.AddHostedService<ConsoleBeatMonitor>();
      }

      if(audioMeter) {
        builder.Services.AddHostedService<ConsoleAudioMonitor>();
      }
    } else if(beatLog || audioMeter) {
      // Said rather than silently skipped: a setting that was switched on and does
      // nothing reads as a broken setting.
      fileLog.CreateLogger("Flux.App").LogWarning(
        "Console:BeatLog and Console:AudioMeter only print with a console. Start Flux with {Flag} to see them.",
        LaunchOptions.ConsoleFlag);
    }
  }

  private static void AddUpdates(WebApplicationBuilder builder) {
    // Updating itself, for a copy Setup.exe installed. A development build registers it
    // too and reports it unavailable, so the page behaves the same either way.
    bool updatesEnabled = builder.Configuration.GetValue("Updates:Enabled", defaultValue: true);
    builder.Services.AddSingleton<IUpdateBackend>(_ => new VelopackUpdateBackend(UpdateService.Repository));
    builder.Services.AddSingleton(provider => new UpdateService(
      provider.GetRequiredService<IUpdateBackend>(),
      updatesEnabled,
      provider.GetRequiredService<IHostApplicationLifetime>(),
      provider.GetRequiredService<ILogger<UpdateService>>()));
    builder.Services.AddSingleton<IAppUpdates>(provider => provider.GetRequiredService<UpdateService>());
    builder.Services.AddHostedService<UpdateCheckService>();
  }

  /// <summary>
  /// Tells somebody why Flux did not start, somewhere they will see it.
  ///
  /// A message box, because a window application that fails before its window exists
  /// otherwise just does not appear. An explained failure is shown as it is; anything
  /// else is shown by its message, with the log that holds the rest.
  /// </summary>
  private static void ReportStartupFailure(Exception ex, string logPath, bool console) {
    string reason = ex is FluxStartupException or OptionsValidationException
      ? ex.Message
      : $"Flux could not start: {ex.Message}";

    string text = $"{reason}{Environment.NewLine}{Environment.NewLine}The log is in {logPath}.";

    if(console) {
      Console.Error.WriteLine();
      Console.Error.WriteLine(text);
    }

    MessageBox.Show(text, "Flux", MessageBoxButtons.OK, MessageBoxIcon.Error);
  }
}
