using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flux.Beat;

/// <summary>Wires the beat pipeline, and the sync sources feeding it, into a host.</summary>
public static class ServiceCollectionExtensions {
  /// <summary>
  /// Registers the parts that exist once regardless of how many sync sources
  /// there are: the clock, the grid and the scheduler.
  ///
  /// Split from the sources because the counting of beats is not a source's
  /// business: one grid and one scheduler however many sources are registered, so a
  /// source can only change which timeline the grid is told about.
  ///
  /// <see cref="BeatScheduler"/> is registered twice on purpose - as a singleton and
  /// as the hosted service resolving to that same instance - so subscribing to
  /// <see cref="BeatScheduler.Beat"/> reaches the instance the host runs.
  ///
  /// The settings are validated on start rather than on first use, because first use
  /// is mostly on a background thread where a bad value reads as a hardware problem.
  /// </summary>
  public static IServiceCollection AddBeatCore(this IServiceCollection services, IConfiguration configuration) {
    ArgumentNullException.ThrowIfNull(services);
    ArgumentNullException.ThrowIfNull(configuration);

    services.AddSingleton<IValidateOptions<BeatOptions>, BeatOptionsValidator>();
    services.AddOptions<BeatOptions>()
      .Bind(configuration.GetSection(BeatOptions.SectionName))
      .ValidateOnStart();

    services.AddSingleton<IMonotonicClock, MonotonicClock>();
    services.AddSingleton<BeatGrid>(provider => {
      BeatOptions options = provider.GetRequiredService<IOptions<BeatOptions>>().Value;
      return new BeatGrid(provider.GetRequiredService<IMonotonicClock>(), options.Quantum, options.StaleAfter);
    });

    // The same per-user folder the audio and Hue settings live in, named here rather
    // than shared, for the reason those two are separate files: three projects storing
    // three strings should not have to depend on each other to do it. Storage:Settings
    // is set by the desktop app, as for the other two.
    string directory = configuration["Storage:Settings"] ?? System.IO.Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
      "Flux");

    services.AddSingleton<IBeatSettingsStore>(provider => new JsonBeatSettingsStore(
      directory,
      provider.GetRequiredService<ILogger<JsonBeatSettingsStore>>()));

    // Constructed by hand so the settings store is visibly passed rather than merely
    // resolvable: the constructor takes it as nullable but not optional, which is what
    // makes a host that forgets it fail to compile instead of quietly forgetting the
    // user's source on every restart.
    services.AddSingleton<SyncSourceManager>(provider => new SyncSourceManager(
      provider.GetRequiredService<BeatGrid>(),
      provider.GetRequiredService<IOptions<BeatOptions>>(),
      provider.GetService<IBeatSettingsStore>(),
      provider.GetRequiredService<ILogger<SyncSourceManager>>()));

    // Manual is registered here rather than behind its own opt-in because it is
    // the source that needs no hardware, no network and no luck. It is what is
    // left when Link is absent and the audio device is the wrong one, so a build
    // that could omit it would be a build that can end the night dark.
    services.AddSingleton<ManualSource>();
    services.AddSingleton<ISyncSource>(provider => provider.GetRequiredService<ManualSource>());

    services.AddSingleton<BeatScheduler>();
    services.AddHostedService(provider => provider.GetRequiredService<BeatScheduler>());
    services.AddHostedService<SyncSourceStarter>();

    return services;
  }

  /// <summary>
  /// Adds the Ableton Link listener as a sync source.
  ///
  /// Optional in the sense that matters: a host that never calls this still has a
  /// working beat pipeline, which is the whole point of running music through
  /// audio detection with rekordbox closed.
  /// </summary>
  public static IServiceCollection AddAbletonLink(this IServiceCollection services, IConfiguration configuration) {
    ArgumentNullException.ThrowIfNull(services);
    ArgumentNullException.ThrowIfNull(configuration);

    services.AddSingleton<IValidateOptions<LinkOptions>, LinkOptionsValidator>();
    services.AddOptions<LinkOptions>()
      .Bind(configuration.GetSection(LinkOptions.SectionName))
      .ValidateOnStart();

    // Registered three ways, all resolving to one instance: as itself, as a
    // source the manager can report on, and as the hosted service that runs its
    // socket. Letting the container build a second copy would give the selector a
    // listener that never receives anything.
    services.AddSingleton<AbletonLinkListener>();
    services.AddSingleton<ISyncSource>(provider => provider.GetRequiredService<AbletonLinkListener>());
    services.AddHostedService(provider => provider.GetRequiredService<AbletonLinkListener>());

    return services;
  }
}
