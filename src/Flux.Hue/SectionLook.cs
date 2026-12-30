using Flux.Audio;
using Flux.Beat;

namespace Flux.Hue;

/// <summary>What the section of the track asks of one frame.</summary>
/// <param name="Ceiling">How much of the room's own ceiling it may use, 1 outside a breakdown.</param>
/// <param name="Build">How far a buildup has grown, 0 to 1.</param>
/// <param name="Full">How far the track is in a full part, 0 to 1, which is how hard the beats after the first hit.</param>
/// <param name="Hit">The lift of a whole-room hit on a phrase's downbeat, 0 when there is none.</param>
/// <param name="WaveCycles">How many times a bar the build's wave goes out and back.</param>
internal readonly record struct Look(double Ceiling, double Build, double Full, double Hit, int WaveCycles);

/// <summary>
/// How the part of the track playing changes the room: held back in a breakdown, growing
/// through a buildup, let go when the kick returns, and hitting harder in a full part.
///
/// <b>Two things can say which part it is, and the one that knows ahead wins.</b>
/// rekordbox's phrases name the sections before they play, so a build ends exactly on the
/// next phrase and the downbeat after it can be hit. From the audio
/// (<see cref="SectionDetector"/>) everything is known late, so nothing is flashed there:
/// the room is only let go, and the first beats of the returned kick do the hitting.
///
/// With no audio and no phrases every answer is the neutral one. Every number here is
/// <b>Flux's own</b>, reasoned from recordings and judged in the room as a whole and not
/// one by one, except for the phrases, which were only tried on made-up ones;
/// <c>docs/light-engine.md</c> says what a step either way would be.
/// </summary>
internal sealed class SectionLook {
  /// <summary>
  /// How much of its ceiling the room keeps in a breakdown. The resting level is left as
  /// it is, so what narrows is the range above it and the room is never darker for this.
  /// </summary>
  private const double HeldCeiling = 0.55;

  /// <summary>
  /// How much a whole build gives: this much of the held ceiling back, and this much of a
  /// full pulse as lift under the beat.
  /// </summary>
  private const double BuildStrength = 0.85;

  /// <summary>How much of a build's lift every light takes; the wave carries the rest.</summary>
  private const double BuildBase = 0.35;

  /// <summary>Where the build's wave goes to twice a bar, and to every beat.</summary>
  private const double WaveTwiceFrom = 0.35;

  /// <inheritdoc cref="WaveTwiceFrom"/>
  private const double WaveEveryBeatFrom = 0.7;

  /// <summary>
  /// How far a full part moves the beats after the first toward the downbeat: this share of
  /// the way for their accent, for a light's own band, and for the lights the travelling
  /// pulse does not reach. The downbeat stays the strongest at any value under one.
  /// </summary>
  private const double FullPartDrive = 0.5;

  /// <summary>
  /// The passage energy, as <see cref="BandDynamics"/> measures it, where a part starts to
  /// count as full, and where it wholly does.
  /// </summary>
  private const double FullFromIntensity = 0.7;

  /// <inheritdoc cref="FullFromIntensity"/>
  private const double FullWholeIntensity = 0.95;

  /// <summary>
  /// How fast the room is held back, as a time constant: about four seconds to get there.
  /// Also how it closes again after a kick that did not stay, and opens when a breakdown
  /// ends with no kick, so neither is a jump.
  /// </summary>
  private const double HoldSeconds = 1.5;

  /// <summary>How fast the room is let go when the kick is back: a tenth of a second, inside the first beat.</summary>
  private const double ReleaseSeconds = 0.1;

  /// <summary>How fast a build follows what drives it, and how fast it goes when that stops.</summary>
  private const double BuildSeconds = 1.0;

  /// <summary>How fast the full-part drive comes and goes: about two beats, so it never flickers between kicks.</summary>
  private const double FullSeconds = 1.0;

  /// <summary>How long a phrase's whole-room hit takes to fade.</summary>
  private const double HitSeconds = 0.6;

  private readonly SectionDetector detector = new();

  private double held;
  private double build;
  private double full;
  private double barPhase = 1;
  private int waveCycles = 1;

