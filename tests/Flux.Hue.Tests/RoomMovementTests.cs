using Flux.Beat;
using Flux.Hue.Tests.Replay;
using System.Globalization;
using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// The chases and sweeps across the room. The engine is driven with no audio, where every
/// part counts as full, so a frame shows the movement at its whole strength.
/// </summary>
public class RoomMovementTests {
  /// <summary>Three lights in a row, numbered so that neither their order nor their band follows it.</summary>
  private static readonly LightPlacement[] Row = [
    At(0, x: 1),
    At(1, x: -1),
    At(2, x: 0),
  ];

  [Fact]
  public void AChaseGoesThroughTheRoomByWhereTheLightsStandOneBeatAtATime() {
    EngineHarness harness = Silent();

    Assert.All(Beat(harness, 0, Row), brightness => Assert.Equal(1.0, brightness, 3));

    double[] two = Beat(harness, 1, Row);
    double[] three = Beat(harness, 2, Row);
    double[] four = Beat(harness, 3, Row);

    Assert.Equal(1, Brightest(two));
    Assert.Equal(2, Brightest(three));
    Assert.Equal(0, Brightest(four));
  }

  [Fact]
  public void TheMovementStepsOnTheBeatAndNotBeforeIt() {
    EngineHarness harness = Silent();
    Beat(harness, 0, Row);
    Beat(harness, 1, Row);

    harness.Engine.OnBeat(harness.BeatAt(2, harness.MomentOf(2)));
    double[] before = RenderAt(harness, harness.MomentOf(2) - 20_000, Row);
    double[] on = RenderAt(harness, harness.MomentOf(2), Row);

    Assert.Equal(1, Brightest(before));
    Assert.Equal(2, Brightest(on));
  }

  /// <summary>
  /// With the lights early, a frame is past the bar's end before the downbeat has been handed
  /// over, and the glow has to wait for it at the end of the line.
  /// </summary>
  [Fact]
  public void ASweepStaysAtItsEndUntilTheNextBarWhenTheLightsAreEarly() {
    EngineHarness harness = Silent(busy: LightMovement.Calm, offsetMs: 90);
    int bars = 0;

    for(long index = 0; index < 64; index++) {
      Beat(harness, index, Row);

      if(index % 4 == 3) {
        int[] brightest = [.. Enumerable.Range(0, 15).Select(step => Brightest(RenderAt(harness, harness.MomentOf(index) + 350_000 + (step * 10_000), Row)))];

        Assert.Single(brightest.Distinct());
        Assert.NotEqual(2, brightest[0]);
        bars++;
      }
    }

    Assert.Equal(16, bars);
  }

  /// <summary>Half a second early is most of two beats at this tempo, on a grid that runs perfectly.</summary>
  [Fact]
  public void AMovementKeepsGoingWhenTheLightsAreMoreThanABeatEarly() {
    const double Period = 60_000_000 / 175.0;
    EngineHarness harness = Silent(busy: LightMovement.Calm, offsetMs: 500);

    for(long index = 0; index < 32; index++) {
      double at = harness.Start + (index * Period);
      RenderAt(harness, at, Row);
      harness.Engine.OnBeat(harness.BeatAt(index, at) with { Bpm = 175 });
      RenderAt(harness, at, Row);

      // Just before the next beat, with the pulse long spent, only the glow tells them apart.
      double[] late = RenderAt(harness, at + Period - 5_000, Row);
      if(index % 4 != 0) {
        Assert.True(late.Max() - late.Min() > 0.01, $"The movement has stopped at beat {index}.");
      }
    }
  }

  /// <summary>A build and a breakdown ease away and never quite reach nothing.</summary>
  [Fact]
  public void WithoutAudioTheMovementComesBackSoonAfterABuild() {
    SectionLook section = new SectionLook();
    RoomMovement movement = new RoomMovement();
    movement.Resize(Row);
    PhraseMap phrases = new PhraseMap([new PhraseMark(PhraseKind.Verse, 0, 0), new PhraseMark(PhraseKind.Up, 0, 8_000_000), new PhraseMark(PhraseKind.Chorus, 0, 16_000_000)], EndMicros: 60_000_000);

    double glowing = 0;
    for(int frame = 0; frame < 32 * 50; frame++) {
      double seconds = frame / 50.0;
      Look look = section.Step(null, null, phrases, seconds * 1_000_000, 1 / 50.0, barPhase: seconds / 2 % 1, 4);
      movement.Step(look, listening: false, beatPosition: 3, into: 2, beats: 4);
      glowing = Row.Select((_, light) => movement.GlowOf(light)).Max();

      if(seconds is > 12 and < 16) {
        Assert.Equal(0, glowing);
      }

      if(seconds > 18) {
        Assert.True(glowing > 0, $"Nothing moves {seconds:F1} s in.");
      }
    }
  }

