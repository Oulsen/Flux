namespace Flux.Hue;

/// <summary>
/// The colour wheel as the light engine needs it: hues are numbers on a wheel of 1, and
/// every piece of the engine that picks, slides or draws one goes through here.
///
/// Written out rather than taken from <c>HueApi.ColorConverters</c> on purpose: this is
/// the same conversion the scene used, saturation pinned at 1 and brightness scaling the
/// result linearly, so the colours match what was tuned. Gamma and the bridge's own
/// colour space are a separate question, and a correction invented here would be the
/// wrong one to inherit.
/// </summary>
internal static class HueWheel {
  /// <summary>A fully saturated hue at a given brightness, as red, green and blue.</summary>
  internal static HueColor FromHue(double hue, double brightness) {
    double position = Wrap(hue) * 6.0;
    int sector = (int)position;
    double offset = position - sector;

    double rising = brightness * offset;
    double falling = brightness * (1 - offset);

    return sector switch {
      0 => new HueColor(brightness, rising, 0),
      1 => new HueColor(falling, brightness, 0),
      2 => new HueColor(0, brightness, rising),
      3 => new HueColor(0, falling, brightness),
      4 => new HueColor(rising, 0, brightness),
      _ => new HueColor(brightness, 0, falling),
    };
  }

  /// <summary>The shorter of the two ways round the wheel between two hues.</summary>
  internal static double Separation(double first, double second) {
    double difference = Math.Abs(Wrap(first) - Wrap(second));

    return Math.Min(difference, 1 - difference);
  }

  /// <summary>A hue folded back into 0 to just under 1, from anywhere.</summary>
  internal static double Wrap(double hue) {
    return hue - Math.Floor(hue);
  }
}
