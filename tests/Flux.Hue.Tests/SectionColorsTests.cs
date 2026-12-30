using Flux.Audio;
using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>When the sections heard change the colour, in bars of four beats of half a second.</summary>
public class SectionColorsTests {
  private const double BeatSeconds = 0.5;

  private static readonly SectionReading Full = new SectionReading(TrackSection.Full, KickPlaying: true);
  private static readonly SectionReading Breakdown = new SectionReading(TrackSection.Breakdown);
  private static readonly SectionReading KickBack = new SectionReading(TrackSection.Breakdown, KickPlaying: true, KickBack: true);

  private readonly SectionColors colors = new();
  private readonly List<int> changes = [];
  private int beat;

  [Fact]
  public void UntilABreakdownIsHeardTheGridDecides() {
    this.colors.Listen(Full, 20);

    Assert.Null(this.colors.ShouldChange(downbeat: true, bars: 4));
  }

  [Fact]
  public void ABreakdownTakesAColourOnTheNextDownbeatAndKeepsIt() {
    this.Play(Full, 10);
    this.Play(Breakdown, 60);

    // Heard from beat 10, so the downbeat is 12, and sixteen bars is longer than this lasts.
    Assert.Equal([12], this.changes);
  }

  [Fact]
  public void AVeryLongBreakdownChangesAfterSixteenBars() {
    this.Play(Full, 10);
    this.Play(Breakdown, 70);

    Assert.Equal([12, 76], this.changes);
  }

  [Fact]
  public void TheKickComingBackTakesAColourOnTheNextBeatAndTheCountRunsOnFromThere() {
    this.Play(Full, 10);
    this.Play(Breakdown, 20);
    this.Play(KickBack, 4);
    this.Play(Full, 30);

    // Back at beat 30, in the middle of a bar, and then four whole bars after that one.
    Assert.Equal([12, 30, 48], this.changes);
  }

  /// <summary>The detector goes back and forth around a real return.</summary>
  [Fact]
  public void AKickThatDropsOutAgainForAMomentTakesNoSecondColour() {
    this.Play(Full, 10);
    this.Play(Breakdown, 20);
    this.Play(KickBack, 1);
    this.Play(Breakdown, 2);
    this.Play(KickBack, 1);
    this.Play(Breakdown, 1);
    this.Play(Full, 8);

    Assert.Equal([12, 30], this.changes);
  }

  /// <summary>A breakdown that ends on a held bass, or on having lasted too long, has no kick yet.</summary>
  [Fact]
  public void ABreakdownThatEndsWithoutAKickLeavesTheColourToTheKick() {
    this.Play(Full, 10);
    this.Play(Breakdown, 20);
    this.Play(new SectionReading(TrackSection.Full), 5);
    this.Play(Full, 4);

    Assert.Equal([12, 35], this.changes);
  }

  [Fact]
  public void ARollAndAShortStopBeforeTheDropDoNotCostTheDropItsColour() {
    this.Play(Full, 10);
    this.Play(Breakdown, 20);
    this.Play(KickBack, 1);
    this.Play(Breakdown, 4);
    this.Play(Full, 8);

    Assert.Equal([12, 30, 35], this.changes);
  }

  [Fact]
  public void AReturnLateInTheBarKeepsItsColourForAWholeBarAtOneBarAColour() {
    this.Play(Full, 10, bars: 1);
    this.Play(Breakdown, 21, bars: 1);
    this.Play(Full, 8, bars: 1);

    Assert.Equal(31, this.changes.First(at => at > 12));
    Assert.Equal(36, this.changes.First(at => at > 31));
  }

  /// <summary>The beat detector moves the bar to a drop, and that takes a colour of its own.</summary>
  [Fact]
  public void AReturnTakesNoSecondColourRightAfterOne() {
    this.Play(Full, 10);
    this.Play(Breakdown, 20);
    this.colors.Restart();
    this.Play(KickBack, 2);
    this.Play(Full, 8);

    Assert.Equal([12], this.changes);
  }

