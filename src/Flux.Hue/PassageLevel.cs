using Flux.Audio;

namespace Flux.Hue;

/// <summary>
/// Lets the room follow how loud the passage is against the rest of the track: a quiet one is
/// dimmer, and only some of the lights play it while the others keep to a soft glow.
///
/// <b>Fewer lights and not only dimmer ones.</b> A room that only dims looks like somebody
/// riding a slider. One where a few lights carry a quiet passage, and more join as the music
/// grows, looks like the music got bigger.
///
/// <b>Up at once, down slowly.</b> A loud moment is over before a slow answer to it arrives,
/// and a room that drops with every gap between two notes is restless.
///
/// Measured against the track and not as a volume, so one mastered quietly gets a full show.
/// It takes the whole range the room has and scales it, resting level included, which is what
/// keeps a shallow pulse visible in a quiet passage. Every number here is <b>Flux's own</b>;
/// <c>docs/light-engine.md</c> says what they were measured on.
/// </summary>
internal sealed class PassageLevel {
  /// <summary>How far under the track's loudest, in decibels, a passage still gets the whole room.</summary>
  private const double WholeWithinDb = 3;

  /// <summary>How far under it a passage is as quiet as the room goes.</summary>
  private const double QuietFromDb = 12;

  /// <summary>How much of its brightness the room keeps in the quietest passage.</summary>
  private const double QuietBrightness = 0.65;

  /// <summary>What share of the lights plays the quietest passage.</summary>
  private const double QuietLights = 1.0 / 3;

  /// <summary>The fewest lights that play, whatever the share: one light on its own is a lamp and not a room.</summary>
  private const int FewestLights = 2;

  /// <summary>
  /// The lift of a light that is not playing, as a share of a full pulse. Just off the
  /// resting level, which at a full pulse depth is nearly out.
  /// </summary>
  private const double Glow = 0.12;

  /// <summary>
  /// How much such a light still follows the music between the beats, so the wave through a
  /// break passes the whole room and does not skip from one light that plays to the next.
  /// </summary>
  private const double GlowFollow = 0.35;

  /// <summary>How near its target a level counts as there, so a loud passage gets exactly the whole room.</summary>
  private const double Arrived = 0.001;

  /// <summary>How fast the level rises, as a time constant: inside the first beat.</summary>
  private const double RiseSeconds = 0.1;

  /// <summary>
  /// How fast it falls, in decibels a second: about three seconds to a quiet passage. A fixed
  /// rate and not a time constant, since a bare kick has gaps of thirty decibels and more, and
  /// the room must not sag further in one for its being deep. At 60 BPM a gap is worth
  /// <see cref="WholeWithinDb"/>, so a steady kick at any tempo keeps the whole room.
  /// </summary>
  private const double FallDbPerSecond = 3;

  /// <summary>How fast the room goes back to whole once the music is over. Nothing sounds then, so nothing should jump.</summary>
  private const double OverSeconds = 1;

  /// <summary>
  /// How fast the loudest is forgotten, in decibels a second, as slowly as
  /// <see cref="BandDynamics"/> forgets its own: a break stays quiet for its whole length, and
  /// a quieter track gets the whole room back within about a minute.
  /// </summary>
  private const double LoudestFallsDbPerSecond = 0.1;

  /// <summary>How fast a light joins, and how fast it leaves, when others take their turn.</summary>
  private const double JoinSeconds = 0.1;

  /// <inheritdoc cref="JoinSeconds"/>
  private const double LeaveSeconds = 1;

  private readonly LightRow row = new();

  /// <summary>How far each light plays along, 0 to 1.</summary>
  private double[] parts = [];

  /// <summary>How far apart in the row two lights are that join one after the other, so the ones that play are spread.</summary>
  private int stride = 1;

  private int turn;
  private int? generation;
  private double? nowDb;
  private double loudestDb;
  private double silentSeconds;

  /// <summary>How loud the passage is, 0 for the quietest the room answers to and 1 for the track's own loudest.</summary>
  internal double Level { get; private set; } = 1;

  /// <summary>Takes this frame's sound. With none, or once the music has stopped, the room goes back to whole.</summary>
  internal void Listen(SpectrumLevels? heard, double elapsedSeconds) {
    double wanted = heard is { } levels ? this.LevelOf(levels, elapsedSeconds) : this.Forget();

    this.Level = this.nowDb is null
      ? Math.Min(1, this.Level + (elapsedSeconds / OverSeconds))
      : Approach(this.Level, wanted, elapsedSeconds, RiseSeconds, RiseSeconds);
  }

