namespace Flux.Hue;

/// <summary>
/// What a hi-hat looks like in the room: one light flicking up, briefly, rather than a
/// lift across part of the room.
///
/// A single light flicking up is read as a sparkle, and several together as another
/// beat, so a hat gets one light. Added when Flux first measured a band that holds hats
/// (2026-11-12). Every number here is <b>Flux's own and reasoned rather than listened
/// to</b>, and the first thing to move if hats look too loud or go unseen.
/// </summary>
internal sealed class Sparkles {
  /// <summary>
  /// How bright a hi-hat's sparkle gets, as a share of a full pulse.
  ///
  /// Three quarters: under the downbeat's whole pulse so the beat stays the biggest
  /// thing in the room, and over the shimmer's share so a sparkle shows on a light whose
  /// band is busy anyway.
  /// </summary>
  private const double SparkleHeight = 0.75;

  /// <summary>
  /// How long a sparkle holds its peak, and how long it lasts in all, in milliseconds.
  ///
  /// One bridge frame of hold and a fall over three more, a hundred and sixty in all.
  /// The bridge forwards about twenty-five updates a second, so anything under eighty
  /// may never reach a bulb, and a sparkle much longer than this overlaps the next hat
  /// in a sixteenth pattern and stops reading as separate hits.
  /// </summary>
  private const double SparkleHoldMs = 40;

  /// <inheritdoc cref="SparkleHoldMs"/>
  private const double SparkleMs = 160;

  /// <summary>
  /// How many sparkles may be lit at once: two, so a hat landing while the last one
  /// fades starts on another light rather than cutting the first one off.
  /// </summary>
  private const int SparkleSlots = 2;

  /// <summary>
  /// The least time between two sparkles in a calm room, in milliseconds. Half a second, about
  /// one a beat in house: in fast music the hats come six a second, and a light flicking up for
  /// each of them is most of what makes a room restless.
  /// </summary>
  private const double CalmGapMs = 500;

  /// <summary>The same while the snare has lights of its own: half as many, since it is the accent then.</summary>
  private const double CalmGapWithSnareMs = 1000;

  /// <summary>
  /// How much of its ceiling the room has to have for a hat to show. Under it the room is held
  /// back in a breakdown, where a flick of light is the one thing moving; near the top of a
  /// buildup the room opens and the hats come back with it.
  /// </summary>
  private const double ShownFromCeiling = 0.9;

  /// <summary>Which light each sparkle is on, by its place in the room's array, or -1 for an empty slot.</summary>
  private readonly int[] sparkleLight = [.. Enumerable.Repeat(-1, SparkleSlots)];

  /// <summary>When each sparkle started, on the frame clock.</summary>
  private readonly double[] sparkleStartedMicros = new double[SparkleSlots];

  /// <summary>How many sparkles have started, which picks the next light and the slot it goes in.</summary>
  private uint sparkles;

  /// <summary>When the last one started, on the frame clock.</summary>
  private double lastMicros = double.NegativeInfinity;

  /// <summary>
  /// Starts a sparkle for a hat hit on one light, never the one the other sparkle is on.
  ///
  /// The light is chosen by hashing the count of sparkles with the colour roll rather
  /// than drawn from the engine's random, so the seeded colours the tests assert are not
  /// moved along by hats, and the pattern still changes with every colour change. Any
  /// light, not only the ones listening to the top: hats are all over a mix, and a
  /// sparkle that only ever landed on the outer ring would be a second shimmer there.
  /// </summary>
  /// <param name="now">The instant being rendered.</param>
  /// <param name="lights">How many lights there are.</param>
  /// <param name="colorRoll">The roll of the last colour change.</param>
  /// <param name="busy">How busy the room may be, which thins the sparkles out when calm.</param>
  /// <param name="ceiling">How much of its ceiling the room has, from <see cref="Look.Ceiling"/>.</param>
  /// <param name="snare">Whether the snare has lights of its own now.</param>
  internal void Start(double now, int lights, uint colorRoll, LightMovement busy, double ceiling, bool snare) {
    double gapMs = busy != LightMovement.Calm ? 0 : snare ? CalmGapWithSnareMs : CalmGapMs;
    if(lights <= 0 || ceiling < ShownFromCeiling || now - this.lastMicros < gapMs * LightClock.MicrosPerMilli) {
      return;
    }

    this.lastMicros = now;

    uint mixed = ((this.sparkles + 1) * 2654435761u) ^ colorRoll;
    int light = (int)((mixed >> 16) % (uint)lights);
    int slot = (int)(this.sparkles % SparkleSlots);
    int other = this.sparkleLight[(slot + 1) % SparkleSlots];

    if(lights > 1 && light == other) {
      light = (light + 1) % lights;
    }

    this.sparkleLight[slot] = light;
    this.sparkleStartedMicros[slot] = now;
    this.sparkles++;
  }

  /// <summary>How far the sparkles lift one light at this instant, 0 to <see cref="SparkleHeight"/>.</summary>
  internal double LiftOf(int light, double now) {
    double lift = 0;

    for(int slot = 0; slot < SparkleSlots; slot++) {
      if(this.sparkleLight[slot] != light) {
        continue;
      }

      double ageMs = (now - this.sparkleStartedMicros[slot]) / LightClock.MicrosPerMilli;
      double left = ageMs < 0 || ageMs >= SparkleMs
        ? 0
        : ageMs <= SparkleHoldMs ? 1 : 1 - ((ageMs - SparkleHoldMs) / (SparkleMs - SparkleHoldMs));

      lift = Math.Max(lift, left * SparkleHeight);
    }

    return lift;
  }
}