  [Fact]
  public void ADownbeatReachesEveryLightAlikeAndIsTheStrongestMoment() {
    EngineHarness harness = Silent();

    double[] downbeat = Beat(harness, 0, Row);
    for(long index = 1; index < 4; index++) {
      Assert.All(Beat(harness, index, Row), brightness => Assert.True(brightness < downbeat.Min()));
    }
  }

  [Fact]
  public void NoLightGoesDarkWhereThePulseFadesToNothing() {
    EngineHarness harness = Silent(LightSettings.Default with { PulseDepth = 100 });

    for(long index = 0; index < 64; index++) {
      Beat(harness, index, Row);
      double[] spent = RenderAt(harness, harness.MomentOf(index) + 450_000, Row);

      Assert.All(spent, brightness => Assert.True(brightness >= 0.05 - 1e-9, $"A light is at {brightness:F3}."));
    }
  }

  [Fact]
  public void TheSameMovementNeverPlaysTwiceInARow() {
    RoomMovement movement = new RoomMovement();
    movement.Resize(Room(9));
    List<int> played = [movement.Variant];

    for(int bar = 0; bar < 400; bar++) {
      movement.Step(new Look(1, 0, 1, 0, 1), listening: true, beatPosition: 1, into: 0, beats: 4);
      movement.Land(downbeat: true, colorChanged: true, colorRoll: (uint)bar * 7919, bpm: 120, LightMovement.Lively);
      if(movement.Variant != played[^1]) {
        played.Add(movement.Variant);
      }
    }

    // Every second bar picks, so a pick of the one already playing would leave the list short.
    Assert.Equal(201, played.Count);
    Assert.True(played.Distinct().Count() > movement.Variants / 2);
  }

  [Fact]
  public void AMovementStaysEightBarsWhereTheColourDoesNotChange() {
    RoomMovement movement = new RoomMovement();
    movement.Resize(Room(5));
    int first = movement.Variant;

    for(int bar = 1; bar < 8; bar++) {
      movement.Step(new Look(1, 0, 1, 0, 1), listening: true, beatPosition: 1, into: 0, beats: 4);
      movement.Land(downbeat: true, colorChanged: false, colorRoll: 1, bpm: 120, LightMovement.Lively);
      Assert.Equal(first, movement.Variant);
    }

    movement.Land(downbeat: true, colorChanged: false, colorRoll: 1, bpm: 120, LightMovement.Lively);

    Assert.NotEqual(first, movement.Variant);
  }

  [Fact]
  public void ComingBackFromABreakdownPicksAnotherMovementOnItsFirstBar() {
    RoomMovement movement = new RoomMovement();
    movement.Resize(Room(5));
    int before = movement.Variant;

    for(int bar = 0; bar < 16; bar++) {
      movement.Step(new Look(0.55, 0, 0, 0, 1), listening: true, beatPosition: 1, into: 0, beats: 4);
      movement.Land(downbeat: true, colorChanged: true, colorRoll: 1, bpm: 120, LightMovement.Lively);
    }

    Assert.Equal(before, movement.Variant);

    movement.Step(new Look(1, 0, 1, 0, 1), listening: true, beatPosition: 1, into: 0, beats: 4);
    movement.Land(downbeat: true, colorChanged: false, colorRoll: 1, bpm: 120, LightMovement.Lively);

    Assert.NotEqual(before, movement.Variant);
  }

  [Fact]
  public void OutsideAFullPartEveryLightKeepsItsOwnCutAndNothingGlows() {
    RoomMovement movement = new RoomMovement();
    movement.Resize(Row);
    movement.Step(new Look(0.55, 0, 0, 0, 1), listening: true, beatPosition: 3, into: 2, beats: 4);

    for(int light = 0; light < Row.Length; light++) {
      Assert.Equal(0.7, movement.ShareOf(light, present: 0.7, lit: 0.9));
      Assert.Equal(0.0, movement.GlowOf(light));
    }
  }

