using Flux.Audio;
using Flux.Beat;

namespace Flux.Hue;

/// <summary>
/// The pulse a beat knocks into the room: when it began, how much of a full one it is
/// worth, and which lights it reaches.
///
/// A ceiling and a depth rather than a floor and a peak, which is the arrangement that
/// cannot express nonsense: a floor given absolutely can be set above the ceiling, and
/// there is no sensible thing to do with that. Depth is also the number somebody means -
/// how much should a beat stand out - and it makes a short pulse usable, because a
/// shallow one puts a quick flash on top of a bright room instead of leaving a dark one.
/// The longer arguments for the gates and the ratchet are in <c>docs/light-engine.md</c>.
/// </summary>
internal sealed class BeatPulse {
  /// <summary>
  /// The dimmest a light is allowed to sit while a stream is open, as a fraction of the
  /// room's own ceiling.
  ///
  /// Asked for on 2026-09-11, after watching it: the lights should never go fully out,
  /// only down to their lowest setting. A depth of 100 is documented as fading to
  /// nothing, and the spatial share can take a light on a dead band to the floor whatever
  /// the depth, and a light that is off is indistinguishable from one that has stopped
  /// receiving anything.
  ///
  /// A fraction of the ceiling rather than an absolute value, so that turning the room
  /// down turns this down with it. <b>A brightness of zero is still black</b>: that is a
  /// blackout, somebody asking for no light rather than for a little.
  /// </summary>
  internal const double MinimumLitFraction = 0.05;

  /// <summary>
  /// Where a pulse is considered spent, as a fraction of its height.
  ///
  /// A tenth, which is what turns an exponential decay into a duration somebody can
  /// set. An exponential never reaches its floor, so "how long is the pulse" has no
  /// answer until a threshold is named, and naming one here means the number on the
  /// slider is the number of milliseconds the flash visibly lasts.
  /// </summary>
  private const double PulseSpentAt = 0.1;

  /// <summary>
  /// How long a pulse holds its peak before the fade begins, in milliseconds.
  ///
  /// A departure from the scene: its decay constant drove an on-screen indicator at 60
  /// frames a second, where the peak frame is guaranteed to be displayed, and a bulb is
  /// not a monitor. The bridge forwards at roughly 25 updates a second, so the top of a
  /// decay that falls the instant the beat lands exists for one stream frame and is
  /// resampled away (watching it beside the scene on 2026-09-11 showed the room never
  /// reaching the brightness the beat was worth). Two bridge frames is the shortest hold
  /// that guarantees the peak is forwarded.
  ///
  /// Capped at half the pulse in <see cref="DecayOf"/>, so a short pulse stays
  /// mostly a fade: hold plus fall still totals <see cref="LightSettings.PulseMs"/>.
  /// </summary>
  private const double PulseHoldMs = 80;

  /// <summary>
  /// How much of a full pulse the beat in the middle of a bar gets - beat three of four.
  ///
  /// <b>Beats are not all worth the same.</b> Every beat taking the room from its resting
  /// level to the top, twice a second for the length of a track, reads as a machine
  /// keeping time rather than as a light show: replaying the 2026-09-08 session showed
  /// nine tenths of a full pulse on nearly every beat. Music is heard as strong and weak
  /// beats - the downbeat, then the middle of the bar, then the rest - so the pulse
  /// follows that order. The downbeat keeps the whole pulse, which is also the beat the
  /// colour changes on.
  ///
  /// Departs from the scene, which flashed every beat alike. <b>Flux's own and reasoned
  /// rather than listened to</b>, like <see cref="OffBeatAccent"/>, and the two are the
  /// first numbers to move if the room looks too still or too busy.
  /// </summary>
  private const double MidBarAccent = 0.6;

  /// <summary>
  /// How much of a full pulse the remaining beats get - two and four of four.
  ///
  /// About a third: still a visible lift, so the tempo stays readable from across the
  /// room, but small enough that the downbeat stands out from them rather than being one
  /// flash in a row of equal ones. See <see cref="MidBarAccent"/>.
  /// </summary>
  private const double OffBeatAccent = 0.35;

