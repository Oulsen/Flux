using Flux.Beat;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Flux.Hue;

/// <summary>The choices a user made that are not secrets.</summary>
/// <param name="EntertainmentAreaId">
/// The area lights are streamed to. Null until one is chosen, which is also the state after pairing
/// a bridge that has more than one.
/// </param>
/// <param name="LatencyOffsetMs">
/// The offset the user tuned by eye, or null when they never touched the slider. Null rather than
/// zero: null defers to <see cref="HueOptions.LatencyOffsetMs"/>, while zero is somebody deciding
/// this rig needs no correction.
/// </param>
/// <param name="LastBridgeAddress">
/// Where the paired bridge last answered, a hint and never the truth. Tried first on every
/// connect, because discovery is slow (a Hue Bridge Pro answers neither mDNS nor SSDP, and the
/// cloud lookup is rate-limited to about one request every fifteen minutes). Verified by asking
/// whatever answers for its id, so a stale one is discarded; asked once more when discovery
/// finds nothing, before Flux reports the bridge missing.
/// </param>
/// <param name="Light">
/// How the user has the light engine set, or null while they have never changed it. Null rather
/// than a copy of <see cref="LightSettings.Default"/>: writing the defaults out would freeze them.
/// </param>
public sealed record HueSettings(
  Guid? EntertainmentAreaId,
  int? LatencyOffsetMs = null,
  string? LastBridgeAddress = null,
  LightSettings? Light = null) {
  /// <summary>Nothing chosen yet.</summary>
  public static HueSettings Empty { get; } = new HueSettings(EntertainmentAreaId: null);
}

/// <summary>
/// Where the non-secret Hue choices live between runs.
///
/// Separate from <see cref="ICredentialStore"/> rather than one store holding
/// everything, because the two have opposite requirements: a key must be unreadable
/// to anyone but this Windows account, and a preference should be readable by the
/// person who set it. Merging them would mean either encrypting a chosen area for no
/// reason, or leaving a DTLS key in plain text for a bad one.
/// </summary>
public interface IHueSettingsStore {
  /// <summary>The stored settings, or <see cref="HueSettings.Empty"/> when there are none.</summary>
  HueSettings Load();

  /// <summary>Stores the settings, replacing anything already there.</summary>
  void Save(HueSettings settings);
}

/// <summary>Plain JSON beside the credentials, in the same per-user folder.</summary>
internal sealed class JsonHueSettingsStore: IHueSettingsStore {
  /// <summary>
  /// Indented, and enums by name rather than by number.
  ///
  /// The naming is not cosmetic. A palette stored as <c>1</c> means "whichever member
  /// of <see cref="LightPalette"/> happens to sit at index one", so inserting a palette
  /// into the middle of that enum would silently repaint a choice somebody had already
  /// made - a change with no compile error and no runtime error, only different
  /// colours. By name it is immune to reordering, and the file says <c>"warm"</c> to
  /// whoever opens it, which is the point of keeping preferences out of the encrypted
  /// store in the first place. The read uses the same options, and numbers still load
  /// because the converter accepts both.
  /// </summary>
  private static readonly JsonSerializerOptions Formatted = new JsonSerializerOptions {
    WriteIndented = true,
    Converters = { new JsonStringEnumConverter() },
  };

  private readonly JsonSettingsStore<HueSettings> file;

  public JsonHueSettingsStore(string directory, ILogger<JsonHueSettingsStore> logger) {
    ArgumentException.ThrowIfNullOrWhiteSpace(directory);
    ArgumentNullException.ThrowIfNull(logger);

    // Throw rather than log: this is saved from a deliberate act of setup, so the caller is told.
    this.file = new JsonSettingsStore<HueSettings>(
      Path.Combine(directory, "hue-settings.json"), Formatted, logger, "Hue settings", WriteFailure.Throw);
  }

  public HueSettings Load() {
    return this.file.Load(HueSettings.Empty);
  }

  public void Save(HueSettings settings) {
    ArgumentNullException.ThrowIfNull(settings);

    this.file.Save(settings);
  }
}
