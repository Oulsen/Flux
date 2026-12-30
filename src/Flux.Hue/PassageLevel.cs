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
  private const double WholeWithinDb = 1;

  /// <summary>How far under it a passage is as quiet as the room goes.</summary>
  private const double QuietFromDb = 9;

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

  /// <summary>
  /// How fast the room and its lights open, as a time constant: most of the way before the
  /// peak of the first beat is over, see <see cref="BeatPulse"/>'s hold.
  /// </summary>
  private const double RiseSeconds = 0.05;

  /// <summary>
  /// How fast it falls, in decibels a second: about three seconds to a quiet passage. A fixed
  /// rate and not a time constant, since a bare kick has gaps of thirty decibels and more, and
  /// the room must not sag further in one for its being deep. A gap at 120 BPM is worth a
  /// decibel and a half.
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

  /// <summary>
  /// How long a passage has to stay louder than the track was before it is what the track is
  /// measured against. A bang or a voice over the music is over by then, and would otherwise
  /// make everything after it quiet for a minute. The level it is judged by has fallen most of
  /// the way back in that time, at <see cref="FallDbPerSecond"/>.
  /// </summary>
  private const double LouderForSeconds = 4;

  /// <summary>How fast a light leaves the passage to others.</summary>
  private const double LeaveSeconds = 1;

  /// <summary>The fewest bars the same lights play a quiet passage, however often the colour changes: it is the calm part.</summary>
  private const int TurnBars = 4;

  private readonly LightRow row = new();

  /// <summary>How far each light plays along, 0 to 1.</summary>
  private double[] parts = [];

  /// <summary>By a light's place in the row, how many play before it does.</summary>
  private int[] order = [];

  private int fewest;
  private int turn;
  private int bars;
  private int? generation;
  private double? nowDb;

  /// <summary>What the passage is measured against, or minus infinity until a level has held long enough, which leaves the room whole.</summary>
  private double loudestDb = double.NegativeInfinity;

  private double silentSeconds;

  /// <summary>How long it has been louder than the loudest, and the least it was in that time.</summary>
  private double louderSeconds;
  private double louderDb;

  /// <summary>The level the lights open to, which the room's own eases to.</summary>
  private double target = 1;

  /// <summary>How loud the passage is, 0 for the quietest the room answers to and 1 for the track's own loudest.</summary>
  internal double Level { get; private set; } = 1;

  /// <summary>Takes this frame's sound. With none, or once the music has stopped, the room goes back to whole.</summary>
  /// <param name="heard">The band levels, or null with no audio.</param>
  /// <param name="known">Whether this is a moment known to be a loud one, which does not wait to be heard.</param>
  /// <param name="elapsedSeconds">The time since the previous frame.</param>
  internal void Listen(SpectrumLevels? heard, bool known, double elapsedSeconds) {
    double wanted = heard is { } levels ? this.LevelOf(levels, elapsedSeconds) : this.Forget();

    if(known) {
      this.Level = this.target = 1;
      Array.Fill(this.parts, 1);
    } else if(this.nowDb is null) {
      this.Level = this.target = Math.Min(1, this.Level + (elapsedSeconds / OverSeconds));
    } else {
      this.target = wanted;
      this.Level = Approach(this.Level, wanted, elapsedSeconds, RiseSeconds);
    }
  }

  internal void Resize(ReadOnlySpan<LightPlacement> lights) {
    if(this.row.Resize(lights)) {
      this.parts = [.. Enumerable.Repeat(1.0, lights.Length)];
      this.fewest = Math.Min(lights.Length, Math.Max(FewestLights, (int)Math.Round(lights.Length * QuietLights)));
      this.order = OrderOf(lights.Length, this.fewest);
    }
  }

  /// <summary>
  /// Lets every light play as far as the passage asks for. From where the level is going and
  /// not from where it is: easing one after the other would open the last lights when the beat
  /// they open for is spent.
  /// </summary>
  internal void Step(double elapsedSeconds) {
    int lights = this.row.Count;
    double playing = this.fewest + ((lights - this.fewest) * this.target);

    for(int light = 0; light < lights; light++) {
      double part = Math.Clamp(playing - this.order[(this.row.PlaceOf(light) + this.turn) % lights], 0, 1);
      this.parts[light] = Approach(this.parts[light], part, elapsedSeconds, part > this.parts[light] ? RiseSeconds : LeaveSeconds);
    }
  }

  /// <summary>Takes a beat. A new colour on a downbeat gives a quiet passage to other lights, so the same few do not carry all of it.</summary>
  internal void Land(bool downbeat, bool colorChanged) {
    if(!downbeat) {
      return;
    }

    this.bars++;

    if(colorChanged && this.bars >= TurnBars && this.row.Count > 0) {
      this.bars = 0;
      this.turn = (this.turn + 1) % this.row.Count;
    }
  }

  /// <summary>
  /// The room's envelope at this level, both ends of it, and never under the dimmest a light
  /// may sit. One with nothing between its ends is a steady colour, which somebody asked for
  /// by switching the pulse off, and stays one.
  /// </summary>
  /// <param name="envelope">The envelope as the section shaped it.</param>
  /// <param name="whole">The same before the section did.</param>
  internal Envelope Shape(Envelope envelope, Envelope whole) {
    if(whole.Floor >= whole.Ceiling) {
      return envelope;
    }

    double brightness = QuietBrightness + ((1 - QuietBrightness) * this.Level);
    double lowest = Math.Min(envelope.Floor, whole.Ceiling * BeatPulse.MinimumLitFraction);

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
    this.loudestDb -= LoudestFallsDbPerSecond * elapsedSeconds;
    double held = Math.Max(db, (this.nowDb ?? db) - (FallDbPerSecond * elapsedSeconds));
    this.nowDb = held;
    this.LearnLoudest(held, elapsedSeconds);

    return BreakFollow.SmoothStep01((QuietFromDb - (this.loudestDb - held)) / (QuietFromDb - WholeWithinDb));
  }

  private void LearnLoudest(double held, double elapsedSeconds) {
    if(held <= this.loudestDb) {
      this.louderSeconds = 0;
      return;
    }

    this.louderDb = this.louderSeconds > 0 ? Math.Min(this.louderDb, held) : held;
    this.louderSeconds += elapsedSeconds;

    if(this.louderSeconds >= LouderForSeconds) {
      this.loudestDb = this.louderDb;
      this.louderSeconds = 0;
    }
  }

  /// <summary>Forgets the track, and answers the level of a room that has none to go by.</summary>
  private double Forget() {
    this.nowDb = null;
    this.loudestDb = double.NegativeInfinity;
    this.louderSeconds = 0;

    return 1;
  }

  /// <summary>
  /// The order lights join in, by place: the fewest evenly over the row, then each next one as
  /// far as it can be from those that play. Measured round the row, so it holds wherever the
  /// turn starts.
  /// </summary>
  private static int[] OrderOf(int lights, int fewest) {
    List<int> joined = [.. Enumerable.Range(0, fewest).Select(index => index * lights / fewest)];
    while(joined.Count < lights) {
      joined.Add(Enumerable.Range(0, lights).Except(joined).MaxBy(place => joined.Min(other => Apart(place, other, lights))));
    }

    int[] order = new int[lights];
    for(int index = 0; index < lights; index++) {
      order[joined[index]] = index;
    }

    return order;
  }

  private static int Apart(int one, int other, int lights) {
    int apart = Math.Abs(one - other);

    return Math.Min(apart, lights - apart);
  }

  private static double Approach(double from, double to, double elapsedSeconds, double seconds) {
    double next = from + ((to - from) * (1 - Math.Exp(-elapsedSeconds / seconds)));

    return Math.Abs(to - next) < Arrived ? to : next;
  }
}
