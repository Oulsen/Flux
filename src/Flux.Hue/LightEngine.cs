using Flux.Audio;
using Flux.Beat;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flux.Hue;

/// <summary>
/// Turns beats into one colour, evaluated fresh on every frame.
///
/// Two layers at two rates, which is the whole design. A hue is chosen every few bars
/// and slides toward its new value; brightness is knocked up on every beat and fades.
/// Separating them stops the lights either sitting still between colour changes or
/// strobing through the palette four times a bar.
///
/// This type owns the frame: the beat queue, the order things are decided in and the two
/// locks. The looks are parts it calls - <see cref="HuePicker"/>, <see cref="BeatPulse"/>,
/// <see cref="HeardKicks"/>, <see cref="Sparkles"/>, <see cref="BreakFollow"/>, <see cref="SectionLook"/>,
/// <see cref="RoomMovement"/>, <see cref="SnareAccents"/> and <see cref="StrobeFlash"/> - each declaring its own tuned numbers
/// and whether they are the scene's or Flux's own.
///
/// <b>The latency offset is applied here and nowhere else.</b> It has to shift both the
/// pulse and the colour change, and applying it at the one point where both are decided
/// is the only arrangement in which they cannot drift apart. Every other layer treats it
/// as a number to store, validate and display.
/// </summary>
internal sealed class LightEngine: ILightSource, IHostedService {
  /// <summary>
  /// How many un-rendered beats to hold before dropping the oldest.
  ///
  /// Beats keep arriving while the stream is stopped and nothing is draining them, so
  /// this is bounded on principle rather than in expectation. Dropping is safe here in
  /// a way it would not be with a running count: the colour-change interval is decided
  /// from <see cref="BeatEvent.Index"/> and <see cref="BeatEvent.PositionInBar"/>,
  /// which are absolute, so a lost beat cannot shift the phase of the changes.
  /// </summary>
  private const int MaxPendingBeats = 8;

  private readonly BeatScheduler scheduler;
  private readonly HueBridgeService bridge;
  private readonly IMonotonicClock clock;

  /// <summary>
  /// What the room sounds like, or null in a build with no audio at all.
  ///
  /// Null is an ordinary state and not a degraded one: Link supplies a tempo with no
  /// microphone anywhere near it, and that configuration lights every channel alike.
  /// Read through <see cref="IAudioSpectrum.Levels"/> and never
  /// <see cref="IAudioSpectrum.Spectrum"/>, which consumes the beat verdict the
  /// visualizer needs - see the argument on that method.
  /// </summary>
  private readonly IAudioSpectrum? spectrum;
  /// <summary>Guards <see cref="pending"/>, <see cref="alignedAtMicros"/>: what the beat handlers write.</summary>
  private readonly Lock gate = new();

  /// <summary>
  /// Held for the whole of a render, so the stream and the preview take turns. Its own
  /// lock rather than <see cref="gate"/>, which the beat handler takes on the scheduler's
  /// thread and must never wait behind a render.
  /// </summary>
  private readonly Lock renderGate = new();
  private readonly Queue<BeatEvent> pending = new(MaxPendingBeats);

  /// <summary>
  /// Each band as a fraction of its own recent loudest, which is the only form in which
  /// the three can be compared - see <see cref="BandDynamics"/> for why the raw levels
  /// cannot be.
  /// </summary>
  private readonly BandDynamics dynamics = new();

  private readonly HuePicker hues;
  private readonly BeatTiming timing = new();
  private readonly BeatPulse pulse = new();
  private readonly HeardKicks heardKicks = new();
  private readonly Sparkles sparkles = new();
  private readonly BreakFollow breakFollow = new();
  private readonly SectionLook section = new();
  private readonly SectionColors sectionColors = new();
  private readonly RoomMovement movement = new();
  private readonly SnareBeats snareBeats = new();
  private readonly SnareAccents snareAccents = new();
  private readonly PassageLevel passage = new();

  /// <summary>
  /// The timestamp of a downbeat just set by an alignment, handed over by
  /// <see cref="OnBarAligned"/> and not yet taken by the frame path. Guarded by
  /// <see cref="gate"/>, since the alignment arrives on whatever thread pressed it.
  /// </summary>
  private double? alignedAtMicros;

