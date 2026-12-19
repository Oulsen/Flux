using Flux.Beat;

namespace Flux.Audio;

/// <summary>
/// Everything the detector concluded from one frame. The web layer reads the last
/// decision, a value safe to hand across a thread, because the detector runs on
/// the analyzer thread and is not thread-safe.
/// </summary>
/// <param name="Strength">What this frame was judged to be.</param>
/// <param name="Drop">Whether this frame is the return out of a breakdown.</param>
/// <param name="Flux">The spectral flux measured, which the threshold is compared against.</param>
/// <param name="Bpm">The current tempo estimate, or zero before there is one.</param>
/// <param name="Locked">Whether that estimate has settled.</param>
/// <param name="BeatsDetected">Onsets accepted since the last reset.</param>
/// <param name="LastBeatMicros">When the last onset was accepted, or null if there has not been one.</param>
/// <param name="Confidence">How much the detector trusts its own tempo, 0 to 1.</param>
/// <param name="Timeline">
/// A timeline to publish, or null when nothing changed; the grid is re-anchored on strong beats and
/// drops, not sixty times a second.
/// </param>
/// <param name="Rebase">
/// Whether <paramref name="Timeline"/> renumbers the beats (a drop or first estimate), so the grid
/// shifts its bar anchor instead of counting drift.
/// </param>
internal readonly record struct BeatDecision(
  BeatStrength Strength,
  bool Drop,
  double Flux,
  double Bpm,
  bool Locked,
  long BeatsDetected,
  double? LastBeatMicros,
  double Confidence,
  BeatTimeline? Timeline,
  bool Rebase);

/// <summary>
/// Finds the beat in a spectrum, one frame at a time.
///
/// A reimplementation of the beat detection in the SignalRGB scene this project
/// grew out of. That code had been watched against real music for a long time, so
/// its <em>numbers</em> are evidence and are transcribed exactly in
/// <see cref="AudioConstants"/>; its structure, a visualizer's main loop with a
/// beat detector woven through it, is not kept. It publishes
/// <see cref="BeatTimeline"/>s for the shared <see cref="BeatGrid"/> to count,
/// where the scene kept its own wall-clock grid, so an audio tempo is
/// interchangeable with a Link tempo.
///
/// It is pure: no device, no clock, no threads. Timing comes from the frame's
/// timestamp, so a recorded run replays identically.
/// </summary>
internal sealed class AudioBeatDetector {
  private int sensitivity;

  /// <summary>Recent flux values, for the adaptive threshold.</summary>
  private readonly List<double> fluxHistory = new List<double>(AudioConstants.HistoryMinFrames * 2);

  /// <summary>When onsets were accepted, in milliseconds, for the tempo estimate.</summary>
  private readonly List<double> beatTimes = new List<double>(AudioConstants.MaxBeatTimes);

  private int warmUpFramesLeft = AudioConstants.WarmUpFrames;
  private double? lastFrameMicros;
  private double previousKickEnergy;

  private double lastBeatMillis = double.NegativeInfinity;
  private double lastStrongBeatMillis = double.NegativeInfinity;
  private double? lastBeatMicros;
  private long beatsDetected;

  private double bpm;
  private double smoothedBpm;
  private bool locked;
  private double lockedAtMillis;

  /// <summary>
  /// Spread of the intervals the last estimate was drawn from, as a fraction of
  /// their mean. Not in the scene, which computes it only when deciding to lock:
  /// confidence has to be reported every frame, and this is the only measurement
  /// the detector has of its own reliability.
  /// </summary>
  private double relativeSpread = 1.0;

  private bool wasQuiet;
  private double quietSinceMillis;
  private double lastDropMillis = double.NegativeInfinity;
  private int recentDrops;
  private double? dropWindowStartMillis;

  private bool published;
  private double anchorBeat;
  private double anchorMicros;

  /// <param name="sensitivity">
  /// The scene's beat sensitivity, 1 to 100. Clamped rather than rejected: it
  /// arrives from configuration that has already been validated, and a detector
  /// that refuses to run is a worse answer than one that runs at the nearest legal
  /// setting.
  /// </param>
  public AudioBeatDetector(int sensitivity = AudioConstants.DefaultSensitivity) {
    this.Sensitivity = sensitivity;
  }

