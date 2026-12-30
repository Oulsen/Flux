namespace Flux.Audio;

/// <summary>
/// The tempo behind a run of onsets, from every pair of them rather than from neighbours.
///
/// The gap between one kick and the next is only a beat in music with a kick on every beat. In
/// two-step drum and bass the gaps alternate between two and a half beats and one and a half,
/// and no average of those is the tempo. What does repeat is the bar: whatever the pattern, a
/// great many pairs of onsets lie a whole number of beats apart. So each tempo in the range is
/// scored by how many pairs it explains, over long enough that a fill or a stray bass note is
/// outvoted instead of believed.
///
/// Not the scene's, which took the median gap; <c>docs/audio-constants.md</c> has what each
/// gave on recordings. Pure, like the detector that owns it: it knows only the times it is given.
/// </summary>
internal sealed class TempoEstimator {
  /// <summary>Onset times inside the window, in milliseconds, oldest first.</summary>
  private readonly List<double> onsets = [];

  /// <summary>The time between every two of them, ascending.</summary>
  private readonly List<double> gaps = [];

  /// <summary>The last few single estimates, oldest first, whose median is the answer.</summary>
  private readonly List<double> estimates = [];

  /// <summary>The tempo, or zero before there is one.</summary>
  public double Bpm { get; private set; }

  /// <summary>Whether enough of the last estimates agree for the tempo to be relied on.</summary>
  public bool Locked { get; private set; }

  /// <summary>How many of the estimates it takes to lock agree with the answer, 0 to 1.</summary>
  public double Agreement { get; private set; }

  /// <summary>
  /// Whether the music has a kick on every beat: most of the last onsets came one beat after
  /// the one before. Not all of them, since a stray bass note or a kick that was missed does
  /// not change what kind of music it is.
  /// </summary>
  public bool IsSteady {
    get {
      int steady = 0;
      for(int index = Math.Max(1, this.onsets.Count - AudioConstants.SteadyGaps); index < this.onsets.Count; index++) {
        steady += this.IsBeatAfterPrevious(index) ? 1 : 0;
      }

      return steady >= AudioConstants.SteadyGapsNeeded;
    }
  }

  /// <summary>Whether the last onset came one beat after the one before it.</summary>
  public bool LastIsOnBeat => this.onsets.Count > 1 && this.IsBeatAfterPrevious(this.onsets.Count - 1);

  /// <summary>Takes in an onset and estimates again.</summary>
  public void Add(double nowMillis) {
    this.onsets.Add(nowMillis);
    this.onsets.RemoveAll(onset => nowMillis - onset > AudioConstants.TempoWindowMillis);

    if(this.onsets.Count < AudioConstants.MinBeatsForBpm) {
      return;
    }

    this.MeasureGaps();

    double candidate = this.BestCandidate();
    if(candidate <= 0) {
      return;
    }

    this.estimates.Add(this.Sharpen(candidate));
    if(this.estimates.Count > AudioConstants.TempoEstimatesKept) {
      this.estimates.RemoveAt(0);
    }

    this.Settle();
  }

  public void Reset() {
    this.onsets.Clear();
    this.gaps.Clear();
    this.estimates.Clear();
    this.Bpm = 0;
    this.Locked = false;
    this.Agreement = 0;
  }

  private bool IsBeatAfterPrevious(int index) {
    double beats = (this.onsets[index] - this.onsets[index - 1]) * this.Bpm / 60_000.0;

    return Math.Abs(beats - 1) <= AudioConstants.SteadyTolerance;
  }

  private void MeasureGaps() {
    this.gaps.Clear();
    for(int first = 0; first < this.onsets.Count; first++) {
      for(int second = first + 1; second < this.onsets.Count; second++) {
        this.gaps.Add(this.onsets[second] - this.onsets[first]);
      }
    }

    this.gaps.Sort();
  }

  /// <summary>
  /// The tempo that explains the most pairs, or zero when none explains any. The one already
  /// held stays unless another clearly explains more.
  /// </summary>
  private double BestCandidate() {
    int bestScore = 0;
    double best = 0;
    int heldScore = 0;
    double held = 0;

    for(double bpm = AudioConstants.TempoLowBpm; bpm <= AudioConstants.TempoHighBpm; bpm += AudioConstants.TempoStepBpm) {
      int score = this.PairsExplainedBy(bpm);
      if(score > bestScore) {
        bestScore = score;
        best = bpm;
      }

      if(score > heldScore && IsSameTempo(bpm, this.Bpm)) {
        heldScore = score;
        held = bpm;
      }
    }

    return heldScore * AudioConstants.TempoHoldMargin >= bestScore ? held : best;
  }

  private int PairsExplainedBy(double bpm) {
    double beatMillis = 60_000.0 / bpm;
    int pairs = 0;

    foreach(int beats in AudioConstants.TempoPairBeats) {
      pairs += this.FirstGapFrom((beats * beatMillis) + AudioConstants.TempoPairToleranceMillis)
        - this.FirstGapFrom((beats * beatMillis) - AudioConstants.TempoPairToleranceMillis);
    }

    return pairs;
  }

  /// <summary>
  /// The tempo the matching pairs give together, finer than the step the range is searched in.
  /// Total time over total beats, so the pairs far apart weigh most: the same jitter in an onset
  /// is a sixteenth of the error over sixteen beats.
  /// </summary>
  private double Sharpen(double bpm) {
    double beatMillis = 60_000.0 / bpm;
    double totalMillis = 0;
    double totalBeats = 0;

    foreach(int beats in AudioConstants.TempoPairBeats) {
      int end = this.FirstGapFrom((beats * beatMillis) + AudioConstants.TempoPairToleranceMillis);
      for(int index = this.FirstGapFrom((beats * beatMillis) - AudioConstants.TempoPairToleranceMillis); index < end; index++) {
        totalMillis += this.gaps[index];
        totalBeats += beats;
      }
    }

    return 60_000.0 * totalBeats / totalMillis;
  }

  /// <summary>Takes the median of the last estimates, and locks while most of them agree with it.</summary>
  private void Settle() {
    double[] sorted = [.. this.estimates.Order()];
    double median = sorted[sorted.Length / 2];
    int agreeing = sorted.Count(estimate => IsSameTempo(estimate, median));

    this.Bpm = median;
    this.Agreement = agreeing / (double)AudioConstants.TempoEstimatesKept;
    this.Locked = agreeing >= AudioConstants.TempoEstimatesToLock
      && sorted.Length == AudioConstants.TempoEstimatesKept;
  }

  private static bool IsSameTempo(double bpm, double other) {
    return Math.Abs(bpm - other) <= other * AudioConstants.TempoAgreement;
  }

  /// <summary>The index of the first gap no shorter than this, or the count when all are.</summary>
  private int FirstGapFrom(double millis) {
    int index = this.gaps.BinarySearch(millis);

    // Two pairs can be exactly as far apart, and the search lands on any one of them.
    while(index > 0 && this.gaps[index - 1] >= millis) {
      index--;
    }

    return index < 0 ? ~index : index;
  }
}
