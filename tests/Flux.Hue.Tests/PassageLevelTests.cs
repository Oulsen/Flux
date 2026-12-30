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

    Assert.Equal(Whole, this.passage.Shape(Whole, 1));
    Assert.Equal(Lights, this.Playing());
  }

  [Fact]
  public void AQuietPassageIsDimmerAndPlayedByAThirdOfTheLights() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);

    Envelope quiet = this.passage.Shape(Whole, 1);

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

  /// <summary>The lights that carry a quiet passage are apart, so the room is still a room.</summary>
  [Fact]
  public void TheFewThatPlayAreSpreadOverTheRoom() {
    this.Play(Loud, seconds: 5);
    this.Play(Under(16), seconds: 15);

    int[] playing = [.. Enumerable.Range(0, Lights).Where(light => this.passage.ShareOf(light, 1) > 0.5)];

    Assert.All(playing.Zip(playing.Skip(1)), pair => Assert.True(pair.Second - pair.First > 1, string.Join(", ", playing)));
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

    Envelope quiet = this.passage.Shape(Whole with { Floor = 0.05 }, 1);

    Assert.Equal(0.05, quiet.Floor, 3);
    Assert.All(Enumerable.Range(0, Lights), light => Assert.True(quiet.LevelAt(0, this.passage.LiftOf(light, 0), 0) >= 0.05));
    Assert.Equal(new Envelope(0, 0, 1, 1, 1, 1), this.passage.Shape(new Envelope(0, 0, 1, 1, 1, 1), 0));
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
      this.passage.TakeTurns();
      this.Play(Under(20), seconds: 4);
      Assert.Equal(3, this.Playing());
    }

    Assert.Equal(Lights, seen.Count);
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
      passage.Listen(new SpectrumLevels(energy, energy / 2, energy / 4) { Generation = generation }, 0.02);
      passage.Step(0.02);
    }
  }

  private int Playing() {
    return Playing(this.passage);
  }

  private static int Playing(PassageLevel passage) {
    return Enumerable.Range(0, Lights).Count(light => passage.ShareOf(light, 1) > 0.5);
  }
}