  /// <summary>
  /// The newly anchored downbeat the frame path still owes a colour change, or null.
  ///
  /// This is what makes the anchor button answer on the beat it was pressed for. The bar
  /// count itself comes from the grid on every beat, so the cycle restarts from the
  /// anchor without help; what the count cannot do is change the colour on a beat that
  /// fired before the press, and a press usually lands a hair after the kick it means.
  /// Held by time rather than by index because the grid renumbers beats on a tempo
  /// change, and a moment in the music survives that where an index does not.
  /// </summary>
  private double? colorRestartMicros;

  /// <summary>
  /// Whether the pulse travels from the edges of the room in toward the centre rather
  /// than out from it, turned round at every colour change on a downbeat.
  ///
  /// The same roll on every bar of a track is a loop, and a loop is what the eye stops
  /// seeing after a minute. Turning it round where the colour changes ties the change in
  /// movement to the change in colour, so both mark the same moment in the music.
  /// </summary>
  private bool travelInward;

  private double? renderedAtMicros;

  /// <summary>
  /// The ordinary form.
  ///
  /// <paramref name="spectrum"/> is nullable and deliberately <b>not optional</b>: with a
  /// default, a registration that forgets to hand over the room's sound still compiles,
  /// and every symptom says the wiring is correct except the picture.
  /// </summary>
  public LightEngine(
    BeatScheduler scheduler,
    HueBridgeService bridge,
    IMonotonicClock clock,
    IAudioSpectrum? spectrum,
    ILogger<LightEngine> logger)
    : this(scheduler, bridge, clock, spectrum, logger, new Random()) {
  }

  /// <summary>
  /// The seeded form, for tests.
  ///
  /// The engine's whole output is a colour it chose at random, so a test that cannot
  /// fix the seed can only assert that something changed. With one, the exact hue a
  /// given beat produces is a fact.
  /// </summary>
  internal LightEngine(
    BeatScheduler scheduler,
    HueBridgeService bridge,
    IMonotonicClock clock,
    IAudioSpectrum? spectrum,
    ILogger<LightEngine> logger,
    Random random) {
    this.scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
    this.bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
    this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    this.spectrum = spectrum;
    ArgumentNullException.ThrowIfNull(logger);
    this.hues = new HuePicker(random);
  }

  /// <summary>
  /// Starts listening for beats.
  ///
  /// Subscribed here rather than in the constructor, which is the pattern
  /// <c>BeatBroadcaster</c> set: handing <c>this</c> to an event source before
  /// construction has finished is a hazard in general, and a beat handler attached by a
  /// constructor is one no test can get in front of. Subscribing happens even in a build
  /// with lights switched off: one bounded queue taking beats and dropping them a couple
  /// of times a second is cheaper than a second registration path.
  /// </summary>
  public Task StartAsync(CancellationToken cancellationToken) {
    this.scheduler.Beat += this.OnBeat;
    this.scheduler.BarAligned += this.OnBarAligned;

    return Task.CompletedTask;
  }

  public Task StopAsync(CancellationToken cancellationToken) {
    this.scheduler.Beat -= this.OnBeat;
    this.scheduler.BarAligned -= this.OnBarAligned;

    return Task.CompletedTask;
  }

  /// <summary>
  /// The colours for this instant.
  ///
  /// Called by the stream loop while a session is open and by <see cref="LightPreview"/>
  /// while none is, and serialised by <see cref="renderGate"/> so the two never run at
  /// once. Taking turns is safe because every piece of state integrates over the time
  /// since the last render, whoever made it; what they must not do is interleave.
  ///
  /// <b>Where a light is decides both how hard the beat hits it and, above one colour,
  /// which colour it is in.</b> A light near the centre follows the kick, one at the edge
  /// follows the top (<see cref="LightPlacements"/>), and with
  /// <see cref="LightSettings.ColorCount"/> above one the same axis splits the room into
  /// that many hues.
  /// </summary>
  public HueColor Render(ReadOnlySpan<LightPlacement> lights, Span<HueColor> colors) {
    lock(this.renderGate) {
      return this.RenderLocked(lights, colors);
    }
  }

  /// <summary>
  /// The room's one colour, with no geometry involved.
  ///
  /// For the tests, and for reasoning about the engine in isolation: everything the
  /// engine decides is visible in this one value, which is what makes an envelope and a
  /// palette assertable without a room to put them in.
  /// </summary>
  internal HueColor Render() {
    return this.Render([], []);
  }

