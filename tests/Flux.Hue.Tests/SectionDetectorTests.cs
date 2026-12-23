using Flux.Audio;
using Xunit;

namespace Flux.Hue.Tests;

/// <summary><see cref="SectionDetector"/> on synthetic readings: what counts as a breakdown and as its kick being back.</summary>
public class SectionDetectorTests {
  private const double Step = 0.02;

  /// <summary>A beat at 128 BPM, in readings.</summary>
  private const int BeatReadings = 23;

  private const double FullSubDb = -5;
  private const double GoneSubDb = -40;
  private const double FullHatsDb = -30;
  private const double GoneHatsDb = -55;

  private readonly SectionDetector detector = new SectionDetector();
  private readonly List<(double At, SectionReading Reading)> readings = [];
  private double gainDb;
  private int generation;
  private double now;

  private SectionReading Last => this.readings[^1].Reading;

  private TrackSection Section => this.Last.Section;

  [Theory]
  [InlineData(0)]
  [InlineData(-10)]
  [InlineData(-20)]
  public void ALowEndThatLeavesAndReturnsIsABreakdownWhoseKickIsHeardBackAtOnce(double gain) {
    this.gainDb = gain;
    this.PlayFull(20);
    Assert.Equal(TrackSection.Full, this.Section);

    this.PlayBreakdown(8);
    Assert.Equal(TrackSection.Breakdown, this.Section);
    Assert.False(this.Last.KickBack);

    double back = this.now;
    this.PlayFull(5);

    double heard = this.readings.First(seen => seen.At > back && seen.Reading.KickBack).At;
    Assert.InRange(heard - back, 0, 0.6);
    Assert.Equal(TrackSection.Full, this.Section);
  }

  [Fact]
  public void NothingIsJudgedUntilTheLevelHasBeenHeard() {
    this.PlayFull(7);

    Assert.All(this.readings, seen => Assert.Equal(TrackSection.Unknown, seen.Reading.Section));
  }

  [Fact]
  public void APeakInTheVeryFirstReadingDoesNotStandAsTheTracksLevel() {
    this.detector.Observe(this.Bands(0.7, 0.2, FullSubDb + 20, FullHatsDb + 20), Step, 1);
    this.PlayFull(30);

    Assert.DoesNotContain(this.readings, seen => seen.Reading.Section == TrackSection.Breakdown);
  }

  [Fact]
  public void AFillOfABarIsNotABreakdown() {
    this.PlayFull(20);
    this.PlayBreakdown(1.9);
    this.PlayFull(5);

    Assert.DoesNotContain(this.readings, seen => seen.Reading.Section == TrackSection.Breakdown);
  }

  [Fact]
  public void ALoneBassStabDoesNotEndABreakdown() {
    this.PlayFull(20);
    this.PlayBreakdown(8);
    this.PlayHeld(2);
    this.PlayBreakdown(5);

    Assert.Equal(TrackSection.Breakdown, this.Section);
  }

  [Fact]
  public void ABassThatReturnsWithoutAKickEndsTheBreakdownOnlyLater() {
    this.PlayFull(20);
    this.PlayBreakdown(8);

    double back = this.now;
    this.PlayHeld(6);

    double full = this.readings.First(seen => seen.At > back && seen.Reading.Section == TrackSection.Full).At;
    Assert.InRange(full - back, 2.4, 3.2);
  }

  [Fact]
  public void AKickUnderAThinTopIsNotTheKickBackUntilItHasPlayedForBars() {
    this.PlayFull(20);
    this.PlayBreakdown(8, hats: GoneHatsDb);
    double back = this.now;
    this.Play(5, 1, () => this.Bands(this.Struck(), 0.2, FullSubDb, GoneHatsDb));

    Assert.Equal(TrackSection.Breakdown, this.Section);
    Assert.DoesNotContain(this.readings, seen => seen.At > back && seen.Reading.KickBack);

    // Kept up, it is the track's own, however thin the top stays.
    this.Play(12, 1, () => this.Bands(this.Struck(), 0.2, FullSubDb, GoneHatsDb));
    Assert.Equal(TrackSection.Full, this.Section);
  }

