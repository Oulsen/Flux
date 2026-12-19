using Flux.Beat;
using Xunit;

namespace Flux.Hue.Tests;

/// <summary>
/// The pure decisions inside the engine's parts, held directly: each is a function of its
/// arguments, so the case that matters can be named without building a room to reach it.
/// </summary>
public class LightEnginePartsTests {
  private const double PeriodMicros = 500_000;

  private static BeatEvent Beat(long index, int position, double scheduledMicros, long bar = 0) {
    return new BeatEvent(index, position, true, Bpm: 120, scheduledMicros, bar);
  }

  [Theory]
  [InlineData(4, 1, 1.0)]
  [InlineData(4, 2, 0.35)]
  [InlineData(4, 3, 0.6)]
  [InlineData(4, 4, 0.35)]
  [InlineData(6, 4, 0.6)]
  [InlineData(3, 2, 0.35)]
  [InlineData(1, 1, 1.0)]
  public void ABeatsAccentComesFromItsPlaceInTheBar(int quantum, int position, double accent) {
    Assert.Equal(accent, BeatPulse.AccentOf(Beat(0, position, 0), quantum));
  }

  [Fact]
  public void TheDownbeatReachesEveryLightAndTheNextBeatOnlyTheInnerGroup() {
    Assert.True(BeatPulse.TakesPulse(1.0, lights: 9, position: 1, quantum: 4));
    Assert.True(BeatPulse.TakesPulse(0.0, lights: 9, position: 2, quantum: 4));
    Assert.False(BeatPulse.TakesPulse(1.0, lights: 9, position: 2, quantum: 4));
  }

  [Fact]
  public void OneColourPutsEveryLightInTheFirstGroupAndTwoSplitTheAxis() {
    Assert.Equal(0, HuePicker.GroupOf(0.9, lights: 9, count: 1, roll: 0, LightColorLayout.Radial));
    Assert.Equal(0, HuePicker.GroupOf(0.1, lights: 9, count: 2, roll: 0, LightColorLayout.Radial));
    Assert.Equal(1, HuePicker.GroupOf(0.9, lights: 9, count: 2, roll: 0, LightColorLayout.Radial));
  }

  [Fact]
  public void ABarNumberBelowZeroCountsOnTheSameCycleAsOneAboveIt() {
    Assert.True(ColorChanges.ShouldChange(Beat(0, 1, 0, bar: -2), bars: 2, phrases: null, PeriodMicros, quantum: 4));
    Assert.False(ColorChanges.ShouldChange(Beat(0, 1, 0, bar: -1), bars: 2, phrases: null, PeriodMicros, quantum: 4));
    Assert.True(ColorChanges.ShouldChange(Beat(0, 3, 0, bar: -1), bars: 0, phrases: null, PeriodMicros, quantum: 4));
  }

  [Fact]
  public void TheWaveSweepsOutOverHalfABarAndHasNothingToTimeItByBeforeABeat() {
    BeatTiming timing = new BeatTiming();
    Assert.Null(BreakFollow.WavePosition(timing, now: 0, quantum: 4));

    timing.Land(Beat(0, 1, 0));
    Assert.Equal(0.0, BreakFollow.WavePosition(timing, now: 0, quantum: 4));
    Assert.Equal(1.0, BreakFollow.WavePosition(timing, now: 2 * PeriodMicros, quantum: 4));
    Assert.Null(BreakFollow.WavePosition(timing, now: 3 * PeriodMicros, quantum: 4));
  }

  [Fact]
  public void TheStrobeIsWhiteForTheFirstQuarterOfEachCycleAndStopsWhenTheGridGoesStale() {
    LightSettings settings = LightSettings.Default with { StrobeCycle = 100 };
    BeatTiming timing = new BeatTiming();
    Assert.False(StrobeFlash.IsFlash(0, timing, settings));

    timing.Land(Beat(0, 1, 0));
    Assert.True(StrobeFlash.IsFlash(0.1 * PeriodMicros, timing, settings));
    Assert.False(StrobeFlash.IsFlash(0.5 * PeriodMicros, timing, settings));
    Assert.False(StrobeFlash.IsFlash(2.1 * PeriodMicros, timing, settings));
  }
}
