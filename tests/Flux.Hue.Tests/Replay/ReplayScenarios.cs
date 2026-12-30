using Flux.Beat;

namespace Flux.Hue.Tests.Replay;

/// <summary>
/// The scenarios the golden frames are recorded from. Each is chosen to push the engine
/// through a different set of its decisions - the pulse, the hold, the strobe, the
/// colour changes by bar and by phrase, the anchor, the break's follow and wave, the
/// hat sparkle, the room resizing - and together they leave very little of the frame
/// path unvisited. The values are model music (see <see cref="ReplayScores"/>), so a
/// scenario says what the engine does with a shape of sound, not with a track.
/// </summary>
internal static class ReplayScenarios {
  /// <summary>
  /// A groove, a break, the drop that follows it and a faster tempo, then the source
  /// going away. Through it the look moves the way a person moves the sliders: depth and
  /// brightness, the pulse switched off and on, one colour split into two and three in
  /// each layout, the strobe held and then switched on, and held again once the beats
  /// have stopped.
  /// </summary>
  internal static IReadOnlyList<string> Track() {
    LightSettings look = new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 240, Movement: LightMovement.Off);
    ReplayRig rig = new ReplayRig(new ReplaySetup(look));
    rig.Room(5);
    object finger = new object();

    List<ReplayStep> score = ReplayScores.Track(
      seed: 1,
      quantum: 4,
      sections: [
        new Section(Passage.Groove, 8),
        new Section(Passage.Break, 5),
        new Section(Passage.Groove, 4),
        new Section(Passage.Groove, 4, Bpm: 140),
        new Section(Passage.Silence, 3),
      ],
      acts: [
        (9.0, r => r.Look(look with { Brightness = 70, PulseDepth = 100 })),
        (10.0, r => r.Look(look with { Brightness = 70, PulseDepth = 100, PulseMs = 0 })),
        (11.0, r => r.Look(look with { Brightness = 70, PulseDepth = 100 })),
        (12.0, r => r.Look(look with { ColorCount = 2 })),
        (14.0, r => r.Look(look with { ColorCount = 3, ColorLayout = LightColorLayout.Alternating })),
        (16.0, r => r.Look(look with { ColorCount = 3, ColorLayout = LightColorLayout.Random })),
        (17.5, r => r.Bridge.Strobe.Press(finger)),
        (18.3, r => r.Bridge.Strobe.Release(finger)),
        (19.0, r => r.Look(look with { ColorCount = 3, ColorLayout = LightColorLayout.Random, Strobe = true, StrobeCycle = 30 })),
        (20.0, r => r.Look(look with { ColorCount = 1 })),
        (22.0, r => r.Bridge.Strobe.Press(finger)),
        (23.0, r => r.Bridge.Strobe.Release(finger)),
      ]);

