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
}