  /// <summary>What the last <see cref="Step"/> heard, whatever the phrases said.</summary>
  internal SectionReading Heard { get; private set; }

  /// <summary>Takes this frame's sound and phrases and answers how the room should look.</summary>
  /// <param name="heard">The band levels, or null with no audio.</param>
  /// <param name="sound">What <see cref="BandDynamics"/> made of them, or null with nothing playing.</param>
  /// <param name="phrases">The phrases of the track playing, or null.</param>
  /// <param name="now">The instant being rendered.</param>
  /// <param name="elapsedSeconds">The time since the previous frame.</param>
  /// <param name="barPhase">How far through the bar the grid is, 0 to 1, or null with no grid.</param>
  /// <param name="quantum">Beats to the bar.</param>
  internal Look Step(SpectrumLevels? heard, RoomSound? sound, PhraseMap? phrases, double now, double elapsedSeconds, double? barPhase, int quantum) {
    // Fed whatever decides the look, so it knows the track when the phrases go.
    SectionReading heardSection = this.detector.Observe(heard, elapsedSeconds, sound?.KickPresence);
    if(heard is null) {
      // No device at all, which is not a silence inside a track.
      this.detector.Forget();
    }

    this.Heard = heardSection;

    Part part = PartFromPhrases(phrases, now) ?? PartFromAudio(heardSection, sound);
    bool breakdown = part.Held > 0;

    this.held = Approach(this.held, part.Held, elapsedSeconds, part.Held < this.held && part.LetGo ? ReleaseSeconds : HoldSeconds);
    this.build = Approach(this.build, part.Build, elapsedSeconds, part.LetGo && !breakdown ? ReleaseSeconds : BuildSeconds);
    this.full = Approach(this.full, FullOf(sound, heardSection.KickPlaying, breakdown || part.Build > 0), elapsedSeconds, FullSeconds);
    this.LatchWave(barPhase, quantum);

    double ceiling = 1 - (this.held * (1 - HeldCeiling) * (1 - (this.build * BuildStrength)));

    return new Look(ceiling, this.build, this.full, part.Hit, this.waveCycles);
  }

  /// <summary>The room's envelope under this look: the ceiling lowered, the resting level left alone.</summary>
  internal static Envelope Shape(Envelope envelope, in Look look) {
    double ceiling = envelope.Ceiling * look.Ceiling;

    return envelope with { Ceiling = ceiling, Floor = Math.Min(envelope.Floor, ceiling) };
  }

  /// <summary>A light's cut of the beat: in a full part, more of its own and some of the travelling pulse.</summary>
  internal static double ShareOf(bool takesPulse, double bandShare, in Look look) {
    double drive = FullPartDrive * look.Full;
    double share = bandShare + (drive * (1 - bandShare));

    return takesPulse ? share : drive * share;
  }

  /// <summary>How far the beat's accent closes on the downbeat's, 0 outside a full part.</summary>
  internal static double AccentDrive(in Look look) {
    return FullPartDrive * look.Full;
  }

  /// <summary>The lift a build or a hit puts under one light.</summary>
  /// <param name="look">This frame's look.</param>
  /// <param name="at">
  /// Where the light sits from the centre of the room, 0, to its edge, 1. Not the travel of
  /// the pulse, which turns round where the colour changes: the lift is not smoothed, so
  /// the bright spot would jump from the centre to the edge.
  /// </param>
  /// <param name="wavePosition">Where the build's wave is, or null with no grid.</param>
  internal static double LiftOf(in Look look, double at, double? wavePosition) {
    double wave = wavePosition is { } spot ? BreakFollow.SpotAt(at, spot) : 0;

    return Math.Max(look.Hit, BuildStrength * look.Build * (BuildBase + ((1 - BuildBase) * wave)));
  }

  /// <summary>
  /// The wave changes speed only where a bar starts: the spot is at the centre there at any
  /// speed, so it never jumps.
  /// </summary>
  private void LatchWave(double? barPhase, int quantum) {
    if(barPhase is not { } phase) {
      return;
    }

    // More than half a bar back is the next bar; less is a beat that came a moment late.
    if(this.barPhase - phase > 0.5) {
      this.waveCycles = this.build >= WaveEveryBeatFrom ? Math.Max(quantum, 1)
        : this.build >= WaveTwiceFrom ? 2
        : 1;
    }

    this.barPhase = phase;
  }

