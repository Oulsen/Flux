using Xunit;

namespace Flux.Hue.Tests;

/// <summary>
/// Reading a colour back, which is how every light engine assertion works: the engine's
/// entire output is a colour, so the two things it decides are recovered from one. The
/// largest channel of a fully saturated colour is its brightness, and the ratio between the
/// channels is its hue. That is the property that makes the engine testable at all, and it
/// is why <see cref="ILightSource.Render"/> returns a value instead of writing one somewhere.
/// </summary>
internal static class EngineTestKit {
  /// <summary>How close two hues have to be to count as the same one. Wide enough for the arithmetic, far narrower than anything visible.</summary>
  internal const double HueTolerance = 1e-6;

  /// <summary>Where a beat's pulse has fallen to by the time the pulse is spent: the rest level plus a tenth of what was above it.</summary>
  internal const double SpentBrightness = 0.15 + (0.85 * 0.1);

  /// <summary>
  /// That a pulse has just started, asserted as a threshold rather than as a value.
  ///
  /// The exact brightness depends on how many milliseconds past the trigger the frame
  /// landed, which is the thing under test in the offset cases - so pinning it would
  /// mean asserting the answer to the question being asked.
  /// </summary>
  internal static void AssertJustFired(HueColor color) {
    double brightness = Brightness(color);

    Assert.True(brightness > 0.9, $"The pulse should have just fired and the lights are at {brightness:F3}.");
  }

  /// <summary>That no pulse is in flight, so the lights are back at their resting level.</summary>
  internal static void AssertSpent(HueColor color) {
    double brightness = Brightness(color);

    Assert.True(brightness < 0.2, $"No pulse was due and the lights are at {brightness:F3}.");
  }

  /// <summary>
  /// Renders a room whose lights listen at the given points on the frequency axis.
  ///
  /// The channel ids are the array positions, which is not how a real room numbers
  /// them and does not matter here: the engine is handed placements and never looks an
  /// id up. What it means for the reader is that the colours come back in the order the
  /// frequencies were asked for.
  /// </summary>
  internal static (HueColor Shared, HueColor[] Lights) RenderRoom(EngineHarness harness, params double[] ats) {
    LightPlacement[] lights = new LightPlacement[ats.Length];
    for(int index = 0; index < ats.Length; index++) {
      lights[index] = new LightPlacement(index, ats[index]);
    }

    HueColor[] colors = new HueColor[ats.Length];

    return (harness.Engine.Render(lights, colors), colors);
  }

  /// <summary>
  /// Renders the room a frame at a time for <paramref name="milliseconds"/>, which is what
  /// the smoothed lift between beats needs to rise: it answers within a few frames and
  /// never on the frame the music changes.
  /// </summary>
  internal static void RiseOver(EngineHarness harness, int milliseconds, params double[] ats) {
    for(int elapsed = 0; elapsed < milliseconds; elapsed += 20) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      RenderRoom(harness, ats);
    }
  }

  internal static double Brightness(HueColor color) {
    return Math.Max(color.R, Math.Max(color.G, color.B));
  }

  /// <summary>The hue a colour represents, recovered from the ratio between its channels.</summary>
  internal static double HueOf(HueColor color) {
    double max = Math.Max(color.R, Math.Max(color.G, color.B));
    double min = Math.Min(color.R, Math.Min(color.G, color.B));
    double range = max - min;

    if(range <= 0) {
      return 0;
    }

    double sixth = max == color.R
      ? (((color.G - color.B) / range) + 6) % 6
      : max == color.G
        ? ((color.B - color.R) / range) + 2
        : ((color.R - color.G) / range) + 4;

    return sixth / 6.0;
  }

  /// <summary>
  /// The shorter of the two ways round the wheel, which is the only comparison that
  /// works here: 0.999 and 0.001 are neighbours and both are red, and subtracting them
  /// says they are almost a full turn apart.
  /// </summary>
  internal static double Separation(double first, double second) {
    double difference = Math.Abs(first - second);

    return Math.Min(difference, 1 - difference);
  }
}
