using Flux.Beat;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Flux.Audio;

/// <summary>
/// The audio choices a user made, as opposed to the ones an operator configured.
/// </summary>
/// <param name="DeviceId">
/// The device last picked from the page, or null while nobody has picked one.
/// Stored because a rig whose capture device is not the one
/// <see cref="AudioOptions.PreferDeviceNamed"/> names would otherwise need
/// re-picking from a dozen endpoints every session, in a booth.
/// </param>
/// <param name="Sensitivity">
/// The beat sensitivity last set from the page, or null while nobody has set one,
/// in which case <see cref="AudioOptions.Sensitivity"/> applies. Null rather than
/// the configured value copied in, so a changed configuration still takes effect
/// where nobody has touched the slider.
/// </param>
public sealed record AudioSettings(string? DeviceId, int? Sensitivity = null) {
  /// <summary>Nothing chosen yet.</summary>
  public static AudioSettings Empty { get; } = new AudioSettings(DeviceId: null);
}

/// <summary>
/// Where the audio choices live between runs.
///
/// Its own file beside the Hue one rather than a shared "settings", because the two
/// belong to different projects and a shared record would make <c>Flux.Audio</c> and
/// <c>Flux.Hue</c> depend on each other to store a string and a Guid.
/// </summary>
public interface IAudioSettingsStore {
  /// <summary>The stored settings, or <see cref="AudioSettings.Empty"/> when there are none.</summary>
  AudioSettings Load();

  /// <summary>
  /// Stores the settings, replacing anything already there.
  ///
  /// Never throws. It is called from the path that answers a user picking a device,
  /// and a full disk must cost them the memory of the choice rather than the choice.
  /// </summary>
  void Save(AudioSettings settings);

  /// <summary>
  /// Changes one part of the stored settings and keeps the rest.
  ///
  /// The device and the sensitivity are set from different messages, and each would
  /// otherwise write back a record read before the other's change. Never throws, like
  /// <see cref="Save"/>.
  /// </summary>
  void Update(Func<AudioSettings, AudioSettings> change) {
    ArgumentNullException.ThrowIfNull(change);

    this.Save(change(this.Load()));
  }
}

/// <summary>Plain JSON in the same per-user folder as everything else Flux remembers.</summary>
internal sealed class JsonAudioSettingsStore: IAudioSettingsStore {
  private static readonly JsonSerializerOptions Formatted = new JsonSerializerOptions { WriteIndented = true };

  private readonly JsonSettingsStore<AudioSettings> file;

  public JsonAudioSettingsStore(string directory, ILogger<JsonAudioSettingsStore> logger) {
    ArgumentException.ThrowIfNullOrWhiteSpace(directory);
    ArgumentNullException.ThrowIfNull(logger);

    // Log rather than throw: this is saved as a side effect of picking a device mid-set, and
    // failing there would turn a full disk into a device selection that appears to be refused.
    this.file = new JsonSettingsStore<AudioSettings>(
      Path.Combine(directory, "audio-settings.json"), Formatted, logger, "audio settings", WriteFailure.Log);
  }

  public AudioSettings Load() {
    return this.file.Load(AudioSettings.Empty);
  }

  public void Update(Func<AudioSettings, AudioSettings> change) {
    this.file.Update(AudioSettings.Empty, change);
  }

  public void Save(AudioSettings settings) {
    ArgumentNullException.ThrowIfNull(settings);

    this.file.Save(settings);
  }
}