  private static double FullOf(RoomSound? sound, bool kickPlaying, bool heldBack) {
    if(heldBack || !kickPlaying || sound is not { } heard) {
      return 0;
    }

    return Math.Clamp((heard.Intensity - FullFromIntensity) / (FullWholeIntensity - FullFromIntensity), 0, 1);
  }

  private static Part PartFromAudio(SectionReading reading, RoomSound? sound) {
    if(reading.Section != TrackSection.Breakdown) {
      // Let go at once only with a kick to show for it; otherwise the room opens slowly.
      return new Part(0, 0, sound is null || sound.Value.KickPresence >= SectionDetector.KickAwayBelow, 0);
    }

    return reading.KickBack ? new Part(0, 0, true, 0) : new Part(1, reading.Build, false, 0);
  }

  /// <summary>
  /// The part the phrases name, or null when they say nothing about sections.
  ///
  /// Only rekordbox's high mood has the two kinds read here: "Down" is held back and an
  /// "Up", or several in a row, leading into a chorus builds. The other moods name verses
  /// and bridges, which say nothing about how loud they are, so a track labelled that way
  /// is left to the audio.
  /// </summary>
  private static Part? PartFromPhrases(PhraseMap? map, double now) {
    if(map is null || !map.Phrases.Any(mark => mark.Kind is PhraseKind.Down or PhraseKind.Up) || map.At(now) is not { } playing) {
      return null;
    }

    int at = 0;
    while(map.Phrases[at].StartMicros < playing.StartMicros) {
      at++;
    }

    PhraseKind? before = at > 0 ? map.Phrases[at - 1].Kind : null;

    return playing.Kind switch {
      PhraseKind.Down => new Part(1, 0, true, 0),
      PhraseKind.Up => PartOfUps(map, at, now),
      PhraseKind.Chorus when before is PhraseKind.Up or PhraseKind.Down => new Part(0, 0, true, HitAt(now - playing.StartMicros)),
      _ => new Part(0, 0, true, 0),
    };
  }

  /// <summary>
  /// A run of "Up" phrases, read as one. Leading into a chorus it builds to it, held back if
  /// a "Down" came before. After a "Down" and leading elsewhere it is left to the audio,
  /// null: nothing says when such a run would be let go.
  /// </summary>
  private static Part? PartOfUps(PhraseMap map, int at, double now) {
    int first = at;
    while(first > 0 && map.Phrases[first - 1].Kind == PhraseKind.Up) {
      first--;
    }

    int next = at + 1;
    while(next < map.Phrases.Count && map.Phrases[next].Kind == PhraseKind.Up) {
      next++;
    }

    bool afterDown = first > 0 && map.Phrases[first - 1].Kind == PhraseKind.Down;
    if(next == map.Phrases.Count || map.Phrases[next].Kind != PhraseKind.Chorus) {
      return afterDown ? null : new Part(0, 0, true, 0);
    }

    double start = map.Phrases[first].StartMicros;

    return new Part(afterDown ? 1 : 0, (now - start) / (map.Phrases[next].StartMicros - start), true, 0);
  }

  private static double HitAt(double sinceMicros) {
    double age = sinceMicros / LightClock.MicrosPerSecond / HitSeconds;

    return age < 1 ? 1 - (age * age) : 0;
  }

  private static double Approach(double from, double to, double elapsedSeconds, double seconds) {
    return from + ((to - from) * (1 - Math.Exp(-elapsedSeconds / seconds)));
  }

  /// <summary>What a source says about the frame, before any of it is smoothed.</summary>
  /// <param name="Held">1 in a part that is held back.</param>
  /// <param name="Build">How far a buildup is, 0 to 1.</param>
  /// <param name="LetGo">Whether holding less may happen at once.</param>
  /// <param name="Hit">The lift of a whole-room hit.</param>
  private readonly record struct Part(double Held, double Build, bool LetGo, double Hit);
}
