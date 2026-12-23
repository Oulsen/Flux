using Flux.Beat;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flux.Audio;

/// <summary>Wires audio capture into a host.</summary>
public static class ServiceCollectionExtensions {
  /// <summary>
  /// Adds the capture service that feeds both the analyzer and the visualizer.
  ///
  /// Registered on its own, ahead of its consumers: the beat detector, which may
  /// not be the selected sync source, and the spectrum the page draws, which is
  /// worth having whichever source drives the lights.
  ///
  /// <see cref="AudioCaptureService"/> is registered three times, resolving to one
  /// instance: as itself, as the <see cref="IAudioDevices"/> the web layer picks a
  /// device through, and as the hosted service that runs its loop. A second copy
  /// would capture nothing anyone reads.
  ///
  /// Settings are validated on start, because first use is on a background thread
  /// where a bad value reads as a hardware problem.
  /// </summary>
  public static IServiceCollection AddAudioCapture(this IServiceCollection services, IConfiguration configuration) {
    ArgumentNullException.ThrowIfNull(services);
    ArgumentNullException.ThrowIfNull(configuration);

    services.AddSingleton<IValidateOptions<AudioOptions>, AudioOptionsValidator>();
    services.AddOptions<AudioOptions>()
      .Bind(configuration.GetSection(AudioOptions.SectionName))
      .ValidateOnStart();

    services.AddSingleton<IAudioDeviceCatalog, AudioDeviceCatalog>();

    // The same per-user folder the Hue settings and the bridge key live in, resolved
    // the same way, because "where Flux remembers things" should be one place on disk
    // rather than one place per project. Storage:Settings is set by the desktop app,
    // which keeps a build run from source in a folder of its own.
    string directory = configuration["Storage:Settings"] ?? System.IO.Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
      "Flux");

    services.AddSingleton<IAudioSettingsStore>(provider => new JsonAudioSettingsStore(
      directory,
      provider.GetRequiredService<ILogger<JsonAudioSettingsStore>>()));

    // The recorder is registered here rather than beside the frame recorder in
    // AddAudioAnalysis, because it records what capture produces and not what the
    // analyzer makes of it. A host with a level meter and no FFT thread can still
    // record the signal, which is the configuration the calibration work needs.
    // Registered twice, resolving to one instance: as the tap the capture callback
    // hands samples to, and as the hosted service that owns the file. It does
    // nothing unless Audio:RecordAudioPath is set.
    services.AddSingleton<AudioRecorder>();
    services.AddSingleton<IMonoTap>(provider => provider.GetRequiredService<AudioRecorder>());
    services.AddHostedService(provider => provider.GetRequiredService<AudioRecorder>());

    // Registered whether or not Audio:ReplayAudioPath is set, and does nothing without it:
    // deciding here would read the setting in a second place.
    services.AddSingleton<IReplaySpeaker, ReplaySpeaker>();
    services.AddSingleton<AudioReplay>();
    services.AddSingleton<IAudioReplay>(provider => provider.GetRequiredService<AudioReplay>());

    services.AddSingleton<AudioCaptureService>(provider => new AudioCaptureService(
      provider.GetRequiredService<IAudioDeviceCatalog>(),
      provider.GetRequiredService<IMonotonicClock>(),
      provider.GetRequiredService<IOptions<AudioOptions>>(),
      provider.GetRequiredService<IMonoTap>(),
      provider.GetRequiredService<ILogger<AudioCaptureService>>(),
      provider.GetRequiredService<IAudioSettingsStore>(),
      provider.GetRequiredService<AudioReplay>()));
    services.AddSingleton<IAudioDevices>(provider => provider.GetRequiredService<AudioCaptureService>());
    services.AddHostedService(provider => provider.GetRequiredService<AudioCaptureService>());

    return services;
  }

  /// <summary>
  /// Adds the analyzer that turns captured samples into a spectrum, and the
  /// recorder that can write those frames to a file. Separate from <see cref="AddAudioCapture"/>
  /// and required to follow it: the
  /// device picker and its level meters need capture before anyone has chosen a
  /// device worth analyzing, so a host with a meter and no FFT thread is real.
  ///
  /// The analyzer is registered twice, resolving to one instance: as itself and as
  /// the hosted service that runs its thread. A second copy would transform the
  /// same audio again into a slot nobody reads.
  ///
  /// <see cref="FrameRecorder"/> is registered unconditionally and does nothing
  /// unless <see cref="AudioOptions.RecordFramesPath"/> is set; deciding here would
  /// read configuration in two places that can disagree about what "set" means.
  /// </summary>
  public static IServiceCollection AddAudioAnalysis(this IServiceCollection services) {
    ArgumentNullException.ThrowIfNull(services);

    // GetService rather than GetRequiredService for the band count, because a host with
    // no web layer has nobody to ask: the analyzer then produces the ceiling, which is
    // what a recorder or a console build wants anyway. It is passed explicitly and not
    // left to the constructor's default, which is the whole trap this line exists to
    // avoid - a factory lambda silently skips an optional parameter, so the setting
    // reached the server, was stored, was echoed to every page and moved every control,
    // and changed nothing about the picture.
    services.AddSingleton<SpectrumAnalyzer>(provider => new SpectrumAnalyzer(
      provider.GetRequiredService<AudioCaptureService>(),
      provider.GetRequiredService<IMonotonicClock>(),
      provider.GetRequiredService<ILogger<SpectrumAnalyzer>>(),
      provider.GetService<ISpectrumBands>()));
    services.AddHostedService(provider => provider.GetRequiredService<SpectrumAnalyzer>());
    services.AddHostedService<FrameRecorder>();

    return services;
  }

  /// <summary>
  /// Adds audio beat detection as a sync source, and as the feed the visualizer
  /// draws. Separate from <see cref="AddAudioAnalysis"/> and required to follow it:
  /// analysis yields a spectrum worth having whichever source drives the lights,
  /// while a tempo only makes sense alongside a beat pipeline to publish it into.
  ///
  /// Registered four ways, all resolving to one instance: as itself, as a source
  /// the manager reports on, as the spectrum feed the web layer reads, and as the
  /// hosted service that subscribes to the analyzer. A second copy would run a
  /// second detector into a sink nothing listens to.
  ///
  /// <see cref="IAudioSpectrum"/> is registered here, not in
  /// <see cref="AddAudioAnalysis"/>, because the frames a browser draws carry the
  /// detector's verdict as well as the bands.
  /// </summary>
  public static IServiceCollection AddAudioSource(this IServiceCollection services) {
    ArgumentNullException.ThrowIfNull(services);

    services.AddSingleton<AudioSyncSource>();
    services.AddSingleton<ISyncSource>(provider => provider.GetRequiredService<AudioSyncSource>());
    services.AddSingleton<IAudioSpectrum>(provider => provider.GetRequiredService<AudioSyncSource>());
    services.AddSingleton<IAudioSensitivity>(provider => provider.GetRequiredService<AudioSyncSource>());
    services.AddHostedService(provider => provider.GetRequiredService<AudioSyncSource>());

    return services;
  }
}