  /// <summary>
  /// The sensitivity in use, clamped to 1 to 100.
  ///
  /// Settable while frames are running, because the page moves it mid-track. Written
  /// from a socket thread and read on the capture thread once a frame, so it is one
  /// int read and written whole: a frame sees the old value or the new one.
  /// </summary>
  public int Sensitivity {
    get => Volatile.Read(ref this.sensitivity);
    set => Volatile.Write(ref this.sensitivity, Math.Clamp(value, AudioConstants.MinSensitivity, AudioConstants.MaxSensitivity));
  }

  /// <summary>
  /// Judges one frame.
  ///
  /// Called on the analyzer thread, once per frame, in order. Out-of-order or
  /// repeated frames are not handled and do not occur: the analyzer never fires
  /// two frames for one deadline.
  /// </summary>
  public BeatDecision Observe(SpectrumFrame frame) {
    ArgumentNullException.ThrowIfNull(frame);

    double nowMillis = frame.TimestampMicros / 1000.0;
    double elapsedSeconds = this.lastFrameMicros is double previous
      ? (frame.TimestampMicros - previous) / 1_000_000.0
      : 1.0 / AudioConstants.FrameRateHz;
    this.lastFrameMicros = frame.TimestampMicros;

    double energy = frame.Kick;
    bool drop = this.CheckForDrop(energy, nowMillis);

    double flux = Math.Max(0, energy - this.previousKickEnergy);
    this.previousKickEnergy = energy;

    double threshold = this.UpdateThreshold(flux, elapsedSeconds);

    BeatStrength strength = BeatStrength.None;

    if(this.warmUpFramesLeft > 0) {
      // The smoothed spectrum climbs from silence over the first few frames after a
      // start or a device change, and that climb is a rising flux with no music
      // behind it. The scene never saw this: its host handed it an already running
      // spectrum. Ignoring the ramp costs a third of a second and saves a phantom
      // onset from entering the tempo estimate, where one bad interval costs far
      // longer than that.
      this.warmUpFramesLeft--;
    } else {
      strength = this.Judge(frame, flux, threshold, energy, nowMillis);
    }

    return this.Decide(frame, strength, drop, flux);
  }

  /// <summary>
  /// Forgets everything: a different device, or audio that stopped arriving.
  ///
  /// Everything, including the tempo, and that is the point. The alternative is
  /// keeping a tempo across a gap of unknown length, which produces a timeline
  /// whose anchor is somewhere in the silence and a beat display confidently in the
  /// wrong place. A source with nothing to say should say nothing.
  /// </summary>
  public void Reset() {
    this.fluxHistory.Clear();
    this.beatTimes.Clear();

    this.warmUpFramesLeft = AudioConstants.WarmUpFrames;
    this.lastFrameMicros = null;
    this.previousKickEnergy = 0;

    this.lastBeatMillis = double.NegativeInfinity;
    this.lastStrongBeatMillis = double.NegativeInfinity;
    this.lastBeatMicros = null;
    this.beatsDetected = 0;

    this.bpm = 0;
    this.smoothedBpm = 0;
    this.locked = false;
    this.lockedAtMillis = 0;
    this.relativeSpread = 1.0;

    this.wasQuiet = false;
    this.quietSinceMillis = 0;
    this.lastDropMillis = double.NegativeInfinity;
    this.recentDrops = 0;
    this.dropWindowStartMillis = null;

    this.published = false;
    this.anchorBeat = 0;
    this.anchorMicros = 0;
  }

