using Flux.Beat;

namespace Flux.Hue;

/// <summary>
/// Where the last beat landed, how long a beat was then and where in the bar it fell:
/// the clock the strobe and the break wave count their cycles from.
///
/// Kept apart from the pulse although both are written when a beat lands, because they
/// answer different questions: the pulse knows where a fade began, and this knows where
/// the grid is. Written on the frame path only, so it takes no lock.
/// </summary>
internal sealed class BeatTiming {
  /// <summary>The scheduled moment of the last beat, or null before the first.</summary>
  internal double? LastBeatMicros { get; private set; }

  /// <summary>How long a beat was at the last one, or null before the first or with no tempo.</summary>
  internal double? PeriodMicros { get; private set; }

  /// <summary>
  /// Where in the bar the last beat fell, which decides the lights its pulse reaches. One
  /// before the first beat, which reaches them all.
  /// </summary>
  internal int Position { get; private set; } = 1;

  /// <summary>Takes a beat as the new last one.</summary>
  internal void Land(BeatEvent beat) {
    this.LastBeatMicros = beat.ScheduledMicros;
    this.PeriodMicros = beat.Bpm > 0 ? 60 * LightClock.MicrosPerSecond / beat.Bpm : null;
    this.Position = beat.PositionInBar;
  }

  /// <summary>
  /// How many beats the bar has run since its first one, or null with no grid or a stale one.
  ///
  /// Runs on past the bar's end until the next downbeat lands, for whatever counts bars by
  /// their downbeats: with the lights early a frame is past the end before that beat has been
  /// handed over, and starting again from nought would count the old bar twice.
  /// </summary>
  /// <param name="now">The instant being rendered, shifted by the latency offset.</param>
  /// <param name="clockMicros">
  /// The same instant unshifted. The earlier of the two says whether the grid is stale, since
  /// a beat is handed over at its own moment, however far ahead the frame is.
  /// </param>
  internal double? BeatsIntoBar(double now, double clockMicros) {
    if(this.LastBeatMicros is not { } beat || this.PeriodMicros is not { } period || period <= 0) {
      return null;
    }

    return now < beat || Math.Min(now, clockMicros) - beat > period * StrobeFlash.StrobeStaleBeats
      ? null
      : this.Position - 1 + ((now - beat) / period);
  }

  /// <summary>
  /// How close a beat's moment has to be to a downbeat's to be that beat: half a beat,
  /// the nearest-beat rounding an alignment uses to pick it. Zero before any beat has
  /// given a tempo, when there is nothing to be near.
  /// </summary>
  internal double SameBeatMicros() {
    return SameBeatMicros(this.PeriodMicros);
  }

  /// <inheritdoc cref="SameBeatMicros()"/>
  internal static double SameBeatMicros(double? beatPeriodMicros) {
    return (beatPeriodMicros ?? 0) / 2;
  }
}