  [Theory]
  [InlineData(1)]
  [InlineData(3)]
  public void ARoomWithNoSpreadAnswersAsOneWithoutPositions(int lights) {
    LightPlacement[] together = [.. Enumerable.Range(0, lights).Select(index => new LightPlacement(index, index / 2.0, new LightPosition(0.5 + (index * 0.05), 0.5, 0)))];
    LightPlacement[] unplaced = [.. together.Select(light => light with { Position = default })];
    EngineHarness first = Silent();
    EngineHarness second = Silent();

    for(long index = 0; index < 40; index++) {
      Assert.Equal(Beat(first, index, unplaced), Beat(second, index, together));
    }
  }

  [Fact]
  public void TwoLightsApartTakeTurns() {
    LightPlacement[] pair = [At(0, x: -1), At(1, x: 1)];
    EngineHarness harness = Silent();
    Beat(harness, 0, pair);

    double[] two = Beat(harness, 1, pair);
    double[] three = Beat(harness, 2, pair);

    Assert.Equal(0, Brightest(two));
    Assert.Equal(1, Brightest(three));
  }

  [Fact]
  public void ABreakdownIsTheSameWhereverTheLightsStand() {
    IReadOnlyList<string> placed = Play(placed: true);
    IReadOnlyList<string> unplaced = Play(placed: false);

    // The break starts sixteen seconds in; three more for the full part to have let go.
    Assert.Equal(Between(unplaced, 19_000, 22_000), Between(placed, 19_000, 22_000));
    Assert.NotEqual(Between(unplaced, 12_000, 16_000), Between(placed, 12_000, 16_000));

    static IReadOnlyList<string> Play(bool placed) {
      ReplayRig rig = new ReplayRig(new ReplaySetup(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 240, Movement: LightMovement.Lively)));
      if(placed) {
        rig.StandingRoom(5);
      } else {
        rig.Room(5);
      }

      return rig.Play(ReplayScores.Track(seed: 1, quantum: 4, sections: [new Section(Passage.Drop, 16), new Section(Passage.Break, 6)]));
    }

