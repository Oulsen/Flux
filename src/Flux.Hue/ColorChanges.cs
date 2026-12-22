using Flux.Beat;

namespace Flux.Hue;

/// <summary>
/// Which beats change the colour.
///
/// The scene's rule, in the scene's unit: colours change on the downbeat of every n-th
/// bar, and zero bars means every beat instead. What is rewritten is how the position is
/// worked out - the scene counted beats it had detected, while this reads the grid's bar
/// number, so a dropped beat cannot leave the changes landing off the bar for the rest of
/// the night. The longer argument is in <c>docs/light-engine.md</c>.
/// </summary>
internal static class ColorChanges {
  /// <summary>
  /// Whether this beat is one of the ones that changes the colour.
  ///
  /// <b>The bar number is the grid's, counted from the anchor.</b> Before any anchor the
  /// grid counts from its own beat 0, which is the scene's raw form and worth more than
  /// not changing at all.
  ///
  /// <b>Within a phrase the count runs from the phrase start instead</b>, and the start
  /// itself always changes the colour. The anchor says where bar one is but not which
  /// downbeat the count should run from: rekordbox sets it at the downbeat nearest the
  /// playhead on every load, master change and jump, which is rarely where a phrase
  /// begins. Counted in time from the phrase's own moment, because the phrase is
  /// rekordbox's while the beats may be Link's, and counted in downbeats rather than
  /// rounded beats, which would change the colour twice in a row.
  /// </summary>
  internal static bool ShouldChange(BeatEvent beat, int bars, PhraseMap? phrases, double? periodMicros, int quantum) {
    // Looked up half a beat ahead, so the beat a phrase starts on belongs to that phrase
    // even when it lands a hair before the moment rekordbox gives.
    if(phrases is not null
      && periodMicros is { } period
      && phrases.At(beat.ScheduledMicros + BeatTiming.SameBeatMicros(period)) is { } phrase) {
      long beatsIn = (long)Math.Round((beat.ScheduledMicros - phrase.StartMicros) / period);
      if(beatsIn == 0 || bars <= 0) {
        return true;
      }

      // The downbeats since the start, which is what a bar count on a downbeat is. The
      // lookup half a beat ahead leaves beatsIn above zero here.
      long barsIn = (beatsIn + quantum - 1) / quantum;
      return beat.PositionInBar == 1 && FloorMod(barsIn, bars) == 0;
    }

    if(bars <= 0) {
      return true;
    }

    return beat.PositionInBar == 1 && FloorMod(beat.Bar, bars) == 0;
  }

  /// <summary>
  /// Division that rounds toward negative infinity.
  ///
  /// Needed because C# rounds toward zero, and the grid's bar number can be negative:
  /// it counts from the anchor, so the bars just before a fresh alignment are numbered
  /// below zero. With the language's own operators the colour cycle would reverse across
  /// that boundary.
  /// </summary>
  private static long FloorDiv(long value, long divisor) {
    long quotient = Math.DivRem(value, divisor, out long remainder);

    return remainder != 0 && ((remainder < 0) != (divisor < 0)) ? quotient - 1 : quotient;
  }

  /// <summary>Remainder that is never negative, for a positive divisor.</summary>
  private static long FloorMod(long value, long divisor) {
    return value - (FloorDiv(value, divisor) * divisor);
  }
}