  /// <summary>
  /// The most of a beat's pulse that a light's own band can reach between beats.
  ///
  /// Flux's own, with no counterpart in the scene, and it does one job: it keeps the
  /// shimmer under the punch. Each light follows its own band continuously so that hats
  /// lift the outer lights in the gaps where nothing is hitting the kick - without it the
  /// room is only ever a set of simultaneous flashes at different heights, which is what
  /// looking at nine channels of the live feed showed on 2026-09-11.
  ///
  /// Seven tenths: at a half the room still read as every light doing the same thing.
  /// It stays below one on purpose: the beat has to remain the loudest thing in the
  /// room or the pulse stops being legible as a beat.
  /// </summary>
  private const double ShimmerShare = 0.7;

  /// <summary>
  /// How long the lights take from their resting level back to full when the music stops
  /// before there was a beat. In silence nothing covers a jump, so it is a fade. <b>Flux's
  /// own</b>, reasoned and not listened to.
  /// </summary>
  private const double FillSeconds = 1;

  /// <summary>
  /// How far the lights are down at their resting level before the first beat, 0 at full to
  /// 1 at rest, from <see cref="Settle"/>.
  /// </summary>
  private double rest;

  /// <summary>When the last beat began its pulse, on the frame clock, or null before the first.</summary>
  private double? startedMicros;

  /// <summary>
  /// How hard the kick was hitting when the last beat landed, 0 to 1, and 1 when there is
  /// nothing to listen to.
  ///
  /// <b>This is what stops the room announcing a beat nobody can hear.</b> A grid keeps
  /// publishing beats through a breakdown, so a synchronous pulse through a passage with
  /// no kick in it is what a gate on the kick exists to prevent. Captured at the beat and
  /// then only ever raised while the pulse is alive (<see cref="Ratchet"/>), never
  /// followed downward: how hard this beat hit holds for the whole fade, where whether
  /// anything is playing at all is a fact about now. One with no audio, so a build driven
  /// by a clock alone pulses on every beat.
  /// </summary>
  private double strength = 1;

  /// <summary>
  /// How much of a full pulse the last beat was worth by where it fell in the bar, from
  /// <see cref="AccentOf"/>. One before the first beat, which never renders a pulse anyway.
  /// </summary>
  private double accent = 1;

  /// <summary>Begins the pulse of a beat that has arrived.</summary>
  /// <param name="beat">The beat, whose own scheduled moment is where the pulse started.</param>
  /// <param name="kickPresence">How present the kick is right now, or null with nothing to listen to.</param>
  /// <param name="quantum">Beats in a bar.</param>
  internal void Begin(BeatEvent beat, double? kickPresence, int quantum) {
    // The beat's own scheduled moment and not the frame's, so a frame that lands 8 ms
    // after a beat renders a pulse that is 8 ms old rather than one starting late. Over a
    // fade of a couple of hundred milliseconds that is an envelope instead of a staircase.
    this.startedMicros = beat.ScheduledMicros;
    this.strength = kickPresence is { } present ? Math.Clamp(present, 0, 1) : 1;
    this.accent = AccentOf(beat, quantum);
  }

  /// <summary>
  /// Raises the strength when the kick lands after its beat did, while the pulse is alive.
  ///
  /// The frame that consumes a beat runs ahead of the audio - the latency offset shifts
  /// it early on purpose - so a strength read at that one moment can be a reading of the
  /// gap before the kick. Bounded by the pulse's remaining life rather than a second
  /// window constant, because the decay already prices lateness: a hit arriving with the
  /// pulse nearly spent raises a strength that multiplies almost nothing.
  /// </summary>
  internal void Ratchet(double now, double? kickPresence, int pulseMs) {
    if(kickPresence is { } landing
      && this.startedMicros is { } started
      && now - started <= pulseMs * LightClock.MicrosPerMilli) {
      this.strength = Math.Max(this.strength, Math.Clamp(landing, 0, 1));
    }
  }