  /// <summary>
  /// Looks for the moment a breakdown ends.
  ///
  /// A drop is the one event in a track where the "1" is unambiguous, which is why
  /// it is worth detecting at all: it is the only downbeat audio analysis can find
  /// without being told. The three conditions are all necessary. Silence for long
  /// enough rules out a passing gap, a ratio against the quiet passage rules out a
  /// gradual build, and an absolute energy floor rules out the ratio's own failure
  /// mode, where any rise out of near-silence is five times something near zero.
  /// </summary>
  private bool CheckForDrop(double energy, double nowMillis) {
    if(this.dropWindowStartMillis is not double windowStart
      || nowMillis - windowStart > AudioConstants.DropCountWindowMillis) {
      this.recentDrops = 0;
      this.dropWindowStartMillis = nowMillis;
    }

    if(energy < AudioConstants.QuietEnergyThreshold) {
      if(!this.wasQuiet) {
        this.quietSinceMillis = nowMillis;
        this.wasQuiet = true;
      }

      return false;
    }

    bool wasQuietLongEnough = this.wasQuiet
      && nowMillis - this.quietSinceMillis > AudioConstants.MinQuietForDropMillis;
    bool allowed = nowMillis - this.lastDropMillis > AudioConstants.DropCooldownMillis
      && this.recentDrops < AudioConstants.MaxDropsPerWindow;

    this.wasQuiet = false;

    if(!wasQuietLongEnough || !allowed) {
      return false;
    }

    double ratio = energy / (this.previousKickEnergy + AudioConstants.DropRatioEpsilon);
    if(ratio <= AudioConstants.DropEnergyRatio || energy <= AudioConstants.DropMinEnergy) {
      return false;
    }

    this.lastDropMillis = nowMillis;
    this.recentDrops++;

    // The tempo survives a drop and the phase does not, which is the scene's own
    // choice and the right one: a drop is where the bar restarts, not where the
    // track changes speed.
    this.beatTimes.Clear();

    return true;
  }

  /// <summary>
  /// Folds this frame's flux into the history and returns the bar an onset has to
  /// clear.
  ///
  /// Adaptive because a fixed threshold cannot work across a quiet intro and a
  /// mastered-loud chorus, and offset by a constant because the adaptive part alone
  /// goes to zero in silence, where every flicker then clears it.
  /// </summary>
  private double UpdateThreshold(double flux, double elapsedSeconds) {
    int length = Math.Max(
      AudioConstants.HistoryMinFrames,
      (int)(AudioConstants.HistorySeconds / Math.Max(elapsedSeconds, 1e-6)));

    this.fluxHistory.Add(flux);
    while(this.fluxHistory.Count > length) {
      this.fluxHistory.RemoveAt(0);
    }

    double total = 0;
    foreach(double value in this.fluxHistory) {
      total += value;
    }

    double average = total / this.fluxHistory.Count;
    double multiplier = AudioConstants.SensitivityBase
      - (this.Sensitivity / 100.0 * AudioConstants.SensitivitySpan);

    return (average * multiplier) + AudioConstants.FluxThresholdOffset;
  }

  /// <summary>
  /// Applies the four tests an onset has to pass, then the three more that make it
  /// a strong one.
  /// </summary>
  private BeatStrength Judge(
    SpectrumFrame frame,
    double flux,
    double threshold,
    double energy,
    double nowMillis) {
    // The last of the four is the one that earns its keep: bass has to dominate the
    // mids. Without it a loud snare on the backbeat is indistinguishable from a
    // kick, every other onset is spurious, and the tempo comes out doubled.
    bool onset = flux > threshold
      && energy > AudioConstants.MinEnergyFloor
      && nowMillis - this.lastBeatMillis > AudioConstants.MinBeatIntervalMillis
      && frame.Kick > frame.Mids * AudioConstants.KickOverMidRatio;

    if(!onset) {
      return BeatStrength.None;
    }

    this.lastBeatMillis = nowMillis;
    this.lastBeatMicros = frame.TimestampMicros;
    this.beatsDetected++;

    bool strong = flux > threshold * AudioConstants.StrongBeatFluxMultiplier
      && energy > AudioConstants.MinEnergyFloor * AudioConstants.StrongBeatEnergyMultiplier
      && nowMillis - this.lastStrongBeatMillis > AudioConstants.MinStrongBeatIntervalMillis;

    if(strong) {
      this.lastStrongBeatMillis = nowMillis;
    }

    this.RecordBeatTime(nowMillis);
    this.UpdateTempo(nowMillis);

    return strong ? BeatStrength.Strong : BeatStrength.Beat;
  }

