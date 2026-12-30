namespace Flux.Audio;

/// <summary>
/// Where in time the beat falls, once the tempo is known: every rise in the kick and the mids of
/// the last while, folded onto one beat, and the place where most of it piles up.
///
/// The last strong kick alone cannot say it. In two-step drum and bass one kick in two lands
/// half a beat off, so a grid that moves onto whichever kick was heard last swings back and
/// forth. The snare is on the beat, which is why the mids count here where the onsets
/// themselves ignore them.
///
/// Only for such rhythms. With a kick on every beat the detector goes by the kick and does not
/// ask, see <see cref="TempoEstimator.IsSteady"/>.
///
/// Flux's own; the numbers are derived in <c>docs/audio-constants.md</c>.
/// </summary>
internal sealed class BeatPhase {
  private readonly Queue<(double AtMillis, double Rise)> rises = new Queue<(double, double)>();
  private readonly double[] folded = new double[AudioConstants.PhaseBins];
  private double? previousMids;

  /// <summary>Takes in a frame.</summary>
  /// <param name="nowMillis">When it was heard.</param>
  /// <param name="kickRise">How far the kick band rose into it.</param>
  /// <param name="mids">Its mid band.</param>
  public void Add(double nowMillis, double kickRise, double mids) {
    this.rises.Enqueue((nowMillis, kickRise + Math.Max(0, mids - (this.previousMids ?? mids))));
    this.previousMids = mids;

    while(nowMillis - this.rises.Peek().AtMillis > AudioConstants.PhaseWindowMillis) {
      this.rises.Dequeue();
    }
  }

  public void Reset() {
    this.rises.Clear();
    this.previousMids = null;
  }

  /// <summary>The beat nearest to now, or null while too little has been heard to say.</summary>
  /// <param name="nowMillis">The instant to look around.</param>
  /// <param name="bpm">The tempo to fold at.</param>
  /// <param name="heldMillis">
  /// A beat of the grid as it is, or null when there is none yet. Its place is kept unless
  /// another clearly outweighs it, since moving the grid half a beat is seen by everybody in
  /// the room.
  /// </param>
  public double? BeatNearest(double nowMillis, double bpm, double? heldMillis) {
    if(this.rises.Count < AudioConstants.PhaseMinFrames) {
      return null;
    }

    double beatMillis = 60_000.0 / bpm;
    this.Fold(nowMillis, beatMillis);

    int bin = this.StrongestAround(0, AudioConstants.PhaseBins / 2);
    if(heldMillis is double place) {
      int held = this.StrongestAround(BinOf(place - nowMillis, beatMillis), AudioConstants.PhaseFollowBins);
      bin = this.WeightAt(held) * AudioConstants.PhaseHoldMargin >= this.WeightAt(bin) ? held : bin;
    }

    double offset = this.CentreOf(bin) / AudioConstants.PhaseBins * beatMillis;

    return nowMillis + (offset > beatMillis / 2 ? offset - beatMillis : offset);
  }

  private void Fold(double nowMillis, double beatMillis) {
    Array.Clear(this.folded);
    foreach((double atMillis, double rise) in this.rises) {
      // Squared, so one hit outweighs the ripple between hits.
      this.folded[BinOf(atMillis - nowMillis, beatMillis)] += rise * rise;
    }
  }

  private int StrongestAround(int bin, int reach) {
    int strongest = bin;
    for(int step = -reach; step <= reach; step++) {
      int near = Wrap(bin + step);
      if(this.WeightAt(near) > this.WeightAt(strongest)) {
        strongest = near;
      }
    }

    return strongest;
  }

  /// <summary>A bin with half of each neighbour, since a hit rarely falls in the middle of one.</summary>
  private double WeightAt(int bin) {
    return (this.folded[Wrap(bin - 1)] / 2) + this.folded[bin] + (this.folded[Wrap(bin + 1)] / 2);
  }

  /// <summary>Where inside a bin the weight sits, from what its neighbours hold.</summary>
  private double CentreOf(int bin) {
    double before = this.folded[Wrap(bin - 1)];
    double after = this.folded[Wrap(bin + 1)];
    double total = before + this.folded[bin] + after;

    return bin + 0.5 + (total > 0 ? (after - before) / total : 0);
  }

  private static int BinOf(double millis, double beatMillis) {
    double beats = millis / beatMillis;

    return Wrap((int)((beats - Math.Floor(beats)) * AudioConstants.PhaseBins));
  }

  private static int Wrap(int bin) {
    return (bin + AudioConstants.PhaseBins) % AudioConstants.PhaseBins;
  }
}
