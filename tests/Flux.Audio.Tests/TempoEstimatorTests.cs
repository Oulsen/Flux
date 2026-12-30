using Xunit;

namespace Flux.Audio.Tests;

/// <summary><see cref="TempoEstimator"/> on patterns of onsets, given in beats.</summary>
public class TempoEstimatorTests {
  /// <summary>Two-step: the second kick of the bar halfway between two beats, so no gap is one beat long.</summary>
  private static readonly double[] TwoStep = [0, 2.5];

  private static readonly double[] EveryBeat = [0, 1, 2, 3];

  [Theory]
  [InlineData(160)]
  [InlineData(174)]
  [InlineData(178)]
  public void HearsTheTempoOfABrokenBeatWhoseKicksAreNeverABeatApart(double bpm) {
    TempoEstimator estimator = new TempoEstimator();
    Play(estimator, TwoStep, bpm, bars: 12);

    Assert.InRange(estimator.Bpm, bpm - 1, bpm + 1);
    Assert.True(estimator.Locked, "Twelve bars of one pattern did not lock.");
  }

  [Theory]
  [InlineData(90)]
  [InlineData(100)]
  [InlineData(128)]
  [InlineData(174)]
  public void HearsTheTempoOfAKickOnEveryBeat(double bpm) {
    TempoEstimator estimator = new TempoEstimator();
    Play(estimator, EveryBeat, bpm, bars: 8);

    Assert.InRange(estimator.Bpm, bpm - 1, bpm + 1);
  }

  /// <summary>The price of a range that is one doubling, stated so that a change to it is a decision.</summary>
  [Fact]
  public void ReadsMusicUnderItsRangeAtDoubleTempo() {
    TempoEstimator estimator = new TempoEstimator();
    Play(estimator, EveryBeat, bpm: 80, bars: 8);

    Assert.InRange(estimator.Bpm, 159, 161);
  }

  [Fact]
  public void ReadsMusicAboveItsRangeAtHalfTempo() {
    TempoEstimator estimator = new TempoEstimator();
    Play(estimator, EveryBeat, bpm: 190, bars: 16);

    Assert.InRange(estimator.Bpm, 94, 96);
  }

  [Fact]
  public void AKickOnEveryBeatIsSteadyAndABrokenBeatIsNot() {
    TempoEstimator steady = new TempoEstimator();
    Play(steady, EveryBeat, bpm: 128, bars: 8);
    TempoEstimator broken = new TempoEstimator();
    Play(broken, TwoStep, bpm: 174, bars: 12);

    Assert.True(steady.IsSteady);
    Assert.False(broken.IsSteady);
  }

  [Theory]
  [InlineData(125, 174)]
  [InlineData(174, 125)]
  [InlineData(128, 140)]
  public void FollowsAChangeOfTempoWithinTheWindow(double from, double to) {
    TempoEstimator estimator = new TempoEstimator();
    double changedAt = Play(estimator, EveryBeat, from, bars: 12);
    int bars = (int)Math.Ceiling(AudioConstants.TempoWindowMillis / (4 * 60_000.0 / to)) + 1;

    Play(estimator, EveryBeat, to, bars, changedAt);

    Assert.InRange(estimator.Bpm, to - 1, to + 1);
  }

  [Fact]
  public void SaysNothingBeforeThereAreEnoughOnsets() {
    TempoEstimator estimator = new TempoEstimator();

    for(int beat = 0; beat < AudioConstants.MinBeatsForBpm - 1; beat++) {
      estimator.Add(beat * 500);
    }

    Assert.Equal(0, estimator.Bpm);
    Assert.Equal(0, estimator.Agreement);
    Assert.False(estimator.Locked);
  }

  /// <summary>Adds the pattern bar after bar and returns when the bar after the last would begin.</summary>
  private static double Play(TempoEstimator estimator, double[] pattern, double bpm, int bars, double fromMillis = 1_000) {
    const double frameMillis = 1_000 / AudioConstants.FrameRateHz;
    double beatMillis = 60_000 / bpm;

    for(int bar = 0; bar < bars; bar++) {
      foreach(double beat in pattern) {
        double at = fromMillis + (((bar * 4) + beat) * beatMillis);

        // On the frame grid, as every onset the detector accepts is.
        estimator.Add(Math.Round(at / frameMillis) * frameMillis);
      }
    }

    return fromMillis + (bars * 4 * beatMillis);
  }
}
