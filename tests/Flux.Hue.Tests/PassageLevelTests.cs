using Flux.Audio;
using Xunit;

namespace Flux.Hue.Tests;

/// <summary>How the room follows the loudness of a passage, <see cref="PassageLevel"/>, with nine lights in a row.</summary>
public class PassageLevelTests {
  private const int Lights = 9;
  private const double Loud = 0.8;

  private static readonly Envelope Whole = new Envelope(Floor: 0.2, Ceiling: 1, Decay: 1, Loudness: 1, Strength: 1, Size: 1);

  private readonly PassageLevel passage = new();

  public PassageLevelTests() {
    this.passage.Resize(Row(Lights));
  }

  [Fact]
  public void APassageAsLoudAsTheTrackGetsTheWholeRoom() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(2), seconds: 10);

    Assert.Equal(Whole, this.passage.Shape(Whole, Whole));
    Assert.Equal(Lights, this.Playing());
  }

  [Fact]
  public void AQuietPassageIsDimmerAndPlayedByAThirdOfTheLights() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);

    Envelope quiet = this.passage.Shape(Whole, Whole);

    Assert.Equal(0.65, quiet.Ceiling, 2);
    Assert.Equal(0.13, quiet.Floor, 2);
    Assert.Equal(3, this.Playing());
  }

  [Fact]
  public void TheLouderItGetsTheMoreLightsPlay() {
    List<int> playing = [];
    foreach(double db in (double[])[14, 9, 7, 5, 2]) {
      PassageLevel level = new PassageLevel();
      level.Resize(Row(Lights));
      Play(level, Loud, seconds: 5);
      Play(level, Under(db), seconds: 15);
      playing.Add(Playing(level));
    }

    Assert.Equal(playing.Order(), playing);
    Assert.True(playing.Distinct().Count() >= 4, string.Join(", ", playing));
  }

  /// <summary>The lights that carry a quiet passage are spread over the row, whoever's turn it is.</summary>
  [Theory]
  [InlineData(4, 2, 1)]
  [InlineData(5, 2, 1)]
  [InlineData(6, 2, 2)]
  [InlineData(7, 2, 2)]
  [InlineData(9, 3, 2)]
  [InlineData(10, 3, 2)]
  [InlineData(20, 7, 1)]
  public void TheFewThatPlayAreSpreadOverTheRoom(int lights, int playing, int between) {
    this.passage.Resize(Row(lights));
    this.Play(Loud, seconds: 5);

    for(int turn = 0; turn < lights; turn++) {
      this.Play(Under(25), seconds: 8 - Math.Min(turn, 5));
      int[] now = [.. Enumerable.Range(0, lights).Where(light => this.passage.ShareOf(light, 1) > 0.5)];

      Assert.Equal(playing, now.Length);
      Assert.All(now.Zip(now.Skip(1)), pair => Assert.True(pair.Second - pair.First > between, string.Join(", ", now)));
      this.NextTurn();
    }
  }

  /// <summary>The default pulse holds its peak for 80 ms, which is what the first beat back has to be seen in.</summary>
  [Fact]
  public void TheFirstBeatBackReachesEveryLight() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);

    this.Play(Loud, seconds: 0.08);

    Assert.All(Enumerable.Range(0, Lights), light => Assert.True(this.passage.ShareOf(light, 1) > 0.75, $"Light {light}: {this.passage.ShareOf(light, 1):F2}"));
    Assert.True(this.passage.Level > 0.75, $"{this.passage.Level:F2}");
  }

  [Fact]
  public void AMomentKnownToBeLoudIsNotWaitedFor() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);

    this.passage.Listen(new SpectrumLevels(Under(16), 0, 0) { Generation = 1 }, known: true, 0.02);

    Assert.Equal(1, this.passage.Level);
    Assert.Equal(Lights, this.Playing());
  }

  [Fact]
  public void OneBangDoesNotMakeTheRestOfTheTrackQuiet() {
    this.Play(Under(13), seconds: 10);

    this.Play(Loud, seconds: 0.2);
    this.Play(Under(13), seconds: 10);

    Assert.Equal(1, this.passage.Level, 2);
  }

  [Fact]
  public void ALoudMomentLandsAtOnceAndAQuietOneSettlesIn() {
    this.Play(Loud, seconds: 5);

    this.Play(Under(16), seconds: 0.5);
    Assert.True(this.passage.Level > 0.9, $"After half a second: {this.passage.Level:F2}");

    this.Play(Under(16), seconds: 15);
    Assert.True(this.passage.Level < 0.05, $"After fifteen: {this.passage.Level:F2}");

    this.Play(Loud, seconds: 0.4);
    Assert.True(this.passage.Level > 0.9, $"Back: {this.passage.Level:F2}");
    Assert.Equal(Lights, this.Playing());
  }

  /// <summary>A bare kick has nothing between its hits, and is not quiet for it.</summary>
  [Fact]
  public void TheGapsBetweenTheKicksAreNotAQuietPassage() {
    double lowest = 1;
    for(int beat = 0; beat < 20; beat++) {
      this.Play(Loud, seconds: 0.15);
      this.Play(Under(35), seconds: 0.45);
      lowest = Math.Min(lowest, this.passage.Level);
    }

    Assert.True(lowest > 0.99, $"{lowest:F2}");
  }

  /// <summary>The first thing heard is as often a hit as not, and is no more the track's level than a bang is.</summary>
  [Fact]
  public void ASlowBareKickHasTheWholeRoomFromTheStart() {
    double lowest = 1;
    for(int beat = 0; beat < 8; beat++) {
      this.Play(Loud, seconds: 0.04);
      this.Play(Under(35), seconds: 0.62);
      lowest = Math.Min(lowest, this.passage.Level);
    }

    Assert.True(lowest > 0.97, $"{lowest:F2}");
  }

  [Fact]
  public void ATrackMasteredQuietlyGetsAFullShow() {
    this.Play(Under(16), seconds: 10);

    Assert.Equal(1, this.passage.Level, 2);
  }

  [Fact]
  public void AQuieterTrackAfterALoudOneGetsTheWholeRoomBack() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(8), seconds: 10);
    Assert.True(this.passage.Level < 0.7, $"At first: {this.passage.Level:F2}");

    this.Play(Under(8), seconds: 60);

    Assert.Equal(1, this.passage.Level, 2);
  }

  /// <summary>At a full pulse depth the resting level is already the dimmest there is.</summary>
  [Fact]
  public void ALightIsNeverDimmerThanTheDimmestItMaySit() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);

    Envelope deep = Whole with { Floor = 0.05 };
    Envelope quiet = this.passage.Shape(deep, deep);

    Assert.Equal(0.05, quiet.Floor, 3);
    Assert.All(Enumerable.Range(0, Lights), light => Assert.True(quiet.LevelAt(0, this.passage.LiftOf(light, 0), 0) >= 0.05));
  }

  /// <summary>With the pulse off, or a depth of nothing, somebody asked for a colour that never dips.</summary>
  [Fact]
  public void ASteadyColourStaysAsItIs() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);
    Envelope steady = Whole with { Floor = 1 };

    Assert.Equal(steady, this.passage.Shape(steady, steady));
  }

  /// <summary>A pulse too shallow for a held-back room has no range left in it, and is still not a steady colour.</summary>
  [Fact]
  public void AShallowPulseInABreakdownStillGetsDimmer() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);

    Envelope quiet = this.passage.Shape(Whole with { Floor = 0.55, Ceiling = 0.55 }, Whole with { Floor = 0.7 });

    Assert.Equal(0.55 * 0.65, quiet.Ceiling, 2);
  }

  [Theory]
  [InlineData(1)]
  [InlineData(2)]
  public void ARoomOfOneOrTwoLightsPlaysWithAllOfThem(int lights) {
    this.passage.Resize(Row(lights));
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);

    Assert.All(Enumerable.Range(0, lights), light => Assert.Equal(1, this.passage.ShareOf(light, 1), 2));
  }

  [Fact]
  public void AStopInsideATrackHoldsTheRoomAndALongOneGivesItBack() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);
    double before = this.passage.Level;

    this.Play(0, seconds: 3);
    Assert.Equal(before, this.passage.Level, 1);

    this.Play(0, seconds: 6);
    Assert.Equal(1, this.passage.Level, 1);
  }

  [Fact]
  public void AnotherSourceIsNotHeldAgainstTheLastOne() {
    this.Play(Loud, seconds: 5);
    Play(this.passage, Under(16), seconds: 2, generation: 2);

    Assert.Equal(1, this.passage.Level, 2);
  }

  [Fact]
  public void OtherLightsTakeAQuietPassageOver() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(20), seconds: 10);
    HashSet<int> seen = [];

    for(int turn = 0; turn < Lights; turn++) {
      seen.UnionWith(Enumerable.Range(0, Lights).Where(light => this.passage.ShareOf(light, 1) > 0.9));
      this.NextTurn();
      this.Play(Under(20), seconds: 4);
      Assert.Equal(3, this.Playing());
    }

    Assert.Equal(Lights, seen.Count);
  }

  /// <summary>With a new colour on every beat the lights of a calm passage would otherwise run round the room.</summary>
  [Fact]
  public void AColourOnEveryBeatDoesNotMoveThePassageOnEveryBeat() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(20), seconds: 10);
    int[] before = this.PlayingNow();

    for(int beat = 1; beat < 12; beat++) {
      this.passage.Land(downbeat: beat % 4 == 0, colorChanged: true);
      this.Play(Under(20), seconds: 0.5);
      Assert.Equal(before, this.PlayingNow());
    }
  }

  /// <summary>The energy that reads this many decibels under <see cref="Loud"/> on the analyzer's own scale.</summary>
  private static double Under(double db) {
    double level = Math.Sqrt(Loud) - (db / SpectrumLevels.DecibelSpan);

    return level * level;
  }

  private static LightPlacement[] Row(int lights) {
    return [.. Enumerable.Range(0, lights).Select(index => new LightPlacement(index + 1, 0) { Position = new LightPosition(index, 0, 0) })];
  }

  private void Play(double energy, double seconds) {
    Play(this.passage, energy, seconds);
  }

  private static void Play(PassageLevel passage, double energy, double seconds, int generation = 1) {
    for(int frame = 0; frame < seconds * 50; frame++) {
      passage.Listen(new SpectrumLevels(energy, energy / 2, energy / 4) { Generation = generation }, known: false, 0.02);
      passage.Step(0.02);
    }
  }

  /// <summary>Four bars, the last with a new colour.</summary>
  private void NextTurn() {
    for(int bar = 0; bar < 4; bar++) {
      this.passage.Land(downbeat: true, colorChanged: bar == 3);
    }
  }

  private int[] PlayingNow() {
    return [.. Enumerable.Range(0, Lights).Where(light => this.passage.ShareOf(light, 1) > 0.5)];
  }

  private int Playing() {
    return Playing(this.passage);
  }

  private static int Playing(PassageLevel passage) {
    return Enumerable.Range(0, Lights).Count(light => passage.ShareOf(light, 1) > 0.5);
  }
}
