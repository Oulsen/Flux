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
