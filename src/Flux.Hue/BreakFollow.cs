using Flux.Audio;

namespace Flux.Hue;

/// <summary>
/// What a break looks like: with the kick gone, lights that rise and fall with the voice
/// and the instruments, and a soft bright spot sweeping the room once a bar.
///
/// Every number here is <b>Flux's own and reasoned rather than listened to</b>, found on
/// 2026-11-12 by watching breaks. With the pulse gated off, what was left was the
/// transient measure alone, read fresh every frame, and over vocals and synths that
/// answer jumps about from frame to frame. A follow tried on 2026-09-30 for every passage
/// was rejected because the lights went still, so this one is only for passages without a
/// kick, and the transient lift stays on top. The numbers are the first things to move
/// when a break looks wrong.
/// </summary>
internal sealed class BreakFollow {
  /// <summary>
  /// How far a light follows its own band's level once the kick has gone, as a share of
  /// a full pulse.
  ///
  /// As the kick goes, each light follows its band's level against its own recent
  /// loudest (the same measure that decides which lights lead a beat), and as the kick
  /// comes back the beat takes over again. It follows the mids and the top only, spread
  /// across the whole room - the inner lights the mids, the outer ones the top - because
  /// that is where voices and instruments are, and a break's low end is usually a held
  /// bass that would sit at its own peak and hold the middle of the room up without
  /// moving.
  /// </summary>
  private const double ContourShare = 0.6;

  /// <summary>
  /// How much of <see cref="ContourShare"/> the whole room takes from the music's swell
  /// alone, with the wave on top of it.
  ///
  /// A recorded break whose voice and pads moved only a few decibels left every light
  /// near one level, and the room looked stale, so the swell lifts the whole room
  /// underneath the wave and brightens the spot as the music grows. Half, so the room is
  /// never dark around the spot and the spot always shows.
  /// </summary>
  private const double SwellBase = 0.5;

  /// <summary>
  /// How wide the break wave's bright spot is, as a fraction of the room from centre to
  /// edge: about a third, so three or four lights of nine share it and it reads as one
  /// spot moving rather than a single light blinking.
  /// </summary>
  private const double WaveWidth = 0.35;

  /// <summary>
  /// How fast the lift between beats rises and falls, as time constants in seconds.
  ///
  /// Fast up and slow down, so a light answers a note at once and lets it go over about
  /// a third of a second: a swell rather than a flicker. Applied to the transient lift as
  /// well as the follow, because the transient read raw was half of what looked random.
  /// </summary>
  private const double LiftAttackSeconds = 0.06;

  /// <inheritdoc cref="LiftAttackSeconds"/>
  private const double LiftReleaseSeconds = 0.35;

  /// <summary>
  /// How long the kick takes to be counted as gone or back for the follow, as a time
  /// constant in seconds. A second, so the gap between two kicks never reads as a break,
  /// and a break is answered within its first bar.
  /// </summary>
  private const double KickFlowSeconds = 1.0;

  /// <summary>
  /// Each light's lift between beats, smoothed - see <see cref="LiftAttackSeconds"/>.
  /// Resized only when the room's light count changes, which is when a stream opens.
  /// </summary>
  private double[] lifts = [];

  /// <summary>The kick's presence smoothed over <see cref="KickFlowSeconds"/>, 1 while it plays and 0 through a break.</summary>
  private double kickFlow = 1;

  /// <summary>Sizes the lifts for a room of this many lights.</summary>
  internal void Resize(int lights) {
    if(this.lifts.Length != lights) {
      this.lifts = new double[lights];
    }
  }

  /// <summary>
  /// Follows the kick's presence for this frame. One with nothing to listen to, which
  /// leaves the follow off: with no audio there is no band to follow.
  /// </summary>
  internal void Track(double kickPresence, double elapsedSeconds) {
    this.kickFlow += (kickPresence - this.kickFlow) * (1 - Math.Exp(-elapsedSeconds / KickFlowSeconds));
  }

  /// <summary>
  /// How far a light follows the music, 0 when the kick is playing or there is no swell.
  ///
  /// The upper half of the axis spread over the whole room: without a kick, the low end
  /// is a held bass at its own peak, which held the inner lights up and still.
  /// </summary>
  /// <param name="swell">What the music is doing over seconds, or null with nothing to hear.</param>
  /// <param name="at">Where the light listens, 0 to 1.</param>
  /// <param name="travel">Where the light sits on the pulse's axis, which the wave sweeps along.</param>
  /// <param name="wavePosition">Where the wave's spot is, or null with no grid.</param>
  internal double FollowOf(SpectrumLevels? swell, double at, double travel, double? wavePosition) {
    if(swell is not { } levels) {
      return 0;
    }

    double music = Math.Clamp(levels.At(0.5 + (at / 2)), 0, 1);
    double wave = wavePosition is { } spot ? SpotAt(travel, spot) : 0;

    return ContourShare * (1 - this.kickFlow) * Math.Max(SwellBase * music, wave * (0.5 + (0.5 * music)));
  }

  /// <summary>How much of the wave's spot falls on a light at this place on the axis.</summary>
  internal static double SpotAt(double travel, double spot) {
    return SmoothStep01(1 - (Math.Abs(travel - spot) / WaveWidth));
  }

  /// <summary>Smooths one light's target lift and returns where it has got to.</summary>
  internal double Smooth(int light, double target, double elapsedSeconds) {
    double seconds = target > this.lifts[light] ? LiftAttackSeconds : LiftReleaseSeconds;
    this.lifts[light] += (target - this.lifts[light]) * (1 - Math.Exp(-elapsedSeconds / seconds));

    return this.lifts[light];
  }

  /// <summary>
  /// Where the break wave's spot is, 0 at the centre of the room and 1 at its edge, or
  /// null with no beat grid to time it by.
  ///
  /// Out over the first half of the bar and back over the second, from where the grid
  /// says the bar is, so the room breathes once a bar and stays on the music through a
  /// break the kick has left. Out and back rather than round and round, because the axis
  /// runs from the centre of the room to its edge and has no end that meets the other.
  /// Null once the grid has gone stale, on the strobe's rule.
  /// </summary>
  /// <param name="timing">The beat grid as last heard from.</param>
  /// <param name="now">The instant being rendered.</param>
  /// <param name="quantum">Beats to the bar.</param>
  /// <param name="cycles">How many times a bar the spot goes out and back.</param>
  internal static double? WavePosition(BeatTiming timing, double now, int quantum, int cycles = 1) {
    if(BarPhase(timing, now, quantum) is not { } bar) {
      return null;
    }

    double cycle = (bar * cycles) % 1.0;

    return 1 - Math.Abs((2 * cycle) - 1);
  }

  /// <summary>How far through the bar the grid is, 0 to 1, or null with no grid or a stale one.</summary>
  internal static double? BarPhase(BeatTiming timing, double now, int quantum) {
    if(timing.LastBeatMicros is not { } beat || timing.PeriodMicros is not { } period || period <= 0) {
      return null;
    }

    double since = now - beat;
    if(since < 0 || since > period * StrobeFlash.StrobeStaleBeats) {
      return null;
    }

    int beats = Math.Max(quantum, 1);

    return ((timing.Position - 1 + (since / period)) / beats) % 1.0;
  }

  /// <summary>A ramp from 0 to 1 that leaves and arrives flat, for any value.</summary>
  internal static double SmoothStep01(double value) {
    double x = Math.Clamp(value, 0, 1);

    return x * x * (3 - (2 * x));
  }
}