  [Fact]
  public void ATopThatClimbsThroughABreakdownBuildsIt() {
    this.PlayFull(20);
    this.PlayBreakdown(8);
    Assert.Equal(0, this.Last.Build);

    for(int second = 0; second < 10; second++) {
      this.PlayBreakdown(1, highs: 0.05 + (second * 0.08), hats: GoneHatsDb + (second * 3));
    }

    Assert.InRange(this.Last.Build, 0.8, 1);
  }

  [Fact]
  public void ALongBreakdownWithAFlatTopStillBuildsALittle() {
    this.PlayFull(20);
    this.PlayBreakdown(60);

    Assert.InRange(this.Last.Build, 0.3, 0.4);
  }

  [Fact]
  public void SilenceIsNotABreakdown() {
    this.PlayFull(20);
    this.Play(6, 0, null);
    Assert.Equal(TrackSection.Unknown, this.Section);

    this.PlayFull(10);

    Assert.DoesNotContain(this.readings, seen => seen.Reading.Section == TrackSection.Breakdown);
  }

  [Fact]
  public void ANewRunOfAudioForgetsWhatTheLastOnePlayed() {
    this.PlayFull(20);
    this.PlayBreakdown(8);

    this.generation = 1;
    this.PlayFull(4);
    Assert.Equal(TrackSection.Unknown, this.Section);

    this.PlayFull(10);
    Assert.Equal(TrackSection.Full, this.Section);
  }

  [Fact]
  public void ABreakdownThatNeverEndsBecomesTheNewLevel() {
    this.PlayFull(20);
    this.PlayBreakdown(100);

    Assert.Equal(TrackSection.Full, this.Section);
  }

  [Fact]
  public void WithNoSubBandTheKickBandStandsIn() {
    this.PlayFull(20, sub: false);
    this.PlayBreakdown(8, sub: false);
    Assert.Equal(TrackSection.Breakdown, this.Section);

    this.PlayFull(4, sub: false);
    Assert.Equal(TrackSection.Full, this.Section);
  }

  [Fact]
  public void ATopThatLeavesWithTheBassOnlyThinnedIsABreakdown() {
    this.PlayFull(20);
    this.Play(6, 0, () => this.Bands(0.4, 0.05, FullSubDb - 6, GoneHatsDb));

    Assert.Equal(TrackSection.Breakdown, this.Section);
  }

  [Fact]
  public void AKickThatStaysAwayIsABreakdownEvenWithTheBassStillIn() {
    this.PlayFull(20);

    // A few seconds of weak kick happens inside a full part.
    this.PlayHeld(5);
    Assert.Equal(TrackSection.Full, this.Section);

    this.PlayHeld(2);
    Assert.Equal(TrackSection.Breakdown, this.Section);

    // One hit does not end it, a bar of kick does.
    this.PlayFull(0.2);
    Assert.Equal(TrackSection.Breakdown, this.Section);
    Assert.False(this.Last.KickBack);

    this.PlayFull(0.5);
    Assert.True(this.Last.KickBack);

    this.PlayFull(2);
    Assert.Equal(TrackSection.Full, this.Section);
  }

  [Fact]
  public void AKickReturningLongAfterItWasGivenUpOnIsNotABreakdown() {
    this.PlayFull(20);
    this.PlayHeld(100);
    Assert.Equal(TrackSection.Full, this.Section);

    double back = this.now;
    this.PlayFull(20);

    Assert.DoesNotContain(this.readings, seen => seen.At > back && seen.Reading.Section == TrackSection.Breakdown);
  }