    static IEnumerable<string> Between(IReadOnlyList<string> frames, int from, int to) {
      return frames.Where(frame => {
        int at = int.Parse(frame.Split(" | ")[0], CultureInfo.InvariantCulture);

        return at >= from && at < to;
      });
    }
  }

  [Fact]
  public void SwitchedOffTheRoomAnswersAsOneWithoutPositions() {
    LightPlacement[] unplaced = [.. Row.Select(light => light with { Position = default })];
    EngineHarness placed = Silent(busy: LightMovement.Off);
    EngineHarness without = Silent(busy: LightMovement.Off);

    for(long index = 0; index < 40; index++) {
      Assert.Equal(Beat(without, index, unplaced), Beat(placed, index, Row));
    }
  }

  [Fact]
  public void ACalmRoomOnlySweepsAndHoldsNoLightFarBack() {
    RoomMovement movement = new RoomMovement();
    movement.Resize(Row);

    for(int bar = 0; bar < 100; bar++) {
      movement.Step(new Look(1, 0, 1, 0, 1), listening: true, beatPosition: 1, into: 0, beats: 4);
      movement.Land(downbeat: true, colorChanged: true, colorRoll: (uint)bar * 7919, bpm: 120, LightMovement.Calm);
      Assert.Equal(MovementShape.Sweep, movement.Shape);

      for(int beat = 2; beat <= 4; beat++) {
        movement.Step(new Look(1, 0, 1, 0, 1), listening: true, beat, into: beat - 1, beats: 4);
        for(int light = 0; light < Row.Length; light++) {
          Assert.InRange(movement.ShareOf(light, present: 1, lit: 1), 0.6, 1);
        }
      }
    }
  }

  [Theory]
  [InlineData(LightMovement.Calm, 174, 2)]
  [InlineData(LightMovement.Calm, 124, 1)]
  [InlineData(LightMovement.Lively, 174, 1)]
  public void ASweepTakesTwoBarsInFastMusicOnlyInACalmRoom(LightMovement busy, double bpm, int bars) {
    RoomMovement movement = Playing(MovementShape.Sweep, busy, bpm);
    List<int> brightest = Crossing(movement, busy, bpm, bars);

    // From one end to the other in that many bars, and not at the end halfway.
    Assert.Equal(2, Math.Abs(PlaceInRow(brightest[0]) - PlaceInRow(brightest[^1])));
    Assert.All(brightest.Take(brightest.Count / 2), light => Assert.NotEqual(brightest[^1], light));
  }

  [Theory]
  [InlineData(174, new[] { 0, 0, 1, 1, 2, 2 })]
  [InlineData(124, new[] { 0, 1, 2, 0, 1, 2 })]
  public void ALivelyChaseGoesAtHalfSpeedInFastMusic(double bpm, int[] steps) {
    RoomMovement movement = Playing(MovementShape.Chase, LightMovement.Lively, bpm);
    List<int> places = [.. Crossing(movement, LightMovement.Lively, bpm, bars: 2).Select(PlaceInRow)];

    Assert.Equal(steps, places[0] == 0 ? places : places.Select(place => 2 - place));
  }

  [Fact]
  public void ChangingHowBusyTheRoomIsMidwayNeverLeavesTheRangeOfMovements() {
    EngineHarness harness = Silent();
    LightMovement[] all = Enum.GetValues<LightMovement>();

    for(long index = 0; index < 200; index++) {
      Assert.True(harness.Bridge.TrySetLightSettings(LightSettings.Default with { Movement = all[index / 3 % all.Length] }));

      Assert.All(Beat(harness, index, Room(9)), brightness => Assert.InRange(brightness, 0, 1));
    }
  }

  /// <summary>A movement on <see cref="Row"/> that has just begun the shape asked for, at its first bar.</summary>
  private static RoomMovement Playing(MovementShape shape, LightMovement busy, double bpm) {
    RoomMovement movement = new RoomMovement();
    movement.Resize(Row);

    for(uint bar = 0; bar < 200; bar++) {
      int before = movement.Variant;
      movement.Step(new Look(1, 0, 1, 0, 1), listening: true, beatPosition: 1, into: 0, beats: 4);
      movement.Land(downbeat: true, colorChanged: true, colorRoll: bar * 7919, bpm, busy);
      if(movement.Variant != before && movement.Shape == shape) {
        return movement;
      }
    }

    throw new InvalidOperationException($"No {shape} in 200 bars.");
  }

  /// <summary>Which light the movement is on most, on every beat after a downbeat.</summary>
  private static List<int> Crossing(RoomMovement movement, LightMovement busy, double bpm, int bars) {
    List<int> brightest = [];

    for(int bar = 0; bar < bars; bar++) {
      if(bar > 0) {
        movement.Land(downbeat: true, colorChanged: false, colorRoll: 0, bpm, busy);
      }

      for(int beat = 2; beat <= 4; beat++) {
        movement.Step(new Look(1, 0, 1, 0, 1), listening: true, beat, into: beat - 1, beats: 4);
        brightest.Add(Brightest([.. Enumerable.Range(0, Row.Length).Select(light => movement.ShareOf(light, present: 1, lit: 1))]));
      }
    }

    return brightest;
  }

  /// <summary>Where a light of <see cref="Row"/> stands, counted from the left.</summary>
  private static int PlaceInRow(int light) {
    return (int)Row[light].Position.X + 1;
  }

  private static LightPlacement At(int channel, double x) {
    return new LightPlacement(channel, channel / 2.0, new LightPosition(x, 0, 0));
  }

  private static LightPlacement[] Room(int lights) {
    return [.. Enumerable.Range(0, lights).Select(index => new LightPlacement(index, 0, new LightPosition(Math.Cos(index), Math.Sin(index), index % 2)))];
  }

  private static EngineHarness Silent(LightSettings? light = null, LightMovement busy = LightMovement.Lively, int offsetMs = 0) {
    return new EngineHarness((light ?? LightSettings.Default) with { Movement = busy }, offsetMs);
  }

  /// <summary>Delivers beat <paramref name="index"/> at its moment and answers each light's brightness on it.</summary>
  private static double[] Beat(EngineHarness harness, long index, LightPlacement[] room) {
    harness.Engine.OnBeat(harness.BeatAt(index, harness.MomentOf(index)));

    return RenderAt(harness, harness.MomentOf(index), room);
  }

  private static double[] RenderAt(EngineHarness harness, double micros, LightPlacement[] room) {
    double ahead = micros - harness.Clock.NowMicros;
    if(ahead > 0) {
      harness.Clock.Advance(TimeSpan.FromMicroseconds(ahead));
    }

    HueColor[] colors = new HueColor[room.Length];
    harness.Engine.Render(room, colors);

    return [.. colors.Select(Brightness)];
  }

  private static int Brightest(double[] brightness) {
    return Array.IndexOf(brightness, brightness.Max());
  }
}
