namespace Flux.Hue;

/// <summary>
/// Where this frame sits between the resting level and full, in parts.
///
/// Parts rather than one number, which is what makes the spatial behaviour possible
/// without a new setting: a light's own band scales the pulse above the floor and never
/// the floor itself, so a light listening to a silent band drops back to the room's
/// resting level rather than going out. A light that goes out looks exactly like a light
/// that has stopped receiving anything.
/// </summary>
/// <param name="Floor">The resting level, which a light never drops below while a stream is open.</param>
/// <param name="Ceiling">The brightest this room is allowed to get.</param>
/// <param name="Decay">How much of the last beat's pulse is left, 1 at the beat and falling.</param>
/// <param name="Loudness">
/// How much of the range above the floor the music is currently entitled to.
///
/// Applied to everything above the floor and never to the floor itself, for the same
/// reason as the spatial share: it says whether anything is playing, and a stop has to mean
/// no pulse rather than a lower resting level. How loud a passage is does lower both ends,
/// before this is applied, see <see cref="PassageLevel"/>.
/// </param>
/// <param name="Strength">
/// How present the kick was on the beat this pulse belongs to, against this track's own
/// kick.
///
/// Reaches the pulse and deliberately not the shimmer, which is what carries a break:
/// with no kick the lights are left following their own bands and nothing else.
/// </param>
/// <param name="Size">
/// How big this beat's pulse is allowed to be once it counts: its accent in the bar times
/// how hard the passage is, both 0 to 1. A dimmer applied after the gates, not a third
/// gate beside them - see <see cref="PulseGate"/>. It reaches the pulse and not the
/// shimmer, which carries a passage between the strong beats.
/// </param>
/// <param name="Heard">
/// What is left of a kick heard while no grid was running, 0 to 1, from
/// <see cref="HeardKicks"/>: already gated and sized, and 0 in ordinary playing.
/// </param>
internal readonly record struct Envelope(double Floor, double Ceiling, double Decay, double Loudness, double Strength, double Size, double Heard = 0) {
  /// <summary>
  /// <b>Two gates compose by taking the smaller, not by multiplying.</b>
  ///
  /// <see cref="Loudness"/> and <see cref="Strength"/> both answer one question - should
  /// this beat count for anything - from two directions, so multiplying them charges the
  /// pulse twice for one doubt: sixty frames off the live socket on 2026-09-11 never
  /// reached half the brightness the settings allowed. The smaller of the two keeps both
  /// behaviours whole: a break kills the pulse because the kick gate goes to nothing, a
  /// finished track kills it because the loudness gate does, and ordinary playing gets
  /// the higher of the two readings rather than their product.
  /// </summary>
  private double PulseGate => Math.Min(this.Loudness, this.Strength);

  /// <summary>The beat's pulse at this instant: its fade, whether it counts, and how big it is.</summary>
  private double Pulse => this.Decay * this.PulseGate * this.Size;

  /// <summary>The level the room as a whole is at, which is what a page is shown.</summary>
  internal double Level => this.Above(Math.Max(this.Pulse, this.Heard));

  /// <summary>
  /// The level for one light, given its cut of the beat and its own band's shimmer.
  ///
  /// The larger of the two rather than their sum, because they are claims about the same
  /// light: adding them would push a busy light past the ceiling on the beat, and clamping
  /// that away would flatten exactly the moments worth seeing. The shimmer is gated by
  /// loudness alone, since it is what a passage with no kick in it has left.
  /// </summary>
  /// <param name="share">The light's cut of the beat, 0 where the travelling pulse does not reach it.</param>
  /// <param name="shimmer">The light's own band between beats.</param>
  /// <param name="heardShare">The light's cut of a heard kick, which reaches every light.</param>
  internal double LevelAt(double share, double shimmer, double heardShare) {
    return this.Above(Math.Max(Math.Max(this.Pulse * share, this.Heard * heardShare), shimmer * this.Loudness));
  }

  /// <summary>
  /// A drive turned into a level, which is the one place the floor is applied. Loudness is
  /// already folded into whatever reaches here, because the pulse and the shimmer are
  /// gated differently and this cannot tell them apart.
  /// </summary>
  private double Above(double drive) {
    return this.Floor + ((this.Ceiling - this.Floor) * Math.Clamp(drive, 0, 1));
  }
}
