namespace Flux.Hue;

/// <summary>
/// The pulse of a kick that was heard while no beat grid is running: before the first tempo,
/// after a jump, or when the tempo is lost in the middle of a track.
///
/// Apart from <see cref="BeatPulse"/> rather than a second way to begin its pulse, because
/// of the moment the grid takes over: a kick that is still fading goes on fading under the
/// first beats, where sharing one pulse would cut it off and drop every light the new beat
/// does not reach in a single frame.
///
/// A grid that is running always wins, since it knows a beat ahead of the sound and the ear
/// only behind it. <b>Flux's own</b>, as is every number here;
/// <c>docs/light-engine.md</c> says how the hearing was measured.
/// </summary>
internal sealed class HeardKicks {
  /// <summary>
  /// How much of a full pulse a heard kick gets, in every light.
  ///
  /// Nothing says which beat of the bar it is, so it gets about what a bar's beats get on
  /// average under <see cref="BeatPulse.AccentOf"/>. That keeps the room at one size when
  /// the grid takes over. Reasoned and not listened to.
  /// </summary>
  private const double Accent = 0.6;

  /// <summary>
  /// How many beats after the last one the grid counts as gone.
  ///
  /// The scheduler gives a beat up once it is a quarter late, so by then the next one is
  /// not coming. Shorter than the strobe's two beats: a strobe that stops early is a fault,
  /// and a kick answered while the grid catches its breath is not.
  /// </summary>
  private const double GridGoneBeats = 1.25;

  private double? startedMicros;
  private double strength;

  /// <summary>Begins a pulse for a kick heard on this frame, unless the grid is running.</summary>
  /// <param name="now">The instant being rendered, shifted by the latency offset.</param>
  /// <param name="clockMicros">The same instant unshifted.</param>
  /// <param name="sound">What the room sounds like, or null with nothing playing.</param>
  /// <param name="timing">The beat grid as last heard from.</param>
  /// <param name="pulseMs">How long a pulse lasts.</param>
  internal void Listen(double now, double clockMicros, RoomSound? sound, BeatTiming timing, int pulseMs) {
    if(sound is not { } heard) {
      return;
    }

    if(heard.KickHit && !IsRunning(timing, Math.Min(now, clockMicros))) {
      this.startedMicros = now;
      this.strength = heard.KickPresence;
    } else if(this.startedMicros is { } started && now - started <= pulseMs * LightClock.MicrosPerMilli) {
      // The attack is heard on its way up, before the kick is at its level.
      this.strength = Math.Max(this.strength, heard.KickPresence);
    }
  }

  /// <summary>How much of a full pulse is left of the last heard kick, 0 to 1, gated and sized as a beat's is.</summary>
  internal double DriveOf(double now, int pulseMs, RoomSound? sound, double accentDrive) {
    if(pulseMs <= 0 || sound is not { } heard || this.startedMicros is not { } started) {
      return 0;
    }

    double accented = Accent + (accentDrive * (1 - Accent));

    return BeatPulse.DecayOf(now - started, pulseMs) * Math.Min(heard.Loudness, this.strength) * accented * heard.Intensity;
  }

  /// <summary>
  /// Whether beats are still arriving. Asked of the earlier of the shifted and the unshifted
  /// instant: a beat is handed over at its own moment, so a frame rendered half a second
  /// ahead is most of two fast beats past the last one while the grid runs perfectly.
  /// </summary>
  private static bool IsRunning(BeatTiming timing, double at) {
    return timing.LastBeatMicros is { } beat
      && timing.PeriodMicros is { } period
      && at - beat <= period * GridGoneBeats;
  }
}