  /// <summary>While a phrase plays the beats land without this being asked.</summary>
  [Fact]
  public void AReturnHeardDuringAPhraseIsNotPaidAfterIt() {
    this.Play(Breakdown, 20);
    this.colors.Listen(Full, BeatSeconds);
    for(int left = 6; left > 0; left--) {
      this.colors.Land(downbeat: false, changed: false);
    }

    Assert.False(this.colors.ShouldChange(downbeat: false, bars: 4));
  }

  [Fact]
  public void APressForBarOneRestartsTheCount() {
    this.Play(Breakdown, 20);
    this.Play(Full, 13);
    this.changes.Clear();
    this.colors.Restart();
    this.Play(Full, 20);

    Assert.Equal([48], this.changes);
  }

  [Fact]
  public void AFillTakesNoColourOfItsOwnWhenTheKickIsBack() {
    this.Play(Full, 10);
    this.Play(Breakdown, 4);
    this.Play(Full, 10);

    Assert.Equal([12], this.changes);
  }

  [Fact]
  public void ABreakdownKeepsAColourThatIsStillNew() {
    this.colors.Land(downbeat: true, changed: true);
    this.beat = 1;
    this.Play(Breakdown, 30);

    Assert.Empty(this.changes);
  }

  [Fact]
  public void ASilenceGivesTheCountBackToTheGrid() {
    this.Play(Breakdown, 20);
    this.colors.Listen(new SectionReading(TrackSection.Unknown), BeatSeconds);

    Assert.Null(this.colors.ShouldChange(downbeat: true, bars: 4));
  }

  [Fact]
  public void AColourOnEveryBeatStaysThat() {
    this.Play(Breakdown, 20);

    Assert.Null(this.colors.ShouldChange(downbeat: false, bars: 0));
  }

  /// <summary>
  /// Through the engine: twenty seconds of a full part, sixteen of a breakdown and the part
  /// again. Off, or with a phrase playing, nothing heard may move a change off the count.
  /// </summary>
  [Theory]
  [InlineData(true, false)]
  [InlineData(false, false)]
  [InlineData(true, true)]
  public void TheEngineFollowsWhatItHearsOnlyWhenAskedAndWithoutPhrases(bool follow, bool phrases) {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 4, PulseMs: 0, FollowPhrases: follow));
    if(phrases) {
      harness.OfferPhrases(endIndex: 400, 0);
    }

    List<int> changed = [];
    double hue = 0;
    for(int index = 0; index < 104; index++) {
      harness.BeatNow(index);
      for(int frame = 0; frame < 25; frame++) {
        bool full = index is < 40 or >= 73;
        double swing = frame * 0.2;
        harness.Heard.Bands = full
          ? new SpectrumLevels(frame < 6 ? 0.7 : 0.5, 0.4, 0.3) { SubDb = -5 - swing, HatsDb = -30 }
          : new SpectrumLevels(0.1, 0.4, 0.05) { SubDb = -40, HatsDb = -55 };
        harness.Engine.Render();
        harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      }

      double now = HueOf(harness.Engine.Render());
      if(index > 0 && Separation(now, hue) > 0.06) {
        changed.Add(index);
      }

      hue = now;
    }

    if(!follow || phrases) {
      Assert.Equal([16, 32, 48, 64, 80, 96], changed);
      return;
    }

    // One colour for the breakdown, which starts at beat 40, and one as the kick returns at 73.
    Assert.Equal([16, 32], changed[..2]);
    int breakdown = Assert.Single(changed, at => at is >= 40 and < 73);
    Assert.Equal(0, breakdown % 4);
    Assert.InRange(changed.First(at => at >= 73), 73, 77);
  }

  private void Play(SectionReading heard, int beats, int bars = 4) {
    for(int left = beats; left > 0; left--) {
      this.colors.Listen(heard, BeatSeconds);

      bool downbeat = this.beat % 4 == 0;
      bool changed = this.colors.ShouldChange(downbeat, bars) ?? false;
      this.colors.Land(downbeat, changed);
      if(changed) {
        this.changes.Add(this.beat);
      }

      this.beat++;
    }
  }
}