  private void RecordBeatTime(double nowMillis) {
    double sinceLast = this.beatTimes.Count > 0 ? nowMillis - this.beatTimes[^1] : double.PositiveInfinity;

    // Unreachable as coded, because nothing closer than the minimum beat interval
    // gets this far. Kept because it says what the estimator is protecting itself
    // from, and a later change to that interval would wake it up.
    if(sinceLast <= AudioConstants.MinBeatSpacingForBpmMillis) {
      return;
    }

    this.beatTimes.Add(nowMillis);
    while(this.beatTimes.Count > AudioConstants.MaxBeatTimes) {
      this.beatTimes.RemoveAt(0);
    }
  }

  /// <summary>
  /// Re-estimates the tempo from the intervals between recent onsets.
  ///
  /// The median rather than the mean, for the same reason tap tempo uses one: the
  /// error is a missed kick or an extra one, not a general wobble, and a mean
  /// spreads a single mistake across the whole answer.
  /// </summary>
  private void UpdateTempo(double nowMillis) {
    if(this.beatTimes.Count < AudioConstants.MinBeatsForBpm) {
      return;
    }

    List<double> intervals = this.RecentIntervals();
    if(intervals.Count < AudioConstants.MinIntervalsForBpm) {
      return;
    }

    intervals.Sort();

    // The lower of the two middle values on an even count, which is what the scene
    // does. Transcribed rather than corrected to a true median: on a run of
    // intervals this short the difference is under a millisecond, and the tuning
    // that follows was done against this.
    double median = intervals[intervals.Count / 2];
    double rawBpm = 60_000.0 / median;

    double mean = this.MeasureSpread(intervals);

    if(this.locked) {
      this.Refine();
      this.MaybeUnlock(rawBpm, nowMillis);

      return;
    }

    this.SmoothOrLock(rawBpm, mean, nowMillis);
  }

  /// <summary>
  /// The intervals between recent onsets that fit the tempo band, with a missed kick folded back to
  /// one beat.
  /// </summary>
  private List<double> RecentIntervals() {
    double beatMillis = this.smoothedBpm > 0 ? 60_000.0 / this.smoothedBpm : 0;

    List<double> intervals = new List<double>(this.beatTimes.Count);
    for(int index = 1; index < this.beatTimes.Count; index++) {
      double interval = this.beatTimes[index] - this.beatTimes[index - 1];
      if(interval <= AudioConstants.BpmIntervalMinMillis || interval >= AudioConstants.BpmIntervalMaxMillis) {
        continue;
      }

      // A missed kick is not a tempo claim. Above 120 BPM a single missed kick
      // produces an interval that still fits the band, so a track with sparse
      // kicks feeds the estimate a mixture of true and doubled intervals that
      // never settles. An interval sitting on an exact multiple of the current
      // beat is therefore read as that many beats and divided down. The
      // tolerance is tight enough that the off-grid contamination the unlock
      // guards against can never fold - see docs/audio-constants.md.
      if(beatMillis > 0) {
        double beats = Math.Round(interval / beatMillis);
        if(beats >= 2 && Math.Abs((interval / beats) - beatMillis) <= beatMillis * AudioConstants.FoldTolerance) {
          interval /= beats;
        }
      }

      intervals.Add(interval);
    }

    return intervals;
  }

  /// <summary>Sets <see cref="relativeSpread"/> from the intervals and returns their mean.</summary>
  private double MeasureSpread(List<double> intervals) {
    double mean = 0;
    foreach(double interval in intervals) {
      mean += interval;
    }

    mean /= intervals.Count;

    double variance = 0;
    foreach(double interval in intervals) {
      variance += (interval - mean) * (interval - mean);
    }

    variance /= intervals.Count;
    this.relativeSpread = mean > 0 ? Math.Sqrt(variance) / mean : 1.0;

    return mean;
  }

