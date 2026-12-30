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
/// beat detector woven through it, is not kept. That holds for what counts as a beat
/// and as a drop. The tempo and where the beat falls are Flux's own, in
/// <see cref="TempoEstimator"/> and <see cref="BeatPhase"/>. It publishes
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

  private readonly TempoEstimator tempo = new TempoEstimator();
  private readonly BeatPhase phase = new BeatPhase();

  private int warmUpFramesLeft = AudioConstants.WarmUpFrames;
  private double? lastFrameMicros;
  private double previousKickEnergy;

  private double lastBeatMillis = double.NegativeInfinity;
  private double lastStrongBeatMillis = double.NegativeInfinity;
  private double? lastBeatMicros;
  private long beatsDetected;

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

    this.phase.Add(nowMillis, flux, frame.Mids);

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
    this.tempo.Reset();
    this.phase.Reset();

    this.warmUpFramesLeft = AudioConstants.WarmUpFrames;
    this.lastFrameMicros = null;
    this.previousKickEnergy = 0;

    this.lastBeatMillis = double.NegativeInfinity;
    this.lastStrongBeatMillis = double.NegativeInfinity;
    this.lastBeatMicros = null;
    this.beatsDetected = 0;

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

    // The tempo survives a drop, which is the scene's own choice and the right one: a drop
    // is where the bar restarts, not where the track changes speed. Where the beat fell
    // before it says nothing about where it falls after.
    this.phase.Reset();
    this.lastDropMillis = nowMillis;
    this.recentDrops++;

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

    this.tempo.Add(nowMillis);

    return strong ? BeatStrength.Strong : BeatStrength.Beat;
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

    if(this.tempo.Bpm > 0) {
      if(drop || !this.published) {
        // A drop renumbers from zero, and so does the first estimate there has ever
        // been. Both are statements that the old numbering means nothing, which is
        // exactly what the grid needs to hear to carry the bar anchor across the jump
        // instead of measuring it as drift.
        this.anchorMicros = drop ? frame.TimestampMicros : this.FirstBeat(frame.TimestampMicros);
        this.anchorBeat = 0;
        this.published = true;

        timeline = BeatTimeline.FromBpm(this.tempo.Bpm, beat: 0, this.anchorMicros);
        rebase = true;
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
      this.tempo.Bpm,
      this.tempo.Locked,
      this.beatsDetected,
      this.lastBeatMicros,
      this.Confidence(),
      timeline,
      rebase);
  }

  /// <summary>
  /// Where the grid starts: on the beat nearest to the onset that gave the first tempo, since in
  /// a broken rhythm that onset is as likely to fall between two.
  /// </summary>
  private double FirstBeat(double atMicros) {
    return this.phase.BeatNearest(atMicros / 1000.0, this.tempo.Bpm, heldMillis: null) is double beatMillis
      ? beatMillis * 1000.0
      : atMicros;
  }

  /// <summary>
  /// Moves the anchor onto the beat nearest to a strong one, without renumbering.
  ///
  /// A tempo extrapolated from one anchor is right about the interval and slowly wrong about
  /// the phase, so every strong beat is a moment to put it right.
  ///
  /// With a kick on every beat that is onto the kick itself, whatever else is loud between the
  /// kicks, and a stray one moves nothing. In a broken rhythm a kick falls between two beats as
  /// often as on one, so there it is onto the beat <see cref="BeatPhase"/> finds.
  ///
  /// The beat <em>number</em> is carried forward rather than reset, which is what keeps this a
  /// re-anchor: the grid measures a same-tempo republish as drift, and restarting at zero here
  /// would report every kick as a jump of however many beats had passed, pinning the one
  /// number that says whether the phase is holding.
  /// </summary>
  private BeatTimeline ReAnchor(double atMicros) {
    double beatMicros = this.BeatAround(atMicros);

    // Never backwards: two strong beats can share a nearest beat, and the later one can move
    // it a little earlier.
    this.anchorBeat += Math.Max(0, Math.Round((beatMicros - this.anchorMicros) * this.tempo.Bpm / 60_000_000.0));
    this.anchorMicros = beatMicros;

    return BeatTimeline.FromBpm(this.tempo.Bpm, this.anchorBeat, beatMicros);
  }

  private double BeatAround(double atMicros) {
    if(this.tempo.IsSteady && this.tempo.LastIsOnBeat) {
      return atMicros;
    }

    double beatMicros = 60_000_000.0 / this.tempo.Bpm;
    double heldMicros = this.anchorMicros + (Math.Round((atMicros - this.anchorMicros) / beatMicros) * beatMicros);

    return !this.tempo.IsSteady && this.phase.BeatNearest(atMicros / 1000.0, this.tempo.Bpm, heldMicros / 1000.0) is double beatMillis
      ? beatMillis * 1000.0
      : heldMicros;
  }

  /// <summary>
  /// How much the detector trusts its own tempo.
  ///
  /// Two ingredients, ordered so that the bands cannot overlap: a locked tempo always reports
  /// more than an unlocked one, because the lock is a qualitative statement about twelve
  /// beats, and within each band it is how many of the last estimates agree that varies. It
  /// exists so the source selector can show that audio is a worse bet than Link right now
  /// without the user having to switch to it and watch. The band edges live in
  /// <see cref="AudioConstants"/> with the rest of the numbers a reading depends on.
  /// </summary>
  private double Confidence() {
    if(this.tempo.Bpm <= 0) {
      return 0;
    }

    return this.tempo.Locked
      ? AudioConstants.ConfidenceLockedFloor + (AudioConstants.ConfidenceLockedSpan * this.tempo.Agreement)
      : AudioConstants.ConfidenceUnlockedCeiling * this.tempo.Agreement;
  }
}