  private HueColor RenderLocked(ReadOnlySpan<LightPlacement> lights, Span<HueColor> colors) {
    if(colors.Length < lights.Length) {
      throw new ArgumentException($"{lights.Length} light(s) need {lights.Length} colours, and {colors.Length} were offered.", nameof(colors));
    }

    HueConnection connection = this.bridge.Connection;
    LightSettings settings = connection.Light;
    int wanted = Math.Clamp(settings.ColorCount, 1, LightSettings.MaxColorCount);

    // Positive is early, which is the documented direction: the light path runs behind
    // the music, so the engine is asked to live slightly in the future.
    double clockMicros = this.clock.NowMicros;
    double now = clockMicros + (connection.LatencyOffsetMs * LightClock.MicrosPerMilli);

    // The frame's own length, taken once. The hue transition and the band references are
    // both integrating over it, and two readings of one interval is how a frame ends up
    // half a frame long in one place and a whole one in another.
    double? lastFrame = this.renderedAtMicros;
    double elapsedSeconds = lastFrame is { } previous ? Math.Max(0, now - previous) / LightClock.MicrosPerSecond : 0;
    this.renderedAtMicros = now;

    SpectrumLevels? heard = this.spectrum?.Levels();
    RoomSound? sound = this.Hear(heard, elapsedSeconds);

    this.snareBeats.Listen(clockMicros, heard);
    this.Consume(now, settings, sound?.KickPresence);
    this.pulse.Settle(sound is { Playing: true }, elapsedSeconds);
    this.heardKicks.Listen(now, clockMicros, sound, this.timing, settings.PulseMs);
    this.hues.Split(wanted, settings.Palette);
    this.hues.Slide(elapsedSeconds, lastFrame is null, wanted);

    // The phrases whatever FollowPhrases says, which is about the colours.
    Look look = this.section.Step(
      heard, sound, this.scheduler.Phrases, now, elapsedSeconds, BreakFollow.BarPhase(this.timing, now, this.scheduler.Quantum), this.scheduler.Quantum);
    this.sectionColors.Listen(this.section.Heard, elapsedSeconds);
    this.passage.Listen(heard, known: look.Hit > 0, elapsedSeconds);
    double accentDrive = SectionLook.AccentDrive(look);
    Envelope beat = this.pulse.EnvelopeOf(now, settings, sound?.Loudness ?? 1, sound?.Intensity ?? 1, accentDrive);
    Envelope envelope = this.passage.Shape(
      SectionLook.Shape(beat with { Heard = this.heardKicks.DriveOf(now, settings.PulseMs, sound, accentDrive) }, look),
      beat);

    // After everything above rather than instead of it, so the hue keeps sliding and
    // the bands keep being heard through a flash: the room between flashes is the
    // ordinary room, and it has to be where it would have been.
    if((settings.Strobe || this.bridge.Strobe.IsHeld) && StrobeFlash.IsFlash(now, this.timing, settings)) {
      return StrobeFlash.Flash(settings, lights.Length, colors);
    }

    HueColor shared = HueWheel.FromHue(this.hues.FirstHue, envelope.Level);

    if(lights.IsEmpty) {
      return shared;
    }

    Frame frame = new(now, clockMicros, elapsedSeconds, wanted, settings, envelope, heard is not null, sound, look, this.scheduler.Quantum);
    this.Paint(lights, colors, in frame);

    return shared;
  }

  /// <summary>
  /// What the room sounds like this frame, or null with nothing to listen to.
  ///
  /// Read once for the whole frame rather than per light: sampling it nine times would
  /// let the analyzer publish a new frame midway through and leave one half of the room
  /// a frame ahead of the other. Read even when there is no room to paint, so the
  /// references inside <see cref="BandDynamics"/> keep tracking - a stream opening should
  /// find them where the music has been - and before the beats are applied, because a
  /// beat's pulse is sized from what the kick is doing at the moment it lands.
  /// </summary>
  private RoomSound? Hear(SpectrumLevels? heard, double elapsedSeconds) {
    return heard is { } bands ? this.dynamics.Observe(bands, elapsedSeconds) : null;
  }

  private void Paint(ReadOnlySpan<LightPlacement> lights, Span<HueColor> colors, in Frame frame) {
    this.snareAccents.Resize(lights);
    this.snareAccents.Step(frame.Look, this.snareBeats.Steady, frame.Settings.Movement, frame.ElapsedSeconds);

    if(frame.Sound is { HatHit: true }) {
      this.sparkles.Start(
        frame.Now, lights.Length, this.hues.ColorRoll, frame.Settings.Movement, frame.Look.Ceiling, this.snareAccents.Playing);
    }

    this.passage.Resize(lights);
    this.passage.Step(frame.ElapsedSeconds);
    this.breakFollow.Resize(lights.Length);
    this.breakFollow.Track(frame.Sound?.KickPresence ?? 1, frame.ElapsedSeconds);
    double? wavePosition = BreakFollow.WavePosition(this.timing, frame.Now, frame.Quantum);
    this.movement.Resize(lights);
    this.movement.Step(
      frame.Look, frame.Listening, this.timing.Position, this.timing.BeatsIntoBar(frame.Now, frame.ClockMicros), frame.Quantum);

    for(int index = 0; index < lights.Length; index++) {
      colors[index] = this.ColorOf(index, lights.Length, lights[index].At, wavePosition, in frame);
    }
  }