  /// <summary>
  /// Says whether music is playing, which before the first beat is something to answer. Down
  /// at once, since the first kick has to stand out, and back over <see cref="FillSeconds"/>.
  /// </summary>
  internal void Settle(bool musicPlaying, double elapsedSeconds) {
    this.rest = musicPlaying ? 1 : Math.Max(0, this.rest - (elapsedSeconds / FillSeconds));
  }

  /// <summary>
  /// How bright the lights are, given how long ago the last beat was.
  ///
  /// <b><paramref name="loudness"/> is what makes the pulse answer the music and not only
  /// the grid.</b> A beat during a breakdown is still a beat, and a grid driven by a clock
  /// goes on publishing beats after the track has finished, so a pulse of a fixed height
  /// would answer a break, a drop and a silent room identically. One means "no opinion",
  /// which is what a build with no audio gets. It is applied continuously rather than
  /// captured at the beat, so a track that stops mid-pulse does not finish it at the
  /// volume of the track that has stopped.
  /// </summary>
  /// <param name="now">The instant being rendered.</param>
  /// <param name="settings">The look in force.</param>
  /// <param name="loudness">The music's claim on the range above the floor.</param>
  /// <param name="intensity">How hard the passage is.</param>
  /// <param name="accentDrive">How far the beat's accent closes on the downbeat's, from <see cref="SectionLook"/>.</param>
  internal Envelope EnvelopeOf(double now, LightSettings settings, double loudness, double intensity, double accentDrive = 0) {
    double ceiling = settings.Brightness / (double)LightSettings.MaxPercent;

    if(settings.PulseMs <= 0 || (this.startedMicros is null && this.rest <= 0)) {
      // Two situations, one answer, and the answer is the ceiling in both. No pulse
      // means a steady colour: whoever turned it off asked for the colour, not for a
      // night light. Before the first beat, with nothing playing, there is no envelope to
      // be anywhere in, and full brightness is what tells somebody standing in the room
      // that the stream is open: a light sitting at its resting level looks exactly like
      // one that never was. With music playing it would hide everything the music does.
      //
      // A floor equal to the ceiling also makes the spatial scaling vanish rather than
      // needing a special case.
      return new Envelope(ceiling, ceiling, 1, 1, 1, 1);
    }

    double floor = Math.Max(
      ceiling * (1.0 - (settings.PulseDepth / (double)LightSettings.MaxPercent)),
      ceiling * MinimumLitFraction);
    double decay = 0;

    if(this.startedMicros is { } started) {
      decay = DecayOf(now - started, settings.PulseMs);
    } else {
      floor = ceiling - ((ceiling - floor) * this.rest);
    }

    double accented = this.accent + (accentDrive * (1 - this.accent));
    double size = accented * Math.Clamp(intensity, 0, 1);

    return new Envelope(floor, ceiling, decay, Math.Clamp(loudness, 0, 1), this.strength, size);
  }

  /// <summary>How much of a pulse is left at an age, 1 through its hold and falling to <see cref="PulseSpentAt"/> at its length.</summary>
  /// <param name="ageMicros">How long ago the pulse began.</param>
  /// <param name="pulseMs">How long it lasts, more than zero.</param>
  internal static double DecayOf(double ageMicros, int pulseMs) {
    double age = Math.Max(0, ageMicros);

    // Hold, then fall, together spanning exactly the pulse - see PulseHoldMs for why the
    // peak needs width at all. The cap keeps a short pulse mostly a fade, and it keeps
    // the fall's length positive without a special case.
    double pulseMicros = pulseMs * LightClock.MicrosPerMilli;
    double holdMicros = Math.Min(PulseHoldMs * LightClock.MicrosPerMilli, pulseMicros / 2);

    return age <= holdMicros
      ? 1
      : Math.Exp(Math.Log(PulseSpentAt) * (age - holdMicros) / (pulseMicros - holdMicros));
  }

