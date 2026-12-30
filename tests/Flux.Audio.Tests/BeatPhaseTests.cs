using Xunit;

namespace Flux.Audio.Tests;

/// <summary><see cref="BeatPhase"/> on made-up bars at 150 BPM, a beat of exactly 400 ms.</summary>
public class BeatPhaseTests {
  private const double Bpm = 150;
  private const double BeatMillis = 400;
  private const double FrameMillis = 20;

  /// <summary>
  /// Two-step: a kick on the one and one between the third beat and the fourth, with the snare on
  /// two and four. Asked right on the kick that is between two beats.
  /// </summary>
  [Fact]
  public void AKickBetweenTwoBeatsDoesNotTakeTheBeatWithIt() {
    BeatPhase phase = new BeatPhase();
    Play(phase, kicks: [0, 2.5], snares: [1, 3], bars: 8);
    double kickBetween = ((7 * 4) + 2.5) * BeatMillis;

    double beat = phase.BeatNearest(kickBetween, Bpm, heldMillis: 0)!.Value;

    Assert.InRange(FromBeat(beat), -FrameMillis, FrameMillis);
    Assert.InRange(Math.Abs(beat - kickBetween), 0, (BeatMillis / 2) + FrameMillis);
  }

  [Fact]
  public void LeavesAPlaceThatAnotherClearlyOutweighs() {
    BeatPhase phase = new BeatPhase();
    Play(phase, kicks: [0, 1, 2, 3], snares: [], bars: 8);

    double beat = phase.BeatNearest(28 * BeatMillis, Bpm, heldMillis: BeatMillis / 2)!.Value;

    Assert.InRange(FromBeat(beat), -FrameMillis, FrameMillis);
  }

  /// <summary>Hits on the beat and halfway weigh the same, so neither is a reason to move.</summary>
  [Theory]
  [InlineData(0)]
  [InlineData(BeatMillis / 2)]
  public void KeepsItsPlaceWhenAnotherWeighsAsMuch(double held) {
    BeatPhase phase = new BeatPhase();
    Play(phase, kicks: [0, 0.5, 1, 1.5, 2, 2.5, 3, 3.5], snares: [], bars: 8);

    double beat = phase.BeatNearest(28 * BeatMillis, Bpm, held)!.Value;

    Assert.InRange(FromBeat(beat - held), -FrameMillis, FrameMillis);
  }

  [Fact]
  public void SaysNothingUntilItHasHeardEnough() {
    BeatPhase phase = new BeatPhase();

    for(int frame = 0; frame < AudioConstants.PhaseMinFrames - 1; frame++) {
      phase.Add(frame * FrameMillis, kickRise: 0.1, mids: 0);
    }

    Assert.Null(phase.BeatNearest(1_000, Bpm, heldMillis: 0));
  }

  /// <summary>How far an instant is from the nearest whole beat, in milliseconds.</summary>
  private static double FromBeat(double millis) {
    return millis - (Math.Round(millis / BeatMillis) * BeatMillis);
  }

  private static void Play(BeatPhase phase, double[] kicks, double[] snares, int bars) {
    int framesPerBar = (int)(4 * BeatMillis / FrameMillis);

    for(int frame = 0; frame < bars * framesPerBar; frame++) {
      double beat = frame % framesPerBar * FrameMillis / BeatMillis;
      phase.Add(
        frame * FrameMillis,
        kickRise: kicks.Contains(beat) ? 0.4 : 0,
        mids: snares.Contains(beat) ? 0.4 : 0);
    }
  }
}