  private HueColor ColorOf(int index, int lights, double at, double? wavePosition, in Frame frame) {
    double hue = this.hues.HueOf(HuePicker.GroupOf(at, lights, frame.Colors, this.hues.ColorRoll, frame.Settings.ColorLayout));
    double travel = this.travelInward ? 1 - at : at;
    double bandShare = BeatPulse.Share(frame.Sound?.Drive, at);
    double share = SectionLook.ShareOf(
      BeatPulse.TakesPulse(travel, lights, this.timing.Position, frame.Quantum),
      bandShare,
      frame.Look);
    double heardShare = SectionLook.ShareOf(takesPulse: true, bandShare, frame.Look);
    share = this.passage.ShareOf(index, this.snareAccents.ShareOf(index, this.movement.ShareOf(index, share, heardShare)));
    heardShare = this.passage.ShareOf(index, heardShare);

    double follow = this.breakFollow.FollowOf(frame.Sound?.Swell, at, travel, wavePosition);
    double target = Math.Max(BeatPulse.Shimmer(frame.Sound?.Transient, at), follow);
    double lift = Math.Max(this.breakFollow.Smooth(index, target, frame.ElapsedSeconds), this.sparkles.LiftOf(index, frame.Now));
    lift = this.passage.LiftOf(index, lift);
    double? buildWave = BreakFollow.WavePosition(this.timing, frame.Now, frame.Quantum, frame.Look.WaveCycles);
    lift = Math.Max(lift, SectionLook.LiftOf(frame.Look, at, buildWave));
    lift = Math.Max(lift, this.movement.GlowOf(index));
    lift = Math.Max(lift, this.snareAccents.LiftOf(index, frame.Now, frame.Settings.PulseMs));

    return HueWheel.FromHue(hue, frame.Envelope.LevelAt(share, lift, heardShare));
  }

  /// <summary>
  /// Takes a beat off the scheduler's thread and gets out of the way.
  ///
  /// Nothing is decided here. The beat carries the moment it was aimed at, and every
  /// question about it - has it happened yet under the current offset, does it change
  /// the colour - is answered on the frame that renders it. That is what lets the
  /// offset slider move mid-beat without the engine holding a stale decision.
  ///
  /// Internal rather than private so the tests can hand the engine a beat directly,
  /// without a real scheduler thread and real tempos.
  /// </summary>
  internal void OnBeat(BeatEvent beat) {
    lock(this.gate) {
      if(this.pending.Count >= MaxPendingBeats) {
        this.pending.Dequeue();
      }

      this.pending.Enqueue(beat);
    }
  }

  /// <summary>
  /// Takes note that the downbeat moved, so the frame path can give the anchored beat
  /// its colour change even when that beat has already been rendered.
  ///
  /// Internal for the same reason as <see cref="OnBeat"/>.
  /// </summary>
  /// <param name="downbeatMicros">The local timestamp of the beat that is now position 1.</param>
  internal void OnBarAligned(double downbeatMicros) {
    lock(this.gate) {
      this.alignedAtMicros = downbeatMicros;
    }
  }

  /// <summary>Applies every beat whose moment has arrived.</summary>
  /// <param name="now">The instant being rendered, already shifted by the latency offset.</param>
  /// <param name="settings">The look in force, which decides whether this beat changes the colour.</param>
  /// <param name="kickPresence">
  /// Whether a kick is playing right now at this track's own level, or null with nothing
  /// to listen to. Measured against the track's own kick and not the band's last second,
  /// because a drop's bassline fills the band and its kicks barely stand out from their
  /// own second (the drop pulsed at a fifth, 2026-09-30) - see <see cref="BandDynamics"/>.
  /// </param>
  private void Consume(double now, LightSettings settings, double? kickPresence) {
    this.TakeAlignment();

    int colorCount = Math.Clamp(settings.ColorCount, 1, LightSettings.MaxColorCount);
    PhraseMap? phrases = settings.FollowPhrases ? this.scheduler.Phrases : null;

    this.AnswerRestart(settings, colorCount);

    while(this.TryTakeBeat(now, out BeatEvent beat)) {
      this.Apply(beat, kickPresence, settings, colorCount, phrases);
    }

    this.pulse.Ratchet(now, kickPresence, settings.PulseMs);
  }

