namespace Flux.Hue;

/// <summary>
/// Moves the colour changes to where the music changes, as <see cref="SectionDetector"/> hears
/// it: a breakdown takes one colour and keeps it, the kick coming back always takes a new one,
/// and the bar count runs on from there.
///
/// <b>The two ends are not treated alike.</b> A breakdown is known some seconds late whatever
/// is done, so its colour waits for a downbeat. The kick coming back is known within a second
/// or so, and there the room opens at once: the colour goes with it, on the next beat, because
/// on the next downbeat it would come most of a bar after what it belongs to.
///
/// Bars are counted from the last change and by their downbeats, not read off the grid's bar
/// number as <see cref="ColorChanges"/> does. A beat that was dropped costs a bar and no more,
/// since a change is still only ever on a downbeat. Until a section has been heard the grid's
/// count holds, and it does so again after a silence.
///
/// Every number here is Flux's own: reasoned, and checked against recordings.
/// </summary>
internal sealed class SectionColors {
  /// <summary>
  /// The longest a breakdown keeps one colour, in bars: half a minute at 128 BPM, so most
  /// breakdowns keep theirs to the end and a very long one still moves.
  /// </summary>
  private const int LongestHoldBars = 16;

  /// <summary>
  /// How long the kick has to have been away for its return to take a colour. The detector
  /// changes its mind several times around a real return, and a fill reads as a breakdown of
  /// a second or two: in a recorded mix of an hour two in three of its changes came less than
  /// this after the one before.
  /// </summary>
  private const double AwayForSeconds = 4;

  /// <summary>
  /// A breakdown keeps the colour the room already has when that is newer than this, in bars,
  /// so the count and the breakdown do not change it twice in a row.
  /// </summary>
  private const int FreshBars = 2;

  private bool inBreakdown;
  private bool away;
  private double awaySeconds;
  private bool breakdownOwed;
  private bool returnOwed;
  private bool following;
  private int barsSinceChange;

  /// <summary>Takes what was heard on this frame.</summary>
  internal void Listen(in SectionReading heard, double elapsedSeconds) {
    if(heard.Section == TrackSection.Unknown) {
      this.Forget();
      return;
    }

    bool breakdown = heard.Section == TrackSection.Breakdown;
    if(breakdown != this.inBreakdown) {
      this.inBreakdown = breakdown;
      this.breakdownOwed = breakdown;
      this.following = true;
    }

    this.away = breakdown && !heard.KickBack;
    if(this.away) {
      this.awaySeconds += elapsedSeconds;
    } else {
      this.returnOwed |= this.awaySeconds >= AwayForSeconds;
      this.awaySeconds = 0;
    }
  }

  /// <summary>
  /// Whether this beat changes the colour, or null to leave it to the grid's bar count.
  /// </summary>
  /// <param name="downbeat">Whether the beat is the first of its bar.</param>
  /// <param name="bars">Bars between changes, zero meaning every beat.</param>
  internal bool? ShouldChange(bool downbeat, int bars) {
    if(bars <= 0 || !this.following) {
      return null;
    }

    if(this.returnOwed) {
      return true;
    }

    if(!downbeat) {
      return false;
    }

    int barsIn = this.barsSinceChange + 1;
    if(this.breakdownOwed) {
      this.breakdownOwed = false;

      return barsIn >= FreshBars;
    }

    return barsIn >= (this.away ? LongestHoldBars : bars);
  }

  /// <summary>Counts a beat the engine has rendered, whatever decided its colour.</summary>
  internal void Land(bool downbeat, bool changed) {
    if(changed) {
      this.barsSinceChange = 0;
      this.returnOwed = false;
    } else if(downbeat) {
      this.barsSinceChange++;
    }
  }

  private void Forget() {
    this.inBreakdown = false;
    this.away = false;
    this.awaySeconds = 0;
    this.breakdownOwed = false;
    this.returnOwed = false;
    this.following = false;
  }
}