    return rig.Play(score);
  }

  /// <summary>
  /// A quiet room that comes alive, with the latency offset on, phrases from the grid,
  /// the downbeat anchored once after its beat and once before it, a press that arrives
  /// too late to matter, the offset moved back across a beat while the strobe is held,
  /// and the bar count moving between every beat and every few bars and between
  /// following the phrases and ignoring them.
  /// </summary>
  internal static IReadOnlyList<string> PhrasesAndAnchors() {
    LightSettings look = new LightSettings(LightPalette.Ocean, ColorChangeBars: 3, PulseMs: 400, ColorCount: 3, ColorLayout: LightColorLayout.Alternating, Movement: LightMovement.Off);
    ReplayRig rig = new ReplayRig(new ReplaySetup(look, OffsetMs: 120, Seed: 7));
    rig.Room(3);
    object finger = new object();

    double Moment(double beat) => beat * 500_000;

    List<ReplayStep> score = ReplayScores.Track(
      seed: 2,
      quantum: 4,
      sections: [
        new Section(Passage.Quiet, 2),
        new Section(Passage.Groove, 8),
        new Section(Passage.Dead, 1),
        new Section(Passage.Groove, 1),
        new Section(Passage.Break, 3, Beats: false),
        new Section(Passage.Groove, 3),
      ],
      anchors: [10, 16],
      acts: [
        (0.0, r => r.Engine.OnBarAligned(0)),
        (3.0, r => r.Grid.SetPhrases(new PhraseMap(
          [new PhraseMark(PhraseKind.Verse, 0, Moment(8)), new PhraseMark(PhraseKind.Chorus, 0, Moment(20)), new PhraseMark(PhraseKind.Outro, 0, Moment(28))],
          Moment(34)))),
        (5.03, r => r.Engine.OnBarAligned(Moment(10))),
        (6.0, r => r.Look(look with { ColorChangeBars = 0 })),
        (7.0, r => r.Look(look)),
        (7.9, r => r.Engine.OnBarAligned(Moment(16))),
        (12.5, r => r.Engine.OnBarAligned(Moment(22))),
        (13.0, r => r.Look(look with { FollowPhrases = false })),
        (14.5, r => r.Look(look with { FollowPhrases = false, ColorChangeBars = 0 })),
        (8.9, r => r.Bridge.Strobe.Press(finger)),
        (9.0, r => r.Bridge.TrySetLatencyOffset(-300)),
        (9.4, r => r.Bridge.Strobe.Release(finger)),
        (9.5, r => r.Bridge.TrySetLatencyOffset(120)),
        (16.0, r => r.Look(look with { ColorCount = 1 })),
      ]);

    return rig.Play(score);
  }

  /// <summary>
  /// Six beats to the bar, where the middle of the bar is the fourth beat and the pulse
  /// reaches the room in five parts, with the random layout, and a room that is resized
  /// twice, so the lifts the engine keeps are rebuilt.
  /// </summary>
  internal static IReadOnlyList<string> SixToTheBar() {
    LightSettings look = new LightSettings(LightPalette.Party, ColorChangeBars: 2, PulseMs: 180, PulseDepth: 60, ColorCount: 2, ColorLayout: LightColorLayout.Random, Movement: LightMovement.Off);
    ReplayRig rig = new ReplayRig(new ReplaySetup(look, Seed: 99, Quantum: 6));
    rig.Room(7);

    List<ReplayStep> score = ReplayScores.Track(
      seed: 3,
      quantum: 6,
      sections: [
        new Section(Passage.Groove, 4, Bpm: 128),
        new Section(Passage.Break, 2, Bpm: 128),
        new Section(Passage.Groove, 4, Bpm: 128),
      ],
      acts: [
        (5.0, r => r.Room(4)),
        (8.0, r => r.Room(9)),
        (9.0, r => r.Room(1)),
      ]);

    return rig.Play(score);
  }

  /// <summary>
  /// A build with no audio at all, one beat to the bar: the strobe switched on before
  /// there is any beat to flash on, the room as the shared colour alone and then as one
  /// light, a second colour asked of that one light, a stall that hands the engine more
  /// beats than it keeps, a beat that carries no tempo, and a pulse that runs for two
  /// seconds.
  /// </summary>
  internal static IReadOnlyList<string> LinkWithoutAudio() {
    LightSettings look = new LightSettings(LightPalette.Warm, ColorChangeBars: 1, PulseMs: 100, Movement: LightMovement.Off);
    ReplayRig rig = new ReplayRig(new ReplaySetup(look, Seed: 5, Quantum: 1, WithAudio: false));

    List<ReplayStep> score = ReplayScores.Track(
      seed: 4,
      quantum: 1,
      sections: [
        new Section(Passage.Silence, 1),
        new Section(Passage.Groove, 6, Bpm: 90),
      ],
      acts: [
        (0.2, r => r.Look(look with { Strobe = true })),
        (0.8, r => r.Look(look)),
        (1.5, r => r.Room(1)),
        (2.0, r => r.Look(look with { ColorCount = 2 })),
        (3.0, r => r.Look(look with { Strobe = true, StrobeCycle = 100 })),
        (4.0, r => r.Look(look)),
        (4.5, r => r.Look(look with { PulseMs = 2000 })),
        (5.0, r => Stall(r, beats: 10)),
        (3.5, r => r.Engine.OnBeat(new BeatEvent(900, 1, IsBarAligned: false, Bpm: 0, r.Clock.NowMicros - 1_000, Bar: 900))),
      ]);

    return rig.Play(score);
  }

  /// <summary>
  /// Three beats to the bar, where the bar has no middle and the pulse reaches the room
  /// in two parts.
  /// </summary>
  internal static IReadOnlyList<string> Waltz() {
    LightSettings look = new LightSettings(LightPalette.Forest, ColorChangeBars: 1, PulseMs: 300, ColorCount: 2, Movement: LightMovement.Off);
    ReplayRig rig = new ReplayRig(new ReplaySetup(look, Seed: 11, Quantum: 3));
    rig.Room(3);

    List<ReplayStep> score = ReplayScores.Track(
      seed: 5,
      quantum: 3,
      sections: [new Section(Passage.Groove, 4, Bpm: 90)]);

    return rig.Play(score);
  }

  /// <summary>
  /// Music from the first frame with no tempo to go with it, the grid that then takes over,
  /// a tempo lost in the middle of the groove, and one that comes back faster.
  /// </summary>
  internal static IReadOnlyList<string> BeforeTheTempo() {
    LightSettings look = new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 240, Movement: LightMovement.Off);
    ReplayRig rig = new ReplayRig(new ReplaySetup(look, OffsetMs: 60, Seed: 13));
    rig.Room(5);

    List<ReplayStep> score = ReplayScores.Track(
      seed: 6,
      quantum: 4,
      sections: [
        new Section(Passage.Quiet, 0.5, Beats: false),
        new Section(Passage.Groove, 4, Beats: false),
        new Section(Passage.Groove, 3),
        new Section(Passage.Groove, 3, Beats: false),
        new Section(Passage.Groove, 3, Bpm: 140),
      ]);

    return rig.Play(score);
  }

  /// <summary>
  /// A full part long enough to be heard as one, in a room whose lights stand apart, so
  /// the movements across it play and change, then a break and the groove coming back.
  /// </summary>
  internal static IReadOnlyList<string> AcrossTheRoom(LightMovement busy) {
    LightSettings look = new LightSettings(LightPalette.Random, ColorChangeBars: 4, PulseMs: 240, Movement: busy);
    ReplayRig rig = new ReplayRig(new ReplaySetup(look, Seed: 17));
    rig.StandingRoom(5);

    List<ReplayStep> score = ReplayScores.Track(
      seed: 7,
      quantum: 4,
      sections: [
        new Section(Passage.Drop, 26),
        new Section(Passage.Break, 6),
        new Section(Passage.Drop, 8),
      ]);

    return rig.Play(score);
  }

  /// <summary>
  /// A full part with a snare on every second beat, long enough for it to be learned and for
  /// its lights to take two turns, then a break with neither snare nor hats.
  /// </summary>
  internal static IReadOnlyList<string> WithASnare(LightMovement busy) {
    LightSettings look = new LightSettings(LightPalette.Random, ColorChangeBars: 8, PulseMs: 240, Movement: busy);
    ReplayRig rig = new ReplayRig(new ReplaySetup(look, OffsetMs: 80, Seed: 23));
    rig.StandingRoom(6);

    List<ReplayStep> score = ReplayScores.Track(
      seed: 8,
      quantum: 4,
      sections: [
        new Section(Passage.Drop, 26, Snare: true),
        new Section(Passage.Break, 4),
      ]);

    return rig.Play(score);
  }

  /// <summary>
  /// A stall of the render loop, after which the scheduler's backlog arrives at once:
  /// more beats than the engine keeps, every one of them already due.
  /// </summary>
  private static void Stall(ReplayRig rig, int beats) {
    for(int beat = 0; beat < beats; beat++) {
      rig.Engine.OnBeat(new BeatEvent(800 + beat, 1, IsBarAligned: false, Bpm: 90, rig.Clock.NowMicros - ((beats - beat) * 1_000), Bar: 800 + beat));
    }
  }
}
