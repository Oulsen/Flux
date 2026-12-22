using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// Which beats change the colour: the bar interval, phrases, anchoring and the quantum.
/// </summary>
public class ColorChangeTests {
  [Fact]
  public void TheColourChangesOnTheDownbeatOfEveryNthBarAndNowhereElse() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));

    List<double> hues = [];
    for(long index = 0; index < 16; index++) {
      hues.Add(harness.SettledHue(index));
    }

    // Bars of four beats, changing on every second bar: beats 0 and 8 are downbeats of
    // bar 0 and bar 2. Everything else holds the colour it was given.
    for(long index = 1; index < 16; index++) {
      bool changed = Separation(hues[(int)index], hues[(int)index - 1]) > HueTolerance;

      Assert.Equal(index == 8, changed);
    }
  }

  /// <summary>
  /// A phrase starting on a downbeat the bar count would pass over - beat 12 is bar 3,
  /// and the count changes on even bars - takes a colour, and the count runs on from it:
  /// two bars after the phrase, not two after the anchor.
  /// </summary>
  [Fact]
  public void APhraseStartChangesTheColourAndRestartsTheBarCount() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));
    harness.OfferPhrases(endIndex: 400, 0, 12);

    Assert.Equal([8, 12, 20, 28], harness.ChangesOnTime(32));
  }

  /// <summary>
  /// A phrase starting off the downbeat takes its colour on its first beat, and the bar
  /// it starts in is its bar zero: every second bar from there is 20 and 28 wherever in
  /// bar 12's bar it began. Rounding beats to bars counted a start on beat 14 as 0, 2, 2,
  /// 4, 4 and changed on every downbeat, and a pickup on 15 changed again a beat later.
  /// </summary>
  [Theory]
  [InlineData(13)]
  [InlineData(14)]
  [InlineData(15)]
  public void APhraseStartingOffTheDownbeatCountsFromTheBarItStartsIn(int start) {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));
    harness.OfferPhrases(endIndex: 400, 0, start);

    Assert.Equal([8, start, 20, 28], harness.ChangesOnTime(32));
  }

  [Fact]
  public void WithPhrasesSwitchedOffTheBarCountRunsAsItAlwaysHas() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0, FollowPhrases: false));
    harness.OfferPhrases(endIndex: 400, 0, 12);

    Assert.Equal([8, 16, 24], harness.ChangesOnTime(32));
  }

  [Fact]
  public void PastTheLastPhraseTheBarCountTakesOverAgain() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));
    harness.OfferPhrases(endIndex: 20, 0, 12);

    Assert.Equal([8, 12, 24], harness.ChangesOnTime(32));
  }

  /// <summary>
  /// The phrases are rekordbox's and the beats may be Link's, a few milliseconds apart, so
  /// a phrase start either side of its beat has to be that beat's.
  /// </summary>
  [Theory]
  [InlineData(-0.06)]
  [InlineData(0.06)]
  public void APhraseStartAHairOffItsBeatStillBelongsToIt(double offBeats) {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));
    harness.OfferPhrases(endIndex: 400, 0, 12 + offBeats);

    Assert.Equal([8, 12, 20, 28], harness.ChangesOnTime(32));
  }

  /// <summary>
  /// "Off" removes the interval rather than the changes, which reads backwards and is
  /// the reference scene's own meaning: with no interval the colour changes as often
  /// as it can, which is every beat.
  /// </summary>
  [Fact]
  public void NoIntervalMeansANewColourOnEveryBeat() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 0, PulseMs: 0));

    double previous = harness.SettledHue(index: 0);

    for(long index = 1; index < 12; index++) {
      double hue = harness.SettledHue(index);

      Assert.True(Separation(hue, previous) > HueTolerance, $"Beat {index} did not change the colour.");
      previous = hue;
    }
  }

  /// <summary>
  /// The phase of the changes comes from the bar number the grid stamps on each beat,
  /// and not from a count the engine keeps, which is what makes a dropped beat harmless:
  /// beats are dropped, by the bounded queue here and by a stream that was stopped when
  /// they arrived, and a running count would leave every colour change after one landing
  /// off the bar for the rest of the night.
  /// </summary>
  [Theory]
  [InlineData(4L, false)]
  [InlineData(8L, true)]
  [InlineData(12L, false)]
  [InlineData(16L, true)]
  public void WhichBeatChangesTheColourIsDecidedByItsIndexAndNotByHowManyCameBefore(long index, bool changes) {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));

    harness.SettledHue(0);

    double before = HueOf(harness.Engine.Render());
    double after = harness.SettledHue(index);

    Assert.Equal(changes, Separation(after, before) > HueTolerance);
  }

  /// <summary>
  /// Pressing anchor means "this is bar one", and it has to mean that for everything the
  /// bar count drives or it only half means it. This press is one beat off the previous
  /// phase, and early: the anchored beat has not arrived yet.
  /// </summary>
  [Fact]
  public void AnchoringRestartsTheColourCycleFromTheBarThatWasMarked() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));

    double before = harness.SettledHue(0);

    harness.Anchor(9, harness.Clock.NowMicros);

    double anchored = harness.SettledHue(9);
    Assert.True(Separation(anchored, before) > HueTolerance, "The anchored bar is bar one, so it takes a colour.");

    // Two bars on from the new anchor, and not two bars on from the old one. Index 13 is
    // one bar past 9 and must be quiet; 17 is two and must change.
    double oneBarOn = harness.SettledHue(13);
    Assert.True(Separation(oneBarOn, anchored) <= HueTolerance, "One bar after the anchor is not a change.");

    double twoBarsOn = harness.SettledHue(17);
    Assert.True(Separation(twoBarsOn, oneBarOn) > HueTolerance, "Two bars after the anchor is a change.");
  }

  /// <summary>
  /// The press that was missed until 2026-09-24: on a beat that is already a downbeat,
  /// but in a bar of the cycle that does not change colour. Nothing about the bar's
  /// phase moves, so an engine inferring the anchor from the downbeats it sees has no
  /// way to notice it - the readout said bar one and the colours kept the old count.
  /// </summary>
  [Fact]
  public void AnchoringOnADownbeatMidCycleRestartsTheCycleToo() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));

    harness.SettledHue(0);
    double quiet = harness.SettledHue(4);

    // Bar 3 of the old count, which would not have changed.
    harness.Anchor(12, harness.Clock.NowMicros);

    double anchored = harness.SettledHue(12);
    Assert.True(Separation(anchored, quiet) > HueTolerance, "The anchored bar takes a colour.");

    // Bar 4 of the old count would have changed; it is bar 1 of the new one.
    double oneBarOn = harness.SettledHue(16);
    Assert.True(Separation(oneBarOn, anchored) <= HueTolerance, "One bar after the anchor is not a change.");

    double twoBarsOn = harness.SettledHue(20);
    Assert.True(Separation(twoBarsOn, oneBarOn) > HueTolerance, "Two bars after the anchor is a change.");
  }

  /// <summary>
  /// A press a hair after the kick rounds to the beat that just played, and that beat
  /// has already been rendered carrying the old count. Waiting for the count would put
  /// the answer a bar later; the colour changes on the next frame instead.
  /// </summary>
  [Fact]
  public void APressJustAfterTheBeatChangesTheColourOnTheNextFrame() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));

    harness.SettledHue(0);
    double beat = harness.Clock.NowMicros;
    double quiet = harness.SettledHue(4);

    harness.Anchor(4, beat);

    double answered = harness.Settle();
    Assert.True(Separation(answered, quiet) > HueTolerance, "The press is answered without waiting for a beat.");

    double oneBarOn = harness.SettledHue(8);
    Assert.True(Separation(oneBarOn, answered) <= HueTolerance, "One bar after the anchor is not a change.");

    double twoBarsOn = harness.SettledHue(12);
    Assert.True(Separation(twoBarsOn, oneBarOn) > HueTolerance, "Two bars after the anchor is a change.");
  }

  /// <summary>
  /// A drop snaps to the downbeat it rounds to, which can be a beat or more behind the
  /// last one rendered. Answering that late would change the colour partway through the
  /// bar, so the restart is dropped and the count carries on from the new anchor.
  /// </summary>
  [Fact]
  public void ARestartOwedToABeatAlreadyPastDoesNotChangeTheColourMidBar() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));

    harness.SettledHue(0);
    double downbeat = harness.Clock.NowMicros;
    harness.SettledHue(4);
    double pastIt = harness.SettledHue(5);

    harness.Anchor(4, downbeat);

    double answered = harness.Settle();
    Assert.True(Separation(answered, pastIt) <= HueTolerance, "A restart a beat late is not answered mid-bar.");

    double oneBarOn = harness.SettledHue(8);
    Assert.True(Separation(oneBarOn, answered) <= HueTolerance, "One bar after the anchor is not a change.");

    double twoBarsOn = harness.SettledHue(12);
    Assert.True(Separation(twoBarsOn, oneBarOn) > HueTolerance, "Two bars after the anchor is a change.");
  }

  /// <summary>
  /// A positive offset runs the frame path ahead of the clock, so the anchored moment
  /// passes on the frame path before its beat has arrived. Answering on the clock would
  /// change the colour there and again when the beat landed; the answer waits for the beat.
  /// </summary>
  [Fact]
  public void AnEarlyPressUnderAPositiveOffsetWaitsForItsBeat() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0), offsetMs: 400);

    double before = harness.SettledHue(0);

    harness.Anchor(4, harness.Clock.NowMicros + (300 * 1000.0));

    double first = HueOf(harness.Engine.Render());
    harness.Clock.Advance(TimeSpan.FromMilliseconds(100));
    double second = HueOf(harness.Engine.Render());

    Assert.True(Separation(first, before) <= HueTolerance, "Nothing changes before the beat arrives.");
    Assert.True(Separation(second, first) <= HueTolerance, "Nothing changes before the beat arrives.");

    harness.Clock.Advance(TimeSpan.FromMilliseconds(200));
    double anchored = harness.SettledHue(4);

    Assert.True(Separation(anchored, before) > HueTolerance, "The anchored beat takes a colour when it lands.");
  }

  /// <summary>
  /// A source that goes quiet and comes back does not move the grid's anchor, and the
  /// beats carry the grid's bar, so the count carries on rather than restarting wherever
  /// the dropouts happened to fall.
  /// </summary>
  [Fact]
  public void AReAlignmentOnTheSamePhaseLeavesTheCountWhereItWas() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0));

    harness.SettledHue(0);

    double before = harness.SettledHue(4);

    Assert.True(Separation(before, HueOf(harness.Engine.Render())) <= HueTolerance, "One bar in is not a change.");
  }

  /// <summary>
  /// How long a bar is comes from the grid's own quantum rather than from a four
  /// written into the engine.
  ///
  /// At eight beats to the bar a downbeat lands every eight indices, so dividing by four
  /// steps the bar count twice per bar: "every two bars" becomes every four, or stops
  /// happening at all, depending on where the grid's anchor fell. Four is still the
  /// default and nothing about the tuned behaviour moves - this is the setting being
  /// honoured rather than a value being re-derived.
  /// </summary>
  [Theory]
  [InlineData(8L, false)]
  [InlineData(16L, true)]
  [InlineData(24L, false)]
  public void HowLongABarIsComesFromTheQuantumAndNotFromAFourInTheEngine(long index, bool changes) {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 2, PulseMs: 0), quantum: 8);

    harness.SettledHue(0);

    double before = HueOf(harness.Engine.Render());
    double after = harness.SettledHue(index);

    Assert.Equal(changes, Separation(after, before) > HueTolerance);
  }

  /// <summary>The fallback counts in the same unit, for the same reason.</summary>
  [Fact]
  public void TheFallbackWithoutADownbeatCountsTheQuantumToo() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 1, PulseMs: 0), quantum: 8);

    List<double> hues = [];
    for(long index = 0; index < 17; index++) {
      hues.Add(harness.SettledHue(index, barAligned: false));
    }

    for(long index = 1; index < 17; index++) {
      bool changed = Separation(hues[(int)index], hues[(int)index - 1]) > HueTolerance;

      Assert.Equal(index % 8 == 0, changed);
    }
  }

  /// <summary>
  /// With no downbeat known there is no bar to land on, so the fallback is the scene's
  /// raw form - every n-th beat from wherever the numbering starts. Changing on a
  /// guessed phase is worth more than never changing, and an alignment arriving later
  /// takes the decision back.
  /// </summary>
  [Fact]
  public void WithoutAKnownDownbeatTheColourStillChangesOnEveryNthBeat() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 1, PulseMs: 0));

    List<double> hues = [];
    for(long index = 0; index < 9; index++) {
      hues.Add(harness.SettledHue(index, barAligned: false));
    }

    for(long index = 1; index < 9; index++) {
      bool changed = Separation(hues[(int)index], hues[(int)index - 1]) > HueTolerance;

      Assert.Equal(index % 4 == 0, changed);
    }
  }
}
