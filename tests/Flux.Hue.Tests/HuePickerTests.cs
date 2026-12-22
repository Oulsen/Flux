using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// <see cref="HuePicker"/> through the engine: the palettes, the slide toward a new hue and
/// how colours are divided between the lights.
/// </summary>
public class HuePickerTests {
  /// <summary>
  /// A palette is a constraint on the colour and not a suggestion, and this is the
  /// assertion that would catch a hue picked from the wrong table or divided by the
  /// wrong number.
  /// </summary>
  [Theory]
  [InlineData(LightPalette.Warm)]
  [InlineData(LightPalette.Cool)]
  [InlineData(LightPalette.Neon)]
  [InlineData(LightPalette.Sunset)]
  [InlineData(LightPalette.Ocean)]
  [InlineData(LightPalette.Forest)]
  [InlineData(LightPalette.Party)]
  public void EveryColourAPaletteProducesIsOneOfItsOwn(LightPalette palette) {
    EngineHarness harness = new EngineHarness(new LightSettings(palette, ColorChangeBars: 0, PulseMs: 0));
    IReadOnlyList<int> allowed = LightPalettes.HuesOf(palette)!;

    for(long index = 0; index < 40; index++) {
      double hue = harness.SettledHue(index);

      Assert.Contains(allowed, degrees => Separation(degrees / 360.0, hue) <= HueTolerance);
    }
  }

  /// <summary>
  /// A tight palette is the interesting case and the reason the engine keeps the
  /// farthest candidate rather than the last one. <c>Ocean</c> spans fifty degrees in
  /// total, where the required 0.12 is forty-three, so only its two extremes clear the
  /// threshold and from the other six hues every one of the fifty attempts fails -
  /// taking whichever was tried last can then hand back the colour already on screen,
  /// and a change nobody can see is the one thing the separation rule exists to
  /// prevent.
  /// </summary>
  [Fact]
  public void ATightPaletteStillChangesColourEvenThoughItCannotSatisfyTheSeparation() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Ocean, ColorChangeBars: 0, PulseMs: 0));

    double previous = harness.SettledHue(index: 0);

    for(long index = 1; index < 20; index++) {
      double hue = harness.SettledHue(index);

      Assert.True(Separation(hue, previous) > HueTolerance, $"Ocean repeated its colour on beat {index}.");
      previous = hue;
    }
  }

  /// <summary>
  /// A colour slides to its target rather than jumping, so a frame taken immediately
  /// after a change is between the two rather than at either.
  /// </summary>
  [Fact]
  public void TheColourSlidesTowardItsTargetInsteadOfJumping() {
    EngineHarness harness = new EngineHarness(new LightSettings(LightPalette.Random, ColorChangeBars: 0, PulseMs: 0));

    double first = harness.SettledHue(index: 0);

    harness.BeatNow(index: 1);
    harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
    double moving = HueOf(harness.Engine.Render());

    harness.Clock.Advance(TimeSpan.FromSeconds(2));
    double settled = HueOf(harness.Engine.Render());

    Assert.True(Separation(moving, first) > HueTolerance, "The colour had not started moving one frame after the beat.");
    Assert.True(Separation(moving, settled) > HueTolerance, "The colour arrived instantly rather than sliding.");
  }

  /// <summary>
  /// Above one colour the room splits along the same axis that already decides how hard
  /// each light is hit, so the two say the same thing rather than two unrelated ones.
  /// </summary>
  [Fact]
  public void TwoColoursSplitTheRoomAtTheMiddleOfTheFrequencyAxis() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 0, ColorCount = 2 });

    RenderRoom(harness, 0, 0.25, 0.75, 1);
    harness.Clock.Advance(TimeSpan.FromSeconds(2));

    (_, HueColor[] lights) = RenderRoom(harness, 0, 0.25, 0.75, 1);

    Assert.Equal(HueOf(lights[0]), HueOf(lights[1]), HueTolerance);
    Assert.Equal(HueOf(lights[2]), HueOf(lights[3]), HueTolerance);
    Assert.True(
      Separation(HueOf(lights[0]), HueOf(lights[2])) > HueTolerance,
      "The two halves of the room are on the same hue, so the split is not visible.");
  }

  /// <summary>
  /// The three layouts divide the same room the same way round and differ only in how the
  /// divisions are handed out, which is what makes them comparable by standing in front of
  /// them. Alternating is the one that says so most clearly: neighbours in space disagree
  /// by design, where radial groups them.
  /// </summary>
  [Fact]
  public void AlternatingHandsNeighbouringLightsDifferentColours() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with {
      PulseMs = 0,
      ColorCount = 2,
      ColorLayout = LightColorLayout.Alternating,
    });

    RenderRoom(harness, 0, 0.25, 0.5, 0.75, 1);
    harness.Clock.Advance(TimeSpan.FromSeconds(2));

    (_, HueColor[] lights) = RenderRoom(harness, 0, 0.25, 0.5, 0.75, 1);

    // Ranks 0 to 4 over five lights, so the groups run A B A B A.
    Assert.Equal(HueOf(lights[0]), HueOf(lights[2]), HueTolerance);
    Assert.Equal(HueOf(lights[2]), HueOf(lights[4]), HueTolerance);
    Assert.Equal(HueOf(lights[1]), HueOf(lights[3]), HueTolerance);
    Assert.True(
      Separation(HueOf(lights[0]), HueOf(lights[1])) > HueTolerance,
      "Neighbouring lights are on the same hue, so the room is not alternating.");
  }

  /// <summary>
  /// Random is stable between colour changes rather than re-drawn per frame, which is the
  /// difference between a room whose shape changes with the music and a room full of
  /// flickering.
  /// </summary>
  [Fact]
  public void RandomHoldsItsAssignmentUntilTheColoursChange() {
    EngineHarness harness = new EngineHarness(new LightSettings(
      LightPalette.Party,
      ColorChangeBars: 16,
      PulseMs: 0,
      ColorCount: 3,
      ColorLayout: LightColorLayout.Random));

    RenderRoom(harness, 0, 0.25, 0.5, 0.75, 1);
    harness.Clock.Advance(TimeSpan.FromSeconds(2));

    (_, HueColor[] first) = RenderRoom(harness, 0, 0.25, 0.5, 0.75, 1);

    harness.Clock.Advance(TimeSpan.FromMilliseconds(100));

    (_, HueColor[] second) = RenderRoom(harness, 0, 0.25, 0.5, 0.75, 1);

    for(int index = 0; index < first.Length; index++) {
      Assert.Equal(HueOf(first[index]), HueOf(second[index]), HueTolerance);
    }
  }
}
