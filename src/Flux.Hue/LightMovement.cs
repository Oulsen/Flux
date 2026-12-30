namespace Flux.Hue;

/// <summary>
/// How busy the room is on top of the beat: the movements across it in a full part, the
/// snare's own lights and the hi-hats' sparkles.
///
/// A choice of its own because it is a taste of its own. <see cref="LightSettings.PulseDepth"/>
/// softens everything at once, the kick included, and somebody who wants a calmer room usually
/// wants the kick left as it is. The downbeat, breakdowns and drops are the same in all three,
/// and so is the kick in the lights that do not have the snare.
/// </summary>
public enum LightMovement {
  /// <summary>
  /// No lights for the snare and no movement by where the lights stand: beats travel from the
  /// centre out, as in a room without positions, and every hat sparkles.
  /// </summary>
  Off,

  /// <summary>
  /// Soft sweeps only, slower in fast music, a softer snare and fewer sparkles.
  ///
  /// The default, after the first time the movements were seen in a room: the changing was
  /// right and everything together was too busy.
  /// </summary>
  Calm,

  /// <summary>Chases and sweeps, with the lights they are not on held well back, and every sparkle.</summary>
  Lively,
}