  private void SmoothOrLock(double rawBpm, double mean, double nowMillis) {
    this.smoothedBpm = this.smoothedBpm == 0
      ? rawBpm
      : (this.smoothedBpm * AudioConstants.BpmSmoothingHeld) + (rawBpm * AudioConstants.BpmSmoothingFresh);
    this.bpm = this.smoothedBpm;

    if(this.beatTimes.Count >= AudioConstants.LockAfterBeats
      && this.relativeSpread < AudioConstants.LockMaxRelativeStdDev) {
      // Locking takes the mean rather than the median, deliberately: the median was
      // the robust choice while the estimate was still being argued about, and once
      // the intervals are known to be consistent the mean is the more precise of
      // the two.
      this.locked = true;
      this.lockedAtMillis = nowMillis;
      this.bpm = 60_000.0 / mean;
      this.smoothedBpm = this.bpm;
    }
  }

  /// <summary>
  /// Sharpens a locked tempo from the onsets since, instead of leaving it as
  /// minted.
  ///
  /// The scene froze the estimate at the moment of locking: a mean over at most
  /// nineteen intervals from the intro, quantized to the frame grid, so it carries
  /// a sampling error worth most of a BPM for the rest of the track. Re-deriving
  /// the tempo from the endpoints of a run divides that jitter by the whole span,
  /// and the existing smoothing keeps the readout calm.
  ///
  /// Only grid-consistent evidence refines: the longest suffix of intervals ending
  /// at the newest onset, each within the fold tolerance of a whole number of
  /// beats. A suffix, because a mix has an off-grid onset more often than once per
  /// window. The run must be worth as many beats as locking demands.
  /// </summary>
  private void Refine() {
    double beatMillis = 60_000.0 / this.smoothedBpm;
    double beats = 0;
    int first = this.beatTimes.Count - 1;

    for(int index = this.beatTimes.Count - 1; index >= 1; index--) {
      double interval = this.beatTimes[index] - this.beatTimes[index - 1];
      double count = Math.Round(interval / beatMillis);

      // The cap keeps the rounding honest: the tolerance is per beat, so past
      // four beats the acceptance windows of neighbouring counts would overlap
      // and a long gap could be counted wrong instead of being rejected.
      if(count < 1
        || count * AudioConstants.FoldTolerance >= 0.5
        || Math.Abs((interval / count) - beatMillis) > beatMillis * AudioConstants.FoldTolerance) {
        break;
      }

      beats += count;
      first = index - 1;
    }

    if(beats < AudioConstants.LockAfterBeats) {
      return;
    }

    double estimate = 60_000.0 * beats / (this.beatTimes[^1] - this.beatTimes[first]);

    this.smoothedBpm = (this.smoothedBpm * AudioConstants.BpmSmoothingHeld)
      + (estimate * AudioConstants.BpmSmoothingFresh);
    this.bpm = this.smoothedBpm;
  }

  /// <summary>
  /// Gives up a locked tempo, but only under protest.
  ///
  /// Twelve beats to lock; to unlock, a large disagreement, fifteen seconds of
  /// protection, and intervals consistent enough that the challenger could lock in
  /// its own right. The asymmetry is the point: a mix runs two tracks at once for
  /// far longer than a bar, and unlocking on the incoming track's first kick would
  /// throw away the tempo the floor is still dancing to.
  ///
  /// The consistency test is Flux's, not the scene's. Offbeat bass slipping past
  /// the kick gate yields a mixture of true and half-shifted intervals whose median
  /// can disagree with the lock; the scene adopted that outlier wholesale, a
  /// minute of wrong tempo from one bad window. A real track change yields
  /// intervals that agree with each other, a contaminated stretch does not.
  /// </summary>
  private void MaybeUnlock(double rawBpm, double nowMillis) {
    bool disagrees = Math.Abs(rawBpm - this.smoothedBpm) > AudioConstants.UnlockBpmDifference;
    bool oldEnough = nowMillis - this.lockedAtMillis > AudioConstants.UnlockAfterLockMillis;
    bool consistent = this.relativeSpread < AudioConstants.LockMaxRelativeStdDev;

    if(!disagrees || !oldEnough || !consistent) {
      return;
    }

    this.locked = false;
    this.smoothedBpm = rawBpm;
    this.bpm = rawBpm;
    this.beatTimes.Clear();
  }

