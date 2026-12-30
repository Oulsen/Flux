namespace Flux.Hue;

/// <summary>
/// Gives the snare lights of its own in a full part: about one in three hold back on the kick
/// and light up where <see cref="SnareBeats"/> expects the snare.
///
/// <b>A few lights, and they give something up for it.</b> An accent on top of the kick in
/// every light is only more light. Lights that skip a beat and then answer the next one are
/// seen as a second voice, and the room as a whole gets no busier. They take turns, so no
/// light is left out of the beat for long, and the downbeat still reaches every light.
///
/// How strongly follows <see cref="LightSettings.Movement"/>, and off has none. Every number
/// here is <b>Flux's own and reasoned rather than listened to</b>.
/// </summary>
internal sealed class SnareAccents {
  /// <summary>One light in this many has the snare. It is also the fewest lights a room needs: with two, half the room would skip the kick.</summary>
  private const int OneIn = 3;

  /// <summary>How many bars the same lights keep it: a phrase's half, long enough to be seen as theirs.</summary>
  private const int TurnBars = 4;

  /// <summary>How bright the snare is, as a share of a full pulse. Whole, over the part the other lights get of a beat that is not the downbeat.</summary>
  private const double Height = 1;

  /// <summary>The same in a calm room.</summary>
  private const double CalmHeight = 0.85;

  /// <summary>What the snare's lights keep of the beats between: a fifth, as the lights a chase is not on.</summary>
  private const double KickShare = 0.2;

  /// <summary>The same in a calm room.</summary>
  private const double CalmKickShare = 0.5;

  /// <summary>How long the accents take to come and go, in seconds, as a full part does.</summary>
  private const double EaseSeconds = 1;

  /// <summary>Where each light stands across the room, left to right, which the ranks were worked out from.</summary>
  private double[] across = [];

  /// <summary>Each light's place in the row, so the lights that have a turn together are spread over the room.</summary>
  private int[] rank = [];

  private double strength;
  private bool calm;
  private int bars;
  private int turn;

  /// <summary>
  /// Whether the last beat is one the snare's lights leave to the others. Not once the snare is
  /// no longer expected: with nothing to answer, they would only be missing from the beat.
  /// </summary>
  private bool between;

  private double? snareMicros;

  /// <summary>Whether the snare has lights of its own now, for whatever makes room for it.</summary>
  internal bool Playing => this.strength > 0.5;

  /// <summary>Works out the row again when the lights are not where they were.</summary>
  internal void Resize(ReadOnlySpan<LightPlacement> lights) {
    bool same = lights.Length == this.across.Length;
    for(int index = 0; same && index < lights.Length; index++) {
      same = lights[index].Position.X.Equals(this.across[index]);
    }

    if(same) {
      return;
    }

    this.across = new double[lights.Length];
    this.rank = new int[lights.Length];
    for(int index = 0; index < lights.Length; index++) {
      this.across[index] = lights[index].Position.X;
    }

    int place = 0;
    foreach(int light in Enumerable.Range(0, lights.Length).OrderBy(index => this.across[index])) {
      this.rank[light] = place++;
    }
  }

  /// <summary>Takes a beat, and on a downbeat passes the turn on when it is time.</summary>
  internal void Land(double beatMicros, bool downbeat, bool steady, bool onSnare) {
    this.between = steady && !downbeat && !onSnare;

    if(onSnare) {
      this.snareMicros = beatMicros;
    }

    if(downbeat && ++this.bars >= TurnBars) {
      this.bars = 0;
      this.turn = (this.turn + 1) % OneIn;
    }
  }

  /// <summary>Takes this frame's part of the track.</summary>
  internal void Step(in Look look, bool steady, LightMovement busy, double elapsedSeconds) {
    double wanted = steady && busy != LightMovement.Off && this.rank.Length >= OneIn ? look.Full : 0;

    this.calm = busy == LightMovement.Calm;
    this.strength += (wanted - this.strength) * (1 - Math.Exp(-elapsedSeconds / EaseSeconds));
  }

  /// <summary>A light's cut of the beat: less of one between the snares, for the lights that have the snare.</summary>
  internal double ShareOf(int light, double share) {
    if(!this.between || !this.HasTurn(light)) {
      return share;
    }

    return share * (1 - (this.strength * (1 - (this.calm ? CalmKickShare : KickShare))));
  }

  /// <summary>How far the last snare still lifts a light, 0 to 1. It fades as a beat does.</summary>
  internal double LiftOf(int light, double now, int pulseMs) {
    if(pulseMs <= 0 || this.snareMicros is not { } started || !this.HasTurn(light)) {
      return 0;
    }

    return this.strength * (this.calm ? CalmHeight : Height) * BeatPulse.DecayOf(now - started, pulseMs);
  }

  private bool HasTurn(int light) {
    return this.rank[light] % OneIn == this.turn;
  }
}
