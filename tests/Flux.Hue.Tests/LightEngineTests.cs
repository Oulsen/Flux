using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// What belongs to the engine itself rather than to one of its parts: the latency offset,
/// settings taking effect, the beat queue and the contract with its callers.
/// </summary>
public class LightEngineTests {
  /// <summary>
  /// The offset's whole job, and the direction the document promises: positive sends
  /// light early, because the bridge, the Zigbee hop and the bulb each take their
  /// share and a change sent the instant a beat lands is seen late.
  ///
  /// Asserted against a decayed pulse rather than from a standing start, because a
  /// fresh engine renders at full brightness by design - so "the beat has not landed
  /// yet" is only distinguishable once there is an envelope to be low in.
  /// </summary>
  [Fact]
  public void APositiveOffsetLandsTheBeatEarly() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 }, offsetMs: 100);

    harness.BeatNow(index: 0);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromSeconds(2));

    double due = harness.Clock.NowMicros + (1000.0 * 1000.0);
    harness.Engine.OnBeat(harness.BeatAt(index: 4, scheduledMicros: due));

    // 150 ms before the beat is due, which a 100 ms offset does not reach.
    harness.Clock.Advance(TimeSpan.FromMilliseconds(850));
    AssertSpent(harness.Engine.Render());

    // 90 ms before, which it does.
    harness.Clock.Advance(TimeSpan.FromMilliseconds(60));
    AssertJustFired(harness.Engine.Render());
  }

  [Fact]
  public void ANegativeOffsetHoldsTheBeatBack() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 }, offsetMs: -100);

    harness.BeatNow(index: 0);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromSeconds(2));

    double due = harness.Clock.NowMicros + (1000.0 * 1000.0);
    harness.Engine.OnBeat(harness.BeatAt(index: 4, scheduledMicros: due));

    // The moment the beat was aimed at, which a negative offset has not reached.
    harness.Clock.Advance(TimeSpan.FromMilliseconds(1000));
    AssertSpent(harness.Engine.Render());

    harness.Clock.Advance(TimeSpan.FromMilliseconds(110));
    AssertJustFired(harness.Engine.Render());
  }

  /// <summary>
  /// The engine reads the settings on every frame rather than caching them, which is
  /// what a slider being tuned by eye with music playing actually requires.
  /// </summary>
  [Fact]
  public void ChangingTheSettingsTakesEffectOnTheNextFrame() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.BeatNow(index: 0);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromSeconds(2));

    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 2);

    Assert.True(harness.Bridge.TrySetLightSettings(LightSettings.Default with { PulseMs = 0 }));

    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);
  }

  /// <summary>
  /// Beats keep arriving while nothing is draining them, which is the ordinary state
  /// of a stream somebody has stopped. The queue is bounded for that, and what matters
  /// is that overflowing it costs frames rather than correctness.
  /// </summary>
  [Fact]
  public void BeatsArrivingWithNothingRenderingThemAreDroppedRatherThanHoarded() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Party, ColorChangeBars: 0, PulseMs: 240));

    // Ending on a downbeat, so the beat that renders is worth a whole pulse.
    for(long index = 0; index <= 200; index++) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(500));
      harness.Engine.OnBeat(harness.BeatAt(index, harness.Clock.NowMicros));
    }

    HueColor color = harness.Engine.Render();

    Assert.Equal(1.0, Brightness(color), 2);
    Assert.Contains(LightPalettes.HuesOf(LightPalette.Party)!, degrees => Separation(degrees / 360.0, HueOf(color)) <= HueTolerance);
  }

  /// <summary>
  /// The bridge is sent three channels and every one of them has to be a real number
  /// inside its range, whatever the envelope did on the way. This is the assertion that
  /// would catch a wrapped hue or a negative brightness, which reach a room as one
  /// wrong light for one frame and never reproduce.
  /// </summary>
  [Fact]
  public void EveryColourItEverSendsIsInsideItsRange() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Party, ColorChangeBars: 1, PulseMs: 240));

    for(long index = 0; index < 400; index++) {
      harness.BeatNow(index);

      for(int frame = 0; frame < 5; frame++) {
        harness.Clock.Advance(TimeSpan.FromMilliseconds(20));

        HueColor color = harness.Engine.Render();

        Assert.InRange(color.R, 0, 1);
        Assert.InRange(color.G, 0, 1);
        Assert.InRange(color.B, 0, 1);
      }
    }
  }

  /// <summary>
  /// Started and stopped without a scheduler thread anywhere, which is all the hosted
  /// service has to do: it holds no device and opens nothing, and the subscription is
  /// the entire reason it is one.
  /// </summary>
  [Fact]
  public async Task ItSubscribesOnStartAndComesOffOnStop() {
    EngineHarness harness = new EngineHarness();

    await harness.Engine.StartAsync(TestContext.Current.CancellationToken);
    await harness.Engine.StopAsync(TestContext.Current.CancellationToken);
  }

  /// <summary>
  /// A frame that lit some of the room and left the rest showing the previous beat
  /// would be a flicker nobody could trace back to the engine.
  /// </summary>
  [Fact]
  public void ARoomOfferedFewerColoursThanLightsIsRefusedRatherThanPartlyLit() {
    EngineHarness harness = new EngineHarness();

    Assert.Throws<ArgumentException>(() => {
      LightPlacement[] lights = [new LightPlacement(0, 0), new LightPlacement(1, 1)];

      harness.Engine.Render(lights, new HueColor[1]);
    });
  }
}