  /// <summary>
  /// Turns this frame's conclusions into a decision, and decides whether the grid
  /// is told about it.
  ///
  /// Only two things move the timeline: a drop, which says where the bar starts,
  /// and a strong beat, which says where a beat is. Everything else is left alone,
  /// because a timeline republished sixty times a second is a timeline nothing
  /// downstream can tell has changed.
  /// </summary>
  private BeatDecision Decide(SpectrumFrame frame, BeatStrength strength, bool drop, double flux) {
    BeatTimeline? timeline = null;
    bool rebase = false;

    if(this.bpm > 0) {
      if(drop || !this.published) {
        // A drop renumbers from zero, and so does the first estimate there has ever
        // been. Both are statements that the old numbering means nothing, which is
        // exactly what the grid needs to hear to carry the bar anchor across the jump
        // instead of measuring it as drift.
        timeline = BeatTimeline.FromBpm(this.bpm, beat: 0, frame.TimestampMicros);
        rebase = true;

        this.anchorBeat = 0;
        this.anchorMicros = frame.TimestampMicros;
        this.published = true;
      } else if(strength == BeatStrength.Strong) {
        timeline = this.ReAnchor(frame.TimestampMicros);
      }
    }

    if(timeline is BeatTimeline candidate && !candidate.IsPlausible) {
      // Cannot happen from a bounded estimate, so this guards a future caller
      // rather than these two. It fails by publishing nothing instead of by putting
      // a nonsense tempo on stage.
      timeline = null;
      rebase = false;
    }

    return new BeatDecision(
      strength,
      drop,
      flux,
      this.bpm,
      this.locked,
      this.beatsDetected,
      this.lastBeatMicros,
      this.Confidence(),
      timeline,
      rebase);
  }

  /// <summary>
  /// Moves the anchor onto this beat without renumbering.
  ///
  /// This is the mitigation for the phase drift the plan named as the phase's
  /// biggest risk. A smoothed tempo extrapolated from one anchor is right about the
  /// interval and slowly wrong about the phase, so every strong beat moves the
  /// anchor onto a beat that was actually heard. The beat <em>number</em> is
  /// carried forward rather than reset, which is what keeps this a re-anchor: the
  /// grid measures a same-tempo republish as drift, and restarting at zero here would
  /// report every kick as a jump of however many beats had passed, pinning the one
  /// number that says whether the phase is holding.
  /// </summary>
  private BeatTimeline ReAnchor(double atMicros) {
    double microsPerBeat = 60_000_000.0 / this.bpm;

    // At least one: a strong beat is 350 ms apart at the closest, so rounding to
    // zero means the tempo estimate is badly wrong, and standing still would then
    // stack several heard beats onto one number.
    double elapsed = Math.Max(1, Math.Round((atMicros - this.anchorMicros) / microsPerBeat));

    this.anchorBeat += elapsed;
    this.anchorMicros = atMicros;

    return BeatTimeline.FromBpm(this.bpm, this.anchorBeat, atMicros);
  }

  /// <summary>
  /// How much the detector trusts its own tempo.
  ///
  /// Two ingredients, ordered so that the bands cannot overlap: a locked estimate
  /// always reports more than an unlocked one, because the lock is a qualitative
  /// statement about twelve consistent beats, and within each band the spread of
  /// the intervals is what varies. It exists so the source selector can show that
  /// audio is a worse bet than Link right now without the user having to switch to
  /// it and watch. The band edges live in <see cref="AudioConstants"/> with the
  /// rest of the numbers a reading depends on.
  /// </summary>
  private double Confidence() {
    if(this.bpm <= 0) {
      return 0;
    }

    double consistency = Math.Clamp(
      1.0 - (this.relativeSpread / (AudioConstants.ConfidenceSpreadRange * AudioConstants.LockMaxRelativeStdDev)),
      0,
      1);

    return this.locked
      ? AudioConstants.ConfidenceLockedFloor + (AudioConstants.ConfidenceLockedSpan * consistency)
      : AudioConstants.ConfidenceUnlockedCeiling * consistency;
  }
}
