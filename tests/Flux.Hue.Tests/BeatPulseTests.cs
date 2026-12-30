using Flux.Audio;
using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// <see cref="BeatPulse"/> and <see cref="Envelope"/> through the engine: the height and
/// shape of a beat's pulse, what gates it, and which lights it reaches.
/// </summary>
public class BeatPulseTests {
  [Fact]
  public void ABeatDrivesTheBrightnessToFullAndItFadesFromThere() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.BeatNow(index: 0);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);

    harness.Clock.Advance(TimeSpan.FromMilliseconds(240));
    Assert.Equal(SpentBrightness, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// The peak has width, because a bulb is not a monitor: the bridge forwards at about
  /// 25 updates a second, so a decay that starts falling the instant the beat lands has
  /// its top resampled away before any bulb renders it. The pulse holds for two bridge
  /// frames and falls over what is left - and the test above pins the other half of the
  /// arrangement, that hold plus fall still spans exactly the slider's number.
  /// </summary>
  [Fact]
  public void ThePulseHoldsItsPeakBeforeTheFadeBegins() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.BeatNow(index: 0);
    harness.Engine.Render();

    // Inside the 80 ms hold, where the old curve had already fallen to less than half.
    harness.Clock.Advance(TimeSpan.FromMilliseconds(70));
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);

    // Well into the fall: below the peak, nowhere near spent.
    harness.Clock.Advance(TimeSpan.FromMilliseconds(70));
    double falling = Brightness(harness.Engine.Render());
    Assert.True(falling < 0.99, $"The pulse is still at {falling:F3} past its hold, so it is not falling.");
    Assert.True(falling > SpentBrightness, $"The pulse fell to {falling:F3} in 140 ms, so the hold did not happen.");
  }

  /// <summary>
  /// The frame that consumes a beat runs ahead of the audio - the latency offset shifts
  /// it early on purpose - so the kick the beat announces has usually not reached the
  /// analyzer at the moment the strength is first read. The strength may rise while the
  /// pulse is alive, so the hit counts when it lands instead of being judged by the gap
  /// before it.
  /// </summary>
  [Fact]
  public void AKickThatLandsAfterTheBeatIsConsumedStillCountsForThePulse() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    // The track's own kick first, and then a beat consumed in the gap before the next
    // one lands, where the kick band is at a fraction of it: the gate reads no kick.
    // The mids hold the room at the same level throughout, so the passage stays one
    // passage and only the kick is in question.
    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 0.3);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromSeconds(1));
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.3, Mids: 1, Highs: 0.3);
    harness.BeatNow(index: 0);
    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 3);

    // Two stream frames later the kick arrives, and the pulse takes its full height.
    harness.Clock.Advance(TimeSpan.FromMilliseconds(40));
    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 0.3);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// The other half of the ratchet's contract: it can only pass a hit along, never
  /// invent one. A beat in a passage where the kick band sits well under the track's
  /// own kick stays gated shut
  /// however long the pulse waits, which is what keeps a breakdown dark.
  /// </summary>
  [Fact]
  public void AKickThatNeverArrivesLeavesThePulseGatedShut() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 0.3);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromSeconds(1));
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.3, Mids: 1, Highs: 0.3);
    harness.BeatNow(index: 0);
    harness.Engine.Render();

    harness.Clock.Advance(TimeSpan.FromMilliseconds(40));
    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// A break that keeps its bassline: the kick band holds well under the track's own
  /// kick, and half a minute in it must still not read as a kick. Against a reference
  /// falling to a tenth in a minute it did, within seconds, and the room pulsed through
  /// the break.
  /// </summary>
  [Fact]
  public void ABreakWithItsBassStillInDoesNotPulseHalfAMinuteIn() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0.95, Highs: 0.5);
    harness.Engine.Render();

    // About eighteen decibels under the kick, for thirty seconds.
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.55, Mids: 0.95, Highs: 0.5);
    for(int frame = 0; frame < 1500; frame++) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      harness.Engine.Render();
    }

    harness.BeatNow(index: 0);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromMilliseconds(40));

    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// A held bass as loud as the track's kick is not a kick: the sub band has to thump -
  /// rise and fall within the beat - before the kick band's level is believed. A break
  /// recorded on 2026-11-12 pulsed on every beat until this was asked.
  /// </summary>
  [Fact]
  public void ALoudLowEndThatDoesNotThumpIsNotAKick() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0.5, Highs: 0.5) { SubDb = -30 };
    for(int frame = 0; frame < 100; frame++) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      harness.Engine.Render();
    }

    harness.BeatNow(index: 0);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromMilliseconds(40));
    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 3);

    // The same level, thumping: twenty decibels up and down every quarter of a second.
    for(int frame = 0; frame < 100; frame++) {
      harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0.5, Highs: 0.5) { SubDb = (frame / 12) % 2 == 0 ? -30 : -50 };
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      harness.Engine.Render();
    }

    harness.BeatNow(index: 4);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// A bass that fills the gap between kicks leaves the sub band nothing to swing
  /// against, so the kick band's own attack has to count: a sharp rise is a kick, the
  /// same climb taken slowly is not.
  /// </summary>
  [Fact]
  public void AKickAttackOverAHeldBassIsAKickAndASlowSwellIsNot() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    // Six decibels up over half a second and down again, under an unmoving sub band.
    for(int frame = 0; frame < 150; frame++) {
      double up = 1 - Math.Abs(((frame % 50) / 25.0) - 1);
      harness.Heard.Bands = new SpectrumLevels(Kick: Math.Pow((64 + (6 * up)) / 70, 2), Mids: 0.5, Highs: 0.5) { SubDb = -30 };
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      harness.Engine.Render();
    }

    harness.BeatNow(index: 0);
    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 3);

    // The same six decibels, arriving at once every quarter of a second.
    for(int frame = 0; frame < 100; frame++) {
      harness.Heard.Bands = new SpectrumLevels(Kick: Math.Pow((frame % 12 < 6 ? 70 : 64) / 70.0, 2), Mids: 0.5, Highs: 0.5) { SubDb = -30 };
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      harness.Engine.Render();
    }

    harness.BeatNow(index: 4);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// A rise is measured from the previous reading at least, so a slow stream or a stalled
  /// frame, with nothing else inside the tenth of a second, still hears the kick arrive.
  /// </summary>
  [Theory]
  [InlineData(100)]
  [InlineData(250)]
  public void AKickAttackIsStillHeardWithFramesFarApart(int frameMillis) {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    void Hear(double kickDb, int frames) {
      harness.Heard.Bands = new SpectrumLevels(Kick: Math.Pow(kickDb / 70, 2), Mids: 0.5, Highs: 0.5) { SubDb = -30 };
      for(int frame = 0; frame < frames; frame++) {
        harness.Clock.Advance(TimeSpan.FromMilliseconds(frameMillis));
        harness.Engine.Render();
      }
    }

    Hear(64, frames: 30);
    Hear(70, frames: 1);
    harness.BeatNow(index: 0);

    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// The downbeat takes the whole pulse, the middle of the bar most of one and the rest
  /// about a third, so the room moves in bars rather than flashing alike on every beat.
  /// With nothing to listen to, so the accent is the only thing sizing the pulse.
  /// </summary>
  [Theory]
  [InlineData(0, 1.0)]
  [InlineData(1, 0.35)]
  [InlineData(2, 0.6)]
  [InlineData(3, 0.35)]
  [InlineData(4, 1.0)]
  public void ABeatsPulseFollowsWhereItFallsInTheBar(long index, double accent) {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.BeatNow(index);

    Assert.Equal(0.15 + (0.85 * accent), Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// The bar is followed before anybody anchors it too: the position then counts from
  /// wherever the grid started, and the colour changes on that same position 1, so the
  /// strong pulse and the change still land together.
  /// </summary>
  [Fact]
  public void AnUnanchoredBarStillAccentsItsFirstBeat() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.BeatNow(index: 1, barAligned: false);
    Assert.Equal(0.15 + (0.85 * 0.35), Brightness(harness.Engine.Render()), 3);

    harness.Clock.Advance(TimeSpan.FromMilliseconds(1500));
    harness.BeatNow(index: 4, barAligned: false);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// A passage well under the track's own level gets a smaller pulse, kick and all. On a
  /// decibel scale a quieter passage still reads most of the drop's energy, which the
  /// loudness gate counts as fully playing, so this is what keeps it from pulsing as hard
  /// as the drop did.
  /// </summary>
  [Fact]
  public void AQuieterPassagePulsesLessThanTheDropBeforeIt() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromSeconds(4));
    harness.BeatNow(index: 0);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);

    // Three quarters of the drop's energy, which on the band scale is about nine decibels
    // down, kick in proportion, held long enough for the average to settle.
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.75, Mids: 0.75, Highs: 0.75);
    for(int frame = 0; frame < 300; frame++) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      harness.Engine.Render();
    }

    double resting = Brightness(harness.Engine.Render());
    harness.BeatNow(index: 4);
    double quieter = Brightness(harness.Engine.Render());
    Assert.True(quieter < 0.75, $"A passage nine decibels under the drop still pulsed to {quieter:F3}.");
    Assert.True(quieter > 2 * resting, $"A passage nine decibels under the drop, kick and all, barely pulsed ({quieter:F3} from {resting:F3}).");
  }

  /// <summary>
  /// The floor exists for the reason the stream's holding colour is a dim white rather
  /// than black: a light that goes out between beats looks exactly like a light that
  /// has stopped receiving anything, and between beats is most of the time.
  /// </summary>
  [Fact]
  public void ThePulseFadesToADimRoomRatherThanToDarkness() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.BeatNow(index: 0);
    harness.Engine.Render();

    harness.Clock.Advance(TimeSpan.FromSeconds(10));

    double brightness = Brightness(harness.Engine.Render());
    Assert.True(brightness > 0.14, $"A spent pulse left the lights at {brightness:F3}, which is off rather than dim.");
    Assert.True(brightness < 0.16, $"A pulse ten seconds old is still at {brightness:F3} and has not faded.");
  }

  /// <summary>
  /// Zero is a steady colour and not a one-frame flash. Both readings of "instant" are
  /// defensible and only one is useful: a 20 ms strobe at 50 Hz is nobody's setting,
  /// while holding the colour is what the change interval sounds like on its own.
  /// </summary>
  [Fact]
  public void NoPulseMeansASteadyColourRatherThanAFlash() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 0 });

    harness.BeatNow(index: 0);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);

    harness.Clock.Advance(TimeSpan.FromSeconds(3));
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);
  }

  /// <summary>
  /// Full and not resting before the first beat, on the argument that chose the
  /// stream's holding colour: "no music yet" is exactly when somebody is standing in
  /// the room asking whether Flux has the lights, and a light at its floor cannot
  /// answer them.
  /// </summary>
  [Fact]
  public void TheLightsAreOnBeforeAnyBeatHasArrived() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);
  }

  /// <summary>
  /// The assertion behind the claim that adding two controls changed nothing about how
  /// the engine looks. Before they existed the envelope ran between a fixed floor of
  /// 0.15 and a fixed peak of 1.0, and full brightness at a depth of 85 is those two
  /// numbers arrived at from the other direction. If this ever fails, a default moved
  /// and somebody's tuned room moved with it.
  /// </summary>
  [Fact]
  public void TheDefaultsReproduceTheFixedEnvelopeFromBeforeTheControlsExisted() {
    EngineHarness harness = new EngineHarness(LightSettings.Default);

    harness.BeatNow(index: 0);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);

    harness.Clock.Advance(TimeSpan.FromSeconds(10));
    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 6);
  }

  /// <summary>
  /// Brightness is the ceiling for everything sent, so a beat cannot drive the lights
  /// past it. Zero is a blackout and is allowed on purpose: it is a real thing to ask
  /// for, and the page says "off" at that end rather than leaving somebody wondering
  /// whether the stream died.
  /// </summary>
  [Theory]
  [InlineData(100, 1.0)]
  [InlineData(60, 0.6)]
  [InlineData(20, 0.2)]
  [InlineData(0, 0.0)]
  public void NothingTheEngineSendsIsBrighterThanTheBrightnessCeiling(int brightness, double ceiling) {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { Brightness = brightness });

    harness.BeatNow(index: 0);
    Assert.Equal(ceiling, Brightness(harness.Engine.Render()), 6);

    // And nowhere in the fade either, which is the half a ceiling has to also cover.
    for(int frame = 0; frame < 30; frame++) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));

      Assert.True(Brightness(harness.Engine.Render()) <= ceiling + 1e-9);
    }
  }

  [Fact]
  public void ADepthOfNothingHoldsTheLightSteadyThroughTheBeat() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseDepth = 0 });

    harness.BeatNow(index: 0);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);

    harness.Clock.Advance(TimeSpan.FromSeconds(1));
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);
  }

  /// <summary>
  /// A full depth fades to the lowest setting rather than to nothing, which is a change
  /// of mind made on 2026-09-11 while looking at the lights: they should never go out,
  /// only down. A light that is off is indistinguishable from a light that has stopped
  /// receiving anything, and between beats is most of the time.
  /// </summary>
  [Fact]
  public void AFullDepthFadesToTheLowestSettingRatherThanToNothing() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseDepth = 100 });

    harness.BeatNow(index: 0);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);

    harness.Clock.Advance(TimeSpan.FromSeconds(10));
    Assert.Equal(0.05, Brightness(harness.Engine.Render()), 6);
  }

  /// <summary>
  /// A blackout is still black. Somebody who sets the brightness to zero is asking for no
  /// light rather than for a little, and a floor that ignored that would be the setting
  /// refusing the request.
  /// </summary>
  [Fact]
  public void ABlackoutIsStillBlack() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { Brightness = 0, PulseDepth = 100 });

    harness.BeatNow(index: 0);
    Assert.Equal(0.0, Brightness(harness.Engine.Render()), 6);

    harness.Clock.Advance(TimeSpan.FromSeconds(10));
    Assert.Equal(0.0, Brightness(harness.Engine.Render()), 6);
  }

  /// <summary>
  /// The reason depth exists rather than a fixed floor, stated as a measurement. A
  /// 40 ms pulse is spent in two frames at 50 Hz, and under the old fixed floor that
  /// left the room sitting at 15 per cent almost all of the time - which reads as "the
  /// pulse does not do much brightness" rather than as a short pulse. A shallow depth
  /// puts the same quick flash on top of a bright room.
  /// </summary>
  [Fact]
  public void AShallowPulsePutsAQuickFlashOnABrightRoomRatherThanADarkOne() {
    EngineHarness deep = new EngineHarness(LightSettings.Default with { PulseMs = 40, PulseDepth = 85 });
    EngineHarness shallow = new EngineHarness(LightSettings.Default with { PulseMs = 40, PulseDepth = 20 });

    deep.BeatNow(index: 0);
    shallow.BeatNow(index: 0);
    deep.Engine.Render();
    shallow.Engine.Render();

    // A third of a beat at 130 BPM: long past a 40 ms pulse, and where the eye spends
    // almost all of its time.
    deep.Clock.Advance(TimeSpan.FromMilliseconds(150));
    shallow.Clock.Advance(TimeSpan.FromMilliseconds(150));

    Assert.Equal(0.15, Brightness(deep.Engine.Render()), 3);
    Assert.Equal(0.80, Brightness(shallow.Engine.Render()), 3);
  }

  /// <summary>
  /// The downbeat reaches every light, and each beat after it one third of the room,
  /// moving outward from the centre, so the pulse travels instead of every light firing
  /// on the same instant. Nothing is heard, so the lights outside the group sit at the
  /// resting level rather than at their shimmer.
  /// </summary>
  [Theory]
  [InlineData(0, "111111111")]
  [InlineData(1, "111000000")]
  [InlineData(2, "000111000")]
  [InlineData(3, "000000111")]
  [InlineData(4, "111111111")]
  public void EachBeatAfterTheDownbeatPulsesTheNextPartOfTheRoomOutward(long index, string pulsed) {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    double[] ats = [0, 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1];

    harness.BeatNow(index);
    (_, HueColor[] lights) = RenderRoom(harness, ats);

    string actual = string.Concat(lights.Select(light => Brightness(light) > 0.16 ? '1' : '0'));
    Assert.Equal(pulsed, actual);
  }

  /// <summary>
  /// A colour change on a downbeat turns the travel round, so the bar after it rolls in
  /// from the edges, and the next change sends it back outward.
  /// </summary>
  [Fact]
  public void AColourChangeTurnsTheTravelRound() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240, ColorChangeBars = 1 });
    double[] ats = [0, 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1];

    string PulsedAfter(long index) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(500));
      harness.BeatNow(index);
      (_, HueColor[] lights) = RenderRoom(harness, ats);

      return string.Concat(lights.Select(light => Brightness(light) > 0.16 ? '1' : '0'));
    }

    // Beat 0 is a change, so the bar after it travels inward; beat 4 changes it back.
    PulsedAfter(0);
    Assert.Equal("000000111", PulsedAfter(1));
    PulsedAfter(2);
    PulsedAfter(3);
    PulsedAfter(4);
    Assert.Equal("111000000", PulsedAfter(5));
  }

  /// <summary>
  /// With fewer lights than there are beats to share out, some beats would reach no
  /// light at all, so every light takes every pulse instead.
  /// </summary>
  [Fact]
  public void ARoomWithTooFewLightsToTravelPulsesAllOfThem() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.BeatNow(index: 2);
    (_, HueColor[] lights) = RenderRoom(harness, 0, 1);

    Assert.All(lights, light => Assert.True(Brightness(light) > 0.16));
  }
}
