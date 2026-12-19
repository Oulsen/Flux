namespace Flux.Hue;

/// <summary>
/// When the strobe is white and what white is, on the beat grid.
///
/// The scene's rule on Flux's grid: a cycle of <see cref="LightSettings.StrobeCycle"/>
/// per cent of a beat, counted from the last beat's own scheduled moment (the argument
/// the pulse makes) so the flashes and the beats are one grid rather than two drifting
/// ones. With no beat yet there is no grid to flash on and nothing happens, which is also
/// what the scene did without a tempo.
/// </summary>
internal static class StrobeFlash {
  /// <summary>
  /// How much of each strobe cycle is the white flash. The scene's number.
  ///
  /// A quarter, which the scene chose so that the lights have time to react even at
  /// fast settings: most of every cycle is the ordinary room, and the flash is the
  /// short part.
  /// </summary>
  private const double StrobeDuty = 0.25;

  /// <summary>
  /// How many beat lengths after the last beat the strobe keeps running before it
  /// stops. The break wave stops on the same rule.
  ///
  /// Flux's own. The scene's grid ran on time alone and never stopped once it had a
  /// tempo, but Flux's beats come from a source that can go away - Link closing, a
  /// tempo cleared - and a strobe extrapolating a grid that is gone is a room
  /// flashing to nothing. Two is the scheduler's own figure for when a timeline has
  /// gone stale, so the strobe gives up at the same point the beats themselves do; a
  /// single late beat is well inside it.
  /// </summary>
  internal const double StrobeStaleBeats = 2.0;

  /// <summary>Whether this instant falls inside a strobe flash.</summary>
  internal static bool IsFlash(double now, BeatTiming timing, LightSettings settings) {
    if(timing.LastBeatMicros is not { } beat || timing.PeriodMicros is not { } period) {
      return false;
    }

    double since = now - beat;

    if(since < 0 || since > period * StrobeStaleBeats) {
      return false;
    }

    double cycle = period * settings.StrobeCycle / LightSettings.MaxPercent;

    return (since % cycle) / cycle < StrobeDuty;
  }

  /// <summary>
  /// Every light white, at the room's ceiling.
  ///
  /// The scene's flash was white at full, drawn over everything. White is kept; full is
  /// not: <see cref="LightSettings.Brightness"/> is how bright the room is allowed to
  /// get, and a strobe ignoring it would make the one control somebody reaches for first
  /// stop working at the moment it matters most. It also keeps a blackout black.
  /// </summary>
  internal static HueColor Flash(LightSettings settings, int lights, Span<HueColor> colors) {
    double ceiling = settings.Brightness / (double)LightSettings.MaxPercent;
    HueColor white = new HueColor(ceiling, ceiling, ceiling);

    colors[..lights].Fill(white);

    return white;
  }
}
