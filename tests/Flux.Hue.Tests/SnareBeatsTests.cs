using Flux.Audio;
using Flux.Beat;
using Xunit;

namespace Flux.Hue.Tests;

/// <summary>Which beats <see cref="SnareBeats"/> expects the snare on, over a grid of half-second beats.</summary>
public class SnareBeatsTests {
  private const double BeatMicros = 500_000;
  private const double FrameMicros = 20_000;
  private const double KickDb = -50;
  private const double SnareDb = -40;

  private readonly SnareBeats beats = new();
  private readonly List<int> expected = [];

  /// <summary>How far ahead of its sound a beat is rendered.</summary>
  private double earlyMicros;

  /// <summary>Every beat happens this much later than the count says, as after a jump.</summary>
  private double shiftMicros;

  private int generation;
  private int next;

  [Fact]
  public void ASteadyBackbeatIsExpectedOnceHalfADozenOfEachWereHeard() {
    this.Play(24, OnTwoAndFour);

    Assert.Equal([13, 15, 17, 19, 21, 23], this.expected);
    Assert.True(this.beats.Steady);
  }

  [Fact]
  public void BeatsThatAreAllAsLoudHaveNoBackbeat() {
    this.Play(40, _ => SnareDb);

    Assert.Empty(this.expected);
    Assert.False(this.beats.Steady);
  }

  [Theory]
  [InlineData(400)]
  [InlineData(-400)]
  public void RenderingTheLightsEarlyOrLateHearsTheSameBeats(int earlyMs) {
    this.earlyMicros = earlyMs * 1000;
    this.Play(24, OnTwoAndFour);

    Assert.All(this.expected, beat => Assert.Equal(1, beat % 2));
    Assert.Contains(23, this.expected);
  }

  /// <summary>The hats sit between the beats and are louder than the snare here.</summary>
  [Fact]
  public void WhatSoundsBetweenTheBeatsIsNotListenedTo() {
    this.Play(24, OnTwoAndFour, betweenDb: -20);

    Assert.Equal([13, 15, 17, 19, 21, 23], this.expected);
  }

  [Fact]
  public void AFillDoesNotTakeTheBackbeatAway() {
    this.Play(24, OnTwoAndFour);
    this.expected.Clear();

    this.Play(4, _ => SnareDb);
    this.Play(4, OnTwoAndFour);

    Assert.Equal([25, 27, 29, 31], this.expected);
  }

  [Fact]
  public void ABeatThatNeverArrivedIsCountedOver() {
    this.Play(24, OnTwoAndFour);
    this.expected.Clear();

    this.next++;
    this.Play(6, OnTwoAndFour);

    Assert.Equal([25, 27, 29], this.expected);
  }

  [Fact]
  public void AGridThatJumpsHalfABeatStartsAgain() {
    this.Play(24, OnTwoAndFour);
    this.expected.Clear();

    this.shiftMicros = BeatMicros / 2;
    this.Play(11, OnTwoAndFour);

    Assert.Empty(this.expected);
  }

  /// <summary>The first beat at the new tempo is a whole number of its beats after the last one, so only the tempo tells.</summary>
  [Theory]
  [InlineData(240, false)]
  [InlineData(60, false)]
  [InlineData(123, true)]
  public void ATempoThatJumpsStartsAgainAndOneThatDriftsDoesNot(double bpm, bool kept) {
    this.Play(24, OnTwoAndFour);

    this.beats.Land(new BeatEvent(24, 1, IsBarAligned: true, bpm, (23 * BeatMicros) + (60_000_000 / bpm), Bar: 6));

    Assert.Equal(kept, this.beats.Steady);
  }

  [Fact]
  public void AnotherSourceStartsAgain() {
    this.Play(24, OnTwoAndFour);
    this.expected.Clear();

    this.generation++;
    this.Play(11, OnTwoAndFour);

    Assert.Empty(this.expected);
  }

  [Fact]
  public void ASnareThatMovesToTheOtherBeatsIsFollowed() {
    this.Play(24, OnTwoAndFour);
    this.Play(24, beat => beat % 2 == 0 ? SnareDb : KickDb);
    this.expected.Clear();

    this.Play(8, beat => beat % 2 == 0 ? SnareDb : KickDb);

    Assert.Equal([48, 50, 52, 54], this.expected);
  }

  [Fact]
  public void SoundThatStopsTakesTheBackbeatWithIt() {
    this.Play(24, OnTwoAndFour);

    this.Play(16, _ => SpectrumLevels.SilentDb, betweenDb: SpectrumLevels.SilentDb);

    Assert.False(this.beats.Steady);
  }

  private static double OnTwoAndFour(int beat) {
    return beat % 2 == 1 ? SnareDb : KickDb;
  }

  /// <summary>Plays beats with the given loudness on each, and notes the ones the snare was expected on.</summary>
  private void Play(int count, Func<int, double> loudness, double betweenDb = -60) {
    int last = this.next + count;
    double from = (this.next * BeatMicros) + this.shiftMicros - Math.Max(this.earlyMicros, 0);
    double until = (last * BeatMicros) + this.shiftMicros - Math.Max(this.earlyMicros, 0);

    for(double clock = from; clock < until; clock += FrameMicros) {
      double beat = (clock - this.shiftMicros) / BeatMicros;
      double into = beat - Math.Floor(beat);
      double level = into < 0.25 ? loudness((int)Math.Floor(beat)) : betweenDb;

      this.beats.Listen(clock, new SpectrumLevels(0.5, 0.5, 0.5) { SnareDb = level, Generation = this.generation });

      while(this.next < last && (this.next * BeatMicros) + this.shiftMicros <= clock + this.earlyMicros) {
        this.beats.Land(new BeatEvent(this.next, (this.next % 4) + 1, IsBarAligned: true, 120, (this.next * BeatMicros) + this.shiftMicros, Bar: this.next / 4));
        if(this.beats.OnSnare) {
          this.expected.Add(this.next);
        }

        this.next++;
      }
    }

    // A late grid still has the last beats to hand over.
    this.next = last;
  }
}
