using Flux.Audio;
using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary><see cref="Sparkles"/> through the engine: what a hi-hat looks like in the room.</summary>
public class SparklesTests {
  /// <summary>
  /// A hi-hat hit lifts one light, briefly, and leaves the rest of the room where it was:
  /// a single light flicking up reads as a hat, several together as another beat.
  /// </summary>
  [Fact]
  public void AHatHitSparklesOneLightBriefly() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    double[] ats = [0, 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1];

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1) { HatsDb = -50 };
    harness.BeatNow(index: 0);
    RiseOver(harness, 2000, ats);
    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1) { HatsDb = -85 };
    RiseOver(harness, 2000, ats);

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1) { HatsDb = -50 };
    harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
    (_, HueColor[] hit) = RenderRoom(harness, ats);

    Assert.Single(hit, light => Brightness(light) > 0.5);
    Assert.Equal(8, hit.Count(light => Brightness(light) < 0.16));

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1) { HatsDb = -85 };
    RiseOver(harness, 200, ats);
    (_, HueColor[] after) = RenderRoom(harness, ats);

    Assert.All(after, light => Assert.True(Brightness(light) < 0.16, $"A sparkle is still lit at {Brightness(light):F3} 200 ms on."));
  }

  [Theory]
  [InlineData(LightMovement.Off, false, 16)]
  [InlineData(LightMovement.Calm, false, 4)]
  [InlineData(LightMovement.Lively, false, 16)]
  [InlineData(LightMovement.Calm, true, 2)]
  [InlineData(LightMovement.Lively, true, 16)]
  public void ACalmRoomSparklesOnFewerHatsAndFewerStillBesideTheSnare(LightMovement busy, bool snare, int expected) {
    Sparkles sparkles = new Sparkles();
    int seen = 0;

    // Two seconds of sixteenths at 120 BPM.
    for(int hat = 0; hat < 16; hat++) {
      double now = hat * 125 * LightClock.MicrosPerMilli;
      sparkles.Start(now, lights: 5, colorRoll: 1, busy, ceiling: 1, snare);
      seen += Enumerable.Range(0, 5).Any(light => sparkles.LiftOf(light, now) == 0.75) ? 1 : 0;
    }

    Assert.Equal(expected, seen);
  }

  [Theory]
  [InlineData(0.55, false)]
  [InlineData(1, true)]
  public void ABreakdownHasNoSparkles(double ceiling, bool expected) {
    Sparkles sparkles = new Sparkles();

    sparkles.Start(0, lights: 5, colorRoll: 1, LightMovement.Lively, ceiling, snare: false);

    Assert.Equal(expected, Enumerable.Range(0, 5).Any(light => sparkles.LiftOf(light, 0) > 0));
  }
}
