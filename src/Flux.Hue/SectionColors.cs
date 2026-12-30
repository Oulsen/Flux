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
  /// The same for a kick that was back in this breakdown before: a roll and a short stop ahead
  /// of the drop. Longer than the detector's second thoughts, which ran to 0.7 seconds.
  /// </summary>
  private const double AwayAgainForSeconds = 1;

  /// <summary>
  /// A return takes no colour when the last is newer than this, in beats. The beat detector
  /// moves the bar to a drop it hears, which takes a colour a moment before the kick counts as
  /// back here.
  /// </summary>
  private const int FreshBeats = 4;

  /// <summary>
  /// A breakdown keeps the colour the room already has when that is newer than this, in bars,
  /// so the count and the breakdown do not change it twice in a row.
  /// </summary>
  private const int FreshBars = 2;

  private bool inBreakdown;

  /// <summary>How long the kick has been away, kept until it plays again.</summary>
  private double awaySeconds;

  private bool breakdownOwed;
  private bool returnOwed;
  private bool returned;
  private bool following;
  private int barsSinceChange;
  private int beatsSinceChange;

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
      this.returned &= !breakdown;
      this.following = true;
    }

    if(breakdown && !heard.KickBack) {
      this.awaySeconds += elapsedSeconds;
    } else if(heard.KickPlaying) {
      // A breakdown also ends on a held bass, or on having lasted too long, and then the
      // kick is still to come.
      if(this.awaySeconds >= (this.returned ? AwayAgainForSeconds : AwayForSeconds)) {
        this.returnOwed = true;
        this.returned = true;
      }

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

    if(this.returnOwed && this.beatsSinceChange + 1 >= FreshBeats) {
      return true;
    }

    if(!downbeat) {
      return false;
    }

    int barsIn = this.barsSinceChange + 1;
    if(this.breakdownOwed) {
      return barsIn >= FreshBars;
    }

    return barsIn >= (this.awaySeconds > 0 ? LongestHoldBars : bars);
  }

  /// <summary>Counts a beat the engine has rendered, whatever decided its colour.</summary>
  internal void Land(bool downbeat, bool changed) {
    // Owed to this beat or this downbeat only: under a phrase nobody asks, and what was heard
    // there must not turn up when the phrases end.
    this.returnOwed = false;
    this.breakdownOwed &= !downbeat;

    if(changed) {
      // What is left of a bar the colour changed in is not a bar.
      this.barsSinceChange = downbeat ? 0 : -1;
      this.beatsSinceChange = 0;
      return;
    }

    this.beatsSinceChange++;
    if(downbeat) {
      this.barsSinceChange++;
    }
  }

  /// <summary>Counts from here: the last beat rendered turned out to be bar one.</summary>
  internal void Restart() {
    this.Land(downbeat: true, changed: true);
  }

  private void Forget() {
    this.inBreakdown = false;
    this.awaySeconds = 0;
    this.breakdownOwed = false;
    this.returnOwed = false;
    this.returned = false;
    this.following = false;
  }
}
