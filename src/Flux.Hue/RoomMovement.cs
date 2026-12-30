namespace Flux.Hue;

/// <summary>Which way of moving the room is using.</summary>
internal enum MovementShape {
  /// <summary>The beat jumps from one group of lights to the next.</summary>
  Chase,

  /// <summary>A soft spot glides across the room, through a group at a time.</summary>
  Sweep,
}

/// <summary>
/// Chases and sweeps across the room in a full part, by where the lights stand.
///
/// <b>It hands out the beat and does not make one.</b> The pulse keeps its timing, height
/// and fade, and the downbeat reaches every light; a movement only says which lights the
/// beats after it reach, on the grid, with a faint glow so the place can be followed
/// between beats. In a full part it takes over from the pulse's travel over the bar
/// (<see cref="BeatPulse.TakesPulse"/>), and everywhere else it does nothing.
///
/// A light's place is its order along a line through the room, not its coordinate: the
/// Hue app's coordinates are where somebody dragged a bulb, and by order every step of a
/// movement has a light to land on. A room with no spread along any line has no movement.
///
/// How much of it there is follows <see cref="LightSettings.Movement"/>: nothing when off, only
/// sweeps and softer ones when calm.
///
/// Every number here is <b>Flux's own and reasoned</b>; <c>docs/light-engine.md</c> has the
/// reasoning and what has been judged in the room.
/// </summary>
internal sealed class RoomMovement {
  /// <summary>
  /// How far apart two lights have to be along a line to be two places, on a room about
  /// 2 wide. Closer than this they light together: a pair side by side is one spot.
  /// </summary>
  private const double SamePlace = 0.15;

  /// <summary>
  /// How far a room has to reach along a line for anything to move along it: a seventh of
  /// the room. Under that, movement is not seen as movement from the floor.
  /// </summary>
  private const double MinimumSpread = 0.3;

  /// <summary>
  /// What a light the movement is not on keeps of its cut of a beat. A fifth: far enough
  /// under the lit ones to see where the beat is, and still answering it.
  /// </summary>
  private const double RestShare = 0.2;

  /// <summary>The same in a calm room: over half, so the whole room still takes every beat.</summary>
  private const double CalmRestShare = 0.6;

  /// <summary>
  /// The glow where the movement is, as a share of a full pulse, which the pulse's fade
  /// leaves behind. A quarter, so it stays well under every beat.
  /// </summary>
  private const double GlowShare = 0.25;

  /// <summary>The same in a calm room.</summary>
  private const double CalmGlowShare = 0.15;

  /// <summary>
  /// The tempo from which a movement takes two bars instead of one. At 140 BPM a bar is 1.7
  /// seconds and a beat 0.43, and music this fast is mostly felt at half its tempo.
  /// </summary>
  private const double FastBpm = 140;

  /// <summary>
  /// How far the sweep's spot reaches, as a fraction of the line. Wide enough that with
  /// lights at the two ends only, neither drops out while the spot is between them.
  /// </summary>
  private const double SweepWidth = 0.75;

  /// <summary>
  /// The fewest bars a movement stays, so colours that change every bar or every beat do
  /// not change the movement faster than it can be followed.
  /// </summary>
  private const int MinimumBars = 2;

  /// <summary>The most bars a movement stays, for colour changes that are further apart.</summary>
  private const int MaximumBars = 8;

  /// <summary>
  /// How much of a breakdown or a build, without audio, still holds the movement back. Both
  /// ease away and never quite reach nothing, so an exact test would hold it back for good.
  /// </summary>
  private const double HeldBackFrom = 0.01;

  /// <summary>How far into a full part the movement counts as seen, 0 to 1.</summary>
  private const double SeenFrom = 0.05;

  /// <summary>Left to right, back to front, floor to ceiling and the two diagonals of the floor plan.</summary>
  private static readonly LightPosition[] Directions = [
    new LightPosition(1, 0, 0),
    new LightPosition(0, 1, 0),
    new LightPosition(0, 0, 1),
    new LightPosition(Math.Sqrt(0.5), Math.Sqrt(0.5), 0),
    new LightPosition(Math.Sqrt(0.5), -Math.Sqrt(0.5), 0),
  ];

  /// <summary>Where the lights of the room stand, which the lines below were worked out from.</summary>
  private LightPosition[] room = [];