  internal void Resize(ReadOnlySpan<LightPlacement> lights) {
    if(this.row.Resize(lights)) {
      this.parts = [.. Enumerable.Repeat(1.0, lights.Length)];
      this.stride = StrideOf(lights.Length);
    }
  }

  /// <summary>Lets every light play as far as the passage asks for.</summary>
  internal void Step(double elapsedSeconds) {
    int lights = this.row.Count;
    double fewest = Math.Min(lights, Math.Max(FewestLights, lights * QuietLights));
    double playing = fewest + ((lights - fewest) * this.Level);

    for(int light = 0; light < lights; light++) {
      int order = ((this.row.PlaceOf(light) * this.stride) + this.turn) % lights;
      this.parts[light] = Approach(this.parts[light], Math.Clamp(playing - order, 0, 1), elapsedSeconds, JoinSeconds, LeaveSeconds);
    }
  }

  /// <summary>Gives a quiet passage to other lights, so the same few do not carry all of it.</summary>
  internal void TakeTurns() {
    this.turn = (this.turn + FewestLights) % Math.Max(this.row.Count, 1);
  }

  /// <summary>The room's envelope at this level, both ends of it, and never under the dimmest a light may sit.</summary>
  internal Envelope Shape(Envelope envelope, double fullCeiling) {
    double brightness = QuietBrightness + ((1 - QuietBrightness) * this.Level);
    double lowest = Math.Min(envelope.Floor, fullCeiling * BeatPulse.MinimumLitFraction);

    return envelope with { Floor = Math.Max(envelope.Floor * brightness, lowest), Ceiling = Math.Max(envelope.Ceiling * brightness, lowest) };
  }

  /// <summary>A light's cut of the beat, less while it leaves the passage to others.</summary>
  internal double ShareOf(int light, double share) {
    return share * this.parts[light];
  }

  /// <summary>What a light follows between the beats: all of it when it plays, and a glow that follows a little when it does not.</summary>
  internal double LiftOf(int light, double lift) {
    double part = this.parts[light];

    return (lift * part) + (Math.Max(Glow, GlowFollow * lift) * (1 - part));
  }

  private double LevelOf(SpectrumLevels heard, double elapsedSeconds) {
    if(heard.Generation is { } run && run != this.generation) {
      this.generation = run;
      this.Forget();
    }

    // A stop inside a track holds the room where it was; a long one is the track over.
    if(heard.Peak < BandDynamics.SilentBelow) {
      this.silentSeconds += elapsedSeconds;

      return this.silentSeconds < SectionDetector.SilentForSeconds ? this.Level : this.Forget();
    }

    this.silentSeconds = 0;
    double db = BandDynamics.DecibelsOf(heard.Peak);
    double held = Math.Max(db, (this.nowDb ?? db) - (FallDbPerSecond * elapsedSeconds));
    this.nowDb = held;
    this.loudestDb = Math.Max(held, this.loudestDb - (LoudestFallsDbPerSecond * elapsedSeconds));

    return BreakFollow.SmoothStep01((QuietFromDb - (this.loudestDb - held)) / (QuietFromDb - WholeWithinDb));
  }

  /// <summary>Forgets the track, and answers the level of a room that has none to go by.</summary>
  private double Forget() {
    this.nowDb = null;
    this.loudestDb = 0;

    return 1;
  }

  /// <summary>About six tenths of the row, with no divisor in common with it, so every light has a place of its own.</summary>
  private static int StrideOf(int lights) {
    int stride = Math.Max(1, (int)Math.Round(lights * 0.618));
    while(Divisor(stride, lights) > 1) {
      stride--;
    }

    return stride;
  }

  private static int Divisor(int one, int other) {
    return other == 0 ? one : Divisor(other, one % other);
  }

  private static double Approach(double from, double to, double elapsedSeconds, double upSeconds, double downSeconds) {
    double next = from + ((to - from) * (1 - Math.Exp(-elapsedSeconds / (to > from ? upSeconds : downSeconds))));

    return Math.Abs(to - next) < Arrived ? to : next;
  }
}