  [Fact]
  public void ATrackThatReturnsQuieterSetsTheLevelItsFillsAreJudgedAgainst() {
    this.PlayFull(20);
    this.PlayBreakdown(8);
    this.Play(12, 1, () => this.Bands(this.Struck(), 0.2, FullSubDb - 12, FullHatsDb));
    Assert.Equal(TrackSection.Full, this.Section);

    double fill = this.now;
    this.PlayBreakdown(1.5);
    this.Play(10, 1, () => this.Bands(this.Struck(), 0.2, FullSubDb - 12, FullHatsDb));

    Assert.DoesNotContain(this.readings, seen => seen.At > fill && seen.Reading.Section == TrackSection.Breakdown);
  }

  [Fact]
  public void ASubBandThatTurnsUpLateIsNotJudgedAgainstTheKickBand() {
    this.PlayFull(20, sub: false);
    this.Play(1, 0, null);
    this.PlayFull(20);

    Assert.DoesNotContain(this.readings, seen => seen.Reading.Section == TrackSection.Breakdown);
  }

  [Fact]
  public void PastTheLongestBreakdownTheHatsStartFromTheNewLevelToo() {
    this.PlayFull(20);
    this.PlayBreakdown(100, hats: GoneHatsDb);
    Assert.Equal(TrackSection.Full, this.Section);

    double after = this.now;
    this.Play(6, 0, () => this.Bands(0.1, 0.05, GoneSubDb - 4, GoneHatsDb));

    Assert.DoesNotContain(this.readings, seen => seen.At > after && seen.Reading.Section == TrackSection.Breakdown);
  }

  [Fact]
  public void AShortStopKeepsTheBuildItHadReached() {
    this.PlayFull(20);
    this.PlayBreakdown(8);
    for(int second = 0; second < 10; second++) {
      this.PlayBreakdown(1, highs: 0.05 + (second * 0.08), hats: GoneHatsDb + (second * 3));
    }

    double built = this.Last.Build;
    this.Play(1.5, 0, null);

    Assert.InRange(built, 0.8, 1);
    Assert.Equal(built, this.Last.Build);
  }

  /// <summary>A kick on every beat over a bass that fills the gaps.</summary>
  private void PlayFull(double seconds, bool sub = true) {
    this.Play(seconds, 1, () => this.Bands(this.Struck(), 0.2, sub ? FullSubDb : SpectrumLevels.SilentDb, FullHatsDb));
  }

  private double Struck() {
    return this.readings.Count % BeatReadings < 6 ? 0.7 : 0.5;
  }

  /// <summary>The bass back at full level with nothing striking it.</summary>
  private void PlayHeld(double seconds) {
    this.Play(seconds, 0, () => this.Bands(0.55, 0.2, FullSubDb, FullHatsDb));
  }

  private void PlayBreakdown(double seconds, double highs = 0.05, bool sub = true, double hats = FullHatsDb) {
    this.Play(seconds, 0, () => this.Bands(0.1, highs, sub ? GoneSubDb : SpectrumLevels.SilentDb, hats));
  }

  /// <summary>Readings as they would be with the whole source turned by <see cref="gainDb"/>.</summary>
  private SpectrumLevels Bands(double kick, double highs, double subDb, double hatsDb) {
    double Turned(double energy) {
      return Math.Pow(Math.Max(0, Math.Sqrt(energy) + (this.gainDb / SpectrumLevels.DecibelSpan)), 2);
    }

    return new SpectrumLevels(Turned(kick), Turned(0.4), Turned(highs)) {
      SubDb = subDb <= SpectrumLevels.SilentDb ? subDb : subDb + this.gainDb,
      HatsDb = hatsDb + this.gainDb,
      Generation = this.generation,
    };
  }

  private void Play(double seconds, double kickPresence, Func<SpectrumLevels>? heard) {
    for(int left = (int)Math.Round(seconds / Step); left > 0; left--) {
      SectionReading reading = this.detector.Observe(heard?.Invoke(), Step, kickPresence);
      this.now += Step;
      this.readings.Add((this.now, reading));
    }
  }
}