  /// <summary>The lines through the room it spreads along.</summary>
  private Line[] lines = [];

  private int variant;
  private uint picks;
  private int bars;

  /// <summary>Whether the movement has been out of sight since it was picked.</summary>
  private bool unseen;

  /// <summary>How many bars the movement takes to cross the room, and which of them this is.</summary>
  private int crossingBars = 1;
  private int crossingBar;

  private LightMovement busy = LightMovement.Lively;
  private double strength;
  private int position = 1;
  private double beatsIntoBar;
  private int quantum = 1;

  /// <summary>How many movements this room offers, 0 with no spread to move along.</summary>
  internal int Variants => this.lines.Length * this.VariantsPerLine;

  /// <summary>Which of the <see cref="Variants"/> is playing.</summary>
  internal int Variant => this.Variants > 0 ? this.variant % this.Variants : 0;

  internal MovementShape Shape => !this.Calm && this.Variant % 2 == 0 ? MovementShape.Chase : MovementShape.Sweep;

  /// <summary>Chase or sweep, each in either direction, or only the sweep in a calm room.</summary>
  private int VariantsPerLine => this.Calm ? 2 : 4;

  private bool Calm => this.busy == LightMovement.Calm;

  private bool Reversed => (this.Calm ? this.Variant : this.Variant / 2) % 2 == 1;

  /// <summary>Works the lines out again when the lights are not where they were.</summary>
  internal void Resize(ReadOnlySpan<LightPlacement> lights) {
    bool same = lights.Length == this.room.Length;
    for(int index = 0; same && index < lights.Length; index++) {
      same = lights[index].Position == this.room[index];
    }

    if(same) {
      return;
    }

    this.room = new LightPosition[lights.Length];
    for(int index = 0; index < lights.Length; index++) {
      this.room[index] = lights[index].Position;
    }

    this.lines = LinesThrough(this.room);
  }

  /// <summary>
  /// Takes a beat, and on a downbeat picks another movement when it is time: with a colour
  /// change, on coming back into a full part, or after <see cref="MaximumBars"/>.
  ///
  /// Nothing is picked while the movement is out of sight, so the one that comes back
  /// after a breakdown differs from the one last seen before it. The pick is hashed from
  /// the count of picks and the colour roll, as <see cref="Sparkles"/> does, which follows
  /// the engine's seed without moving its colour draws along.
  /// </summary>
  internal void Land(bool downbeat, bool colorChanged, uint colorRoll, double bpm, LightMovement busy) {
    this.busy = busy;

    if(!downbeat) {
      return;
    }

    this.bars++;

    if(this.TryPick(colorChanged, colorRoll) || ++this.crossingBar >= this.crossingBars) {
      this.crossingBar = 0;

      // A lively sweep keeps to its one bar: it glides, and it is the chase's jumping that
      // gets too fast.
      this.crossingBars = bpm >= FastBpm && (this.Calm || this.Shape == MovementShape.Chase) ? 2 : 1;
    }
  }

  /// <summary>Picks another movement when it is time, and answers whether it did.</summary>
  private bool TryPick(bool colorChanged, uint colorRoll) {
    bool due = this.bars >= MaximumBars || (this.bars >= MinimumBars && (colorChanged || this.unseen));
    if(!due || this.strength < SeenFrom || this.Variants == 0) {
      return false;
    }

    uint mixed = (++this.picks * 2654435761u) ^ colorRoll;
    int step = 1 + (int)((mixed >> 16) % (uint)(this.Variants - 1));

    this.variant = (this.Variant + step) % this.Variants;
    this.bars = 0;
    this.unseen = false;

    return true;
  }

  /// <summary>Takes this frame's part of the track and place in the bar.</summary>
  /// <param name="look">This frame's look.</param>
  /// <param name="listening">
  /// Whether there is audio to judge the part by. Without it every beat pulses whole, so
  /// the movement plays unless rekordbox's phrases hold the room back or build.
  /// </param>
  /// <param name="beatPosition">Where in the bar the last beat fell.</param>
  /// <param name="into">How many beats the bar has run, from <see cref="BeatTiming.BeatsIntoBar"/>, or null with no grid.</param>
  /// <param name="beats">Beats to the bar.</param>
  internal void Step(in Look look, bool listening, int beatPosition, double? into, int beats) {
    bool heldBack = look.Ceiling < 1 - HeldBackFrom || look.Build > HeldBackFrom;
    double full = listening ? look.Full : heldBack ? 0 : 1;

    // Two beats or fewer to the bar leave nothing after the downbeat to travel through.
    this.strength = into is null || beats < 3 || this.busy == LightMovement.Off ? 0 : full;
    this.position = beatPosition;
    this.beatsIntoBar = into ?? 0;
    this.quantum = beats;

    if(full < SeenFrom) {
      this.unseen = true;
    }
  }