  /// <summary>
  /// How much of a full pulse a beat gets by where it falls in the bar.
  ///
  /// Whole on the downbeat, <see cref="MidBarAccent"/> on the beat halfway through a bar
  /// that has one - three of four, four of six - and <see cref="OffBeatAccent"/> on the
  /// rest. Applied before any anchor as well, when the position counts from wherever the
  /// grid started: the colour already changes on that same position 1, so the strong
  /// pulse and the change land together, which beats every beat whole until somebody
  /// anchors.
  /// </summary>
  internal static double AccentOf(BeatEvent beat, int quantum) {
    if(quantum <= 1 || beat.PositionInBar == 1) {
      return 1;
    }

    bool midBar = quantum % 2 == 0 && quantum >= 4 && beat.PositionInBar == (quantum / 2) + 1;

    return midBar ? MidBarAccent : OffBeatAccent;
  }

  /// <summary>
  /// Whether a light at a given place on the axis takes the pulse of a beat at this
  /// position.
  ///
  /// <b>The downbeat reaches every light and each beat after it reaches one part of the
  /// room, moving outward</b> - with four to the bar, beat two the inner third of the
  /// lights, three the middle, four the outer - so over a bar the pulse travels from the
  /// middle of the room to its edges and the next downbeat gathers it again. Every light
  /// pulsing on the same instant is what makes a room look like a machine keeping time,
  /// whatever height each pulse is. Groups are by rank, the same rank
  /// <see cref="HuePicker.GroupOf"/> recovers. A light outside the group keeps its own
  /// band's shimmer, so between beats nothing goes still. Every light takes every pulse
  /// when there is no bar to travel through - two beats or fewer - or fewer lights than
  /// groups. <b>Flux's own</b>, and the scene had nothing like it.
  /// </summary>
  internal static bool TakesPulse(double at, int lights, int position, int quantum) {
    int groups = quantum - 1;
    if(position <= 1 || groups < 2 || lights < groups) {
      return true;
    }

    int rank = (int)Math.Round(Math.Clamp(at, 0, 1) * (lights - 1));
    int group = Math.Min(rank * groups / lights, groups - 1);

    return group == (position - 2) % groups;
  }

  /// <summary>
  /// How much of this frame's pulse a light at a given frequency takes, 0 to 1.
  ///
  /// Relative to whichever band is leading and not absolute: absolute energy would make
  /// the whole room dim during a quiet passage, and how hard the room hits overall is the
  /// envelope's question. <b>What leads is decided from the bands measured against
  /// themselves</b>, because raw, the kick band outweighs the others on essentially every
  /// frame of every track and the room was a fixed gradient - see
  /// <see cref="BandDynamics"/>. One, meaning the room's own envelope unchanged, whenever
  /// there is nothing to go on: no audio, no device, silence, or all three bands at zero.
  /// </summary>
  internal static double Share(SpectrumLevels? drive, double at) {
    if(drive is not { } bands) {
      return 1;
    }

    double peak = bands.Peak;

    return peak > 0 ? Math.Clamp(bands.At(at) / peak, 0, 1) : 1;
  }

  /// <summary>
  /// How far a light's own band lifts it between beats, 0 to <see cref="ShimmerShare"/>.
  ///
  /// Fed by the transient measure and not the level one: a band's level changes slowly,
  /// so lifting a light by it moved every light together. What each light needs in the
  /// gaps between beats is whether its own band is doing something now, a fast question
  /// with a different answer per band - what a hat pattern under a held chord looks like
  /// from the far side of a room. Zero with nothing to go on.
  /// </summary>
  internal static double Shimmer(SpectrumLevels? transient, double at) {
    return transient is { } bands ? Math.Clamp(bands.At(at), 0, 1) * ShimmerShare : 0;
  }
}
