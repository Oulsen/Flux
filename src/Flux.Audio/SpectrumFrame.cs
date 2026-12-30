namespace Flux.Audio;

/// <summary>
/// One analyzed window of audio: what the analyzer heard, before anything decides
/// what it means. Immutable, so a reader of the slot it is published into never
/// sees a half-written mixture of two frames.
/// </summary>
/// <param name="TimestampMicros">
/// When the newest sample was captured, on the shared monotonic clock; the detector times
/// everything from it, so a recording replays at any speed.
/// </param>
/// <param name="SampleRate">The capture rate, which decides where the band edges fall.</param>
/// <param name="Bins">
/// <see cref="AudioConstants.DisplayBins"/> log-spaced columns, low first, each 0 to 255. For
/// drawing only.
/// </param>
/// <param name="Kick">Bass band energy, 0 to 1. The one the detector triggers on.</param>
/// <param name="Mids">Mid band energy, 0 to 1. The detector uses it only to tell a kick from a snare.</param>
/// <param name="Highs">High band energy, 0 to 1. Read by the light engine and sent to the page, never used by the detector.</param>
/// <param name="Generation">
/// Which unbroken run of audio this frame belongs to; a new one starts whenever the analyzer
/// forgets its smoothing.
/// </param>
/// <param name="HatsDb">
/// Hi-hat band raw power in decibels, for the lights only (see <see
/// cref="AudioConstants.HatLowHz"/>). Defaulted: a replayed recording that predates the band reads
/// as hats that never play.
/// </param>
/// <param name="SubDb">
/// Sub band raw power in decibels, for the lights only (see <see cref="AudioConstants.SubLowHz"/>).
/// Defaulted like <paramref name="HatsDb"/>.
/// </param>
/// <param name="SnareDb">
/// Snare band raw power in decibels, for the lights only (see <see
/// cref="AudioConstants.SnareLowHz"/>). Defaulted like <paramref name="HatsDb"/>.
/// </param>
internal sealed record SpectrumFrame(
  double TimestampMicros,
  int SampleRate,
  int[] Bins,
  double Kick,
  double Mids,
  double Highs,
  int Generation = 0,
  double HatsDb = SpectrumLevels.SilentDb,
  double SubDb = SpectrumLevels.SilentDb,
  double SnareDb = SpectrumLevels.SilentDb);

/// <summary>
/// Where the analyzer gets its audio.
///
/// An interface for two reasons, one of them immediate. A cadence test has to run
/// the real analyzer thread against a signal it controls, on a machine with no
/// sound card, and that is the only kind of test that catches a frame loop which
/// runs but never fires. The second is that
/// <see cref="AudioCaptureService"/> is the whole WASAPI stack, and the analyzer
/// needs three lines of it.
/// </summary>
internal interface IAudioSamples {
  /// <summary>
  /// The rate the open device is running at, or zero while nothing is open.
  ///
  /// Read every frame rather than cached, because it changes when the device does:
  /// band edges derived from a stale rate would put the kick band in the wrong
  /// place and the detector would go deaf without anything looking broken.
  /// </summary>
  int SampleRate { get; }

  /// <summary>
  /// Copies the newest captured samples, or answers false when that many have not
  /// been captured yet.
  /// </summary>
  bool TryReadLatest(Span<float> destination);

  /// <summary>
  /// Changes when the audio stops following on from what was there before, however fast the
  /// buffer refills: a jump in a replay.
  /// </summary>
  int Epoch => 0;
}