  /// <summary>A light's cut of the grid's pulse.</summary>
  /// <param name="light">The light's place in the room's array.</param>
  /// <param name="present">Its cut without a movement.</param>
  /// <param name="lit">Its cut where the movement is on it.</param>
  internal double ShareOf(int light, double present, double lit) {
    if(!this.Moving) {
      return present;
    }

    double rest = this.Calm ? CalmRestShare : RestShare;
    double moved = lit * (rest + ((1 - rest) * this.WeightOf(light)));

    return present + ((moved - present) * this.strength);
  }

  /// <summary>The glow the movement leaves on one light.</summary>
  internal double GlowOf(int light) {
    return this.Moving ? (this.Calm ? CalmGlowShare : GlowShare) * this.strength * this.WeightOf(light) : 0;
  }

  /// <summary>The downbeat is left to reach every light alike.</summary>
  private bool Moving => this.strength > 0 && this.position > 1 && this.Variants > 0;

  /// <summary>How much the movement is on a light, 0 to 1.</summary>
  private double WeightOf(int light) {
    Line line = this.lines[this.Variant / this.VariantsPerLine];
    int count = line.Count;
    int place = line.Places[light];

    if(this.Reversed) {
      place = count - 1 - place;
    }

    if(this.Shape == MovementShape.Sweep) {
      // At the first place on beat two and at the last on the last bar's last beat.
      double beats = (this.crossingBar * this.quantum) + this.beatsIntoBar;
      double spot = (beats - 1) / ((this.crossingBars * this.quantum) - 2);

      return BreakFollow.SmoothStep01(1 - (Math.Abs((place / (double)(count - 1)) - spot) / SweepWidth));
    }

    int steps = this.quantum - 1;
    int beat = (this.crossingBar * steps) + Math.Min(this.position - 2, steps - 1);
    int step = beat / this.crossingBars;

    // Fewer places than steps are gone through again rather than leaving a beat with
    // nowhere to go.
    bool on = count < steps ? place == step % count : place * steps / count == step;

    return on ? 1 : 0;
  }

  /// <summary>
  /// Every line the room spreads along. One that orders the room as an earlier one does,
  /// either way round, is left out, so two movements never look the same.
  /// </summary>
  private static Line[] LinesThrough(LightPosition[] room) {
    List<Line> found = [];

    foreach(LightPosition direction in Directions) {
      if(Along(direction, room) is { } line && !found.Any(line.SameOrderAs)) {
        found.Add(line);
      }
    }

    return [.. found];
  }

  private static Line? Along(LightPosition direction, LightPosition[] room) {
    if(room.Length < 2) {
      return null;
    }

    double[] along = [.. room.Select(at => (at.X * direction.X) + (at.Y * direction.Y) + (at.Z * direction.Z))];
    if(along.Max() - along.Min() < MinimumSpread) {
      return null;
    }

    int[] ordered = [.. Enumerable.Range(0, room.Length).OrderBy(index => along[index])];
    int[] places = new int[room.Length];
    double first = along[ordered[0]];
    int place = 0;

    // Measured from the first light of a place, so a row of close lights does not chain
    // into one.
    foreach(int light in ordered) {
      if(along[light] - first >= SamePlace) {
        first = along[light];
        place++;
      }

      places[light] = place;
    }

    return new Line(places, place + 1);
  }

  /// <summary>One line through the room.</summary>
  /// <param name="Places">Each light's place on it, counted from one end.</param>
  /// <param name="Count">How many places there are, two or more.</param>
  private sealed record Line(int[] Places, int Count) {
    internal bool SameOrderAs(Line other) {
      return this.Count == other.Count
        && (this.Places.SequenceEqual(other.Places) || this.Places.Select(place => this.Count - 1 - place).SequenceEqual(other.Places));
    }
  }
}
