using Xunit;

namespace Flux.Hue.Tests;

/// <summary>What the snare's own lights do, <see cref="SnareAccents"/>, in a room of six in a row.</summary>
public class SnareAccentsTests {
  private const int PulseMs = 240;

  private static readonly Look FullPart = new Look(Ceiling: 1, Build: 0, Full: 1, Hit: 0, WaveCycles: 1);
  private static readonly Look Breakdown = new Look(Ceiling: 0.55, Build: 0, Full: 0, Hit: 0, WaveCycles: 1);

  private readonly SnareAccents accents = new();

  [Fact]
  public void OneLightInThreeLeavesTheKickAndTakesTheSnare() {
    this.Settle(6, LightMovement.Lively);

    this.accents.Land(0, downbeat: false, steady: true, onSnare: false);
    Assert.Equal([0, 3], HeldBack(6));

    this.accents.Land(0, downbeat: false, steady: true, onSnare: true);
    Assert.Empty(HeldBack(6));
    Assert.Equal([0, 3], Lifted(6));
  }

  [Fact]
  public void TheDownbeatReachesEveryLight() {
    this.Settle(6, LightMovement.Lively);

    this.accents.Land(0, downbeat: true, steady: true, onSnare: false);

    Assert.Empty(HeldBack(6));
  }

  [Fact]
  public void EveryFourBarsOtherLightsHaveIt() {
    this.Settle(6, LightMovement.Lively);
    List<int[]> turns = [];

    for(int bar = 0; bar < 16; bar++) {
      this.accents.Land(0, downbeat: true, steady: true, onSnare: false);
      this.accents.Land(0, downbeat: false, steady: true, onSnare: false);
      turns.Add(this.HeldBack(6));
    }

    // The bars before the first whole turn count too, so it is up on the fourth downbeat.
    Assert.Equal([0, 3], turns[2]);
    Assert.Equal([1, 4], turns[3]);
    Assert.Equal([1, 4], turns[6]);
    Assert.Equal([2, 5], turns[7]);
    Assert.Equal([0, 3], turns[11]);
  }

  [Fact]
  public void ACalmRoomHoldsBackLessAndLiftsLess() {
    this.Settle(6, LightMovement.Calm);

    this.accents.Land(0, downbeat: false, steady: true, onSnare: false);
    Assert.Equal(0.5, this.accents.ShareOf(0, 1), 3);

    this.accents.Land(0, downbeat: false, steady: true, onSnare: true);
    Assert.Equal(0.85, this.accents.LiftOf(0, 0, PulseMs), 3);
  }

  [Theory]
  [InlineData(2, LightMovement.Lively, true)]
  [InlineData(6, LightMovement.Off, true)]
  [InlineData(6, LightMovement.Lively, false)]
  public void TooFewLightsMovementOffOrNoBackbeatHaveNone(int lights, LightMovement busy, bool steady) {
    this.Settle(lights, busy, steady);

    this.accents.Land(0, downbeat: false, steady, onSnare: steady);
    Assert.Empty(Lifted(lights));

    this.accents.Land(0, downbeat: false, steady, onSnare: false);
    Assert.Empty(HeldBack(lights));
    Assert.False(this.accents.Playing);
  }

  /// <summary>The accents take a second to go, and nobody is to miss the beat for them meanwhile.</summary>
  [Fact]
  public void ASnareNoLongerExpectedGivesItsLightsTheBeatBackAtOnce() {
    this.Settle(6, LightMovement.Lively);
    this.accents.Land(0, downbeat: false, steady: true, onSnare: false);
    Assert.Equal([0, 3], HeldBack(6));

    this.accents.Land(0, downbeat: false, steady: false, onSnare: false);

    Assert.True(this.accents.Playing);
    Assert.Empty(HeldBack(6));
  }

  [Fact]
  public void TheyLeaveInABreakdown() {
    this.Settle(6, LightMovement.Lively);
    Assert.True(this.accents.Playing);

    this.accents.Step(Breakdown, steady: true, LightMovement.Lively, elapsedSeconds: 10);

    this.accents.Land(0, downbeat: false, steady: true, onSnare: true);
    Assert.Empty(Lifted(6));
    Assert.False(this.accents.Playing);
  }

  /// <summary>The lights that share a turn are apart in the room, however the bridge lists them.</summary>
  [Fact]
  public void TurnsGoByWhereTheLightsStand() {
    double[] across = [1, -1, 0.6, -0.6, 0.2, -0.2];
    this.accents.Resize([.. across.Select((x, index) => new LightPlacement(index + 1, 0) { Position = new LightPosition(x, 0, 0) })]);
    this.accents.Step(FullPart, steady: true, LightMovement.Lively, elapsedSeconds: 10);

    this.accents.Land(0, downbeat: false, steady: true, onSnare: true);

    Assert.Equal([-1, 0.2], Lifted(6).Select(light => across[light]).Order());
  }

  private void Settle(int lights, LightMovement busy, bool steady = true) {
    this.accents.Resize([.. Enumerable.Range(0, lights).Select(index => new LightPlacement(index + 1, 0) { Position = new LightPosition(index, 0, 0) })]);
    this.accents.Step(FullPart, steady, busy, elapsedSeconds: 10);
  }

  private int[] HeldBack(int lights) {
    return [.. Enumerable.Range(0, lights).Where(light => this.accents.ShareOf(light, 1) < 0.9)];
  }

  private int[] Lifted(int lights) {
    return [.. Enumerable.Range(0, lights).Where(light => this.accents.LiftOf(light, 0, PulseMs) > 0.1)];
  }
}