  private void TakeAlignment() {
    lock(this.gate) {
      if(this.alignedAtMicros is { } aligned) {
        this.colorRestartMicros = aligned;
        this.alignedAtMicros = null;
      }
    }
  }

  /// <summary>
  /// Gives the anchored downbeat its colour change when its beat has already been rendered.
  ///
  /// The anchored beat was rendered before the press was heard, carrying the count from
  /// before the anchor.
  /// Answering now is a frame or so after the beat the user meant, against a bar later
  /// if the change waited for the count. Judged by the last beat rendered and not by the
  /// clock, because the latency offset runs this path up to half a second ahead and the
  /// clock passing the downbeat says nothing about whether its beat has arrived.
  ///
  /// Bounded above as well, by the same half beat: a drop snaps to the nearest downbeat
  /// it already knows, which can be a beat or two behind the last one rendered, and
  /// answering then would change the colour partway through the bar. That restart is
  /// dropped rather than paid: the beats already carry the new count.
  /// </summary>
  private void AnswerRestart(LightSettings settings, int colorCount) {
    if(this.colorRestartMicros is not { } owed || this.timing.LastBeatMicros is not { } last) {
      return;
    }

    double sameBeat = this.timing.SameBeatMicros();

    if(last > owed + sameBeat) {
      this.colorRestartMicros = null;
      this.sectionColors.Restart();
    } else if(last >= owed - sameBeat) {
      this.colorRestartMicros = null;
      this.sectionColors.Restart();
      this.hues.Pick(settings.Palette, colorCount);
    }
  }

  private bool TryTakeBeat(double now, out BeatEvent beat) {
    lock(this.gate) {
      if(this.pending.Count == 0 || this.pending.Peek().ScheduledMicros > now) {
        beat = default;
        return false;
      }

      beat = this.pending.Dequeue();

      return true;
    }
  }

  private void Apply(BeatEvent beat, double? kickPresence, LightSettings settings, int colorCount, PhraseMap? phrases) {
    int quantum = this.scheduler.Quantum;

    this.timing.Land(beat);
    this.pulse.Begin(beat, kickPresence, quantum);

    // The anchored beat takes a colour whatever bar it was stamped with, since one that
    // fired just before the press still carries the pre-anchor count. Earlier beats are
    // left to that phase, which was still the right one for them.
    bool anchored = this.colorRestartMicros is { } restart
      && beat.ScheduledMicros >= restart - this.timing.SameBeatMicros();
    if(anchored) {
      this.colorRestartMicros = null;
    }

    // rekordbox's phrases know the sections ahead, so what is heard is for the rest.
    bool downbeat = beat.PositionInBar == 1;
    bool? heardChange = settings.FollowPhrases && phrases?.At(beat.ScheduledMicros + this.timing.SameBeatMicros()) is null
      ? this.sectionColors.ShouldChange(downbeat, settings.ColorChangeBars)
      : null;
    bool changed = anchored || (heardChange ?? ColorChanges.ShouldChange(beat, settings.ColorChangeBars, phrases, this.timing.PeriodMicros, quantum));
    this.sectionColors.Land(downbeat || anchored, changed);
    if(changed) {
      this.hues.Pick(settings.Palette, colorCount);

      // Only on a downbeat: a change on every beat would turn the travel round inside
      // the bar it is travelling through, which is no direction at all.
      if(downbeat) {
        this.travelInward = !this.travelInward;
      }
    }

    this.passage.Land(downbeat, changed);
    this.movement.Land(downbeat, changed, this.hues.ColorRoll, beat.Bpm, settings.Movement);
    this.snareBeats.Land(beat);
    this.snareAccents.Land(beat.ScheduledMicros, downbeat, this.snareBeats.Steady, this.snareBeats.OnSnare);
  }

  /// <summary>What one frame decided before any light is painted, handed to each light.</summary>
  private readonly record struct Frame(
    double Now,
    double ClockMicros,
    double ElapsedSeconds,
    int Colors,
    LightSettings Settings,
    Envelope Envelope,
    bool Listening,
    RoomSound? Sound,
    Look Look,
    int Quantum);
}
