using Flux.Audio;

namespace Flux.Hue;

/// <summary>Which part of a track is playing, as <see cref="SectionDetector"/> hears it.</summary>
internal enum TrackSection {
  /// <summary>Nothing to judge: silence, a stopped source, or too little heard since it started.</summary>
  Unknown,

  /// <summary>The low end and the kick are playing as this track plays them.</summary>
  Full,

  /// <summary>The low end or the kick has been gone for long enough to be a passage and not a fill.</summary>
  Breakdown,
}

/// <summary>What <see cref="SectionDetector"/> makes of one observation.</summary>
/// <param name="Section">The part playing now.</param>
/// <param name="KickPlaying">True while the kick is playing, held across the gaps between its hits.</param>
/// <param name="KickBack">
/// True while a breakdown's kick is playing again, which can be ahead of
/// <paramref name="Section"/> saying so: what a reader holding the room back lets go on.
/// </param>
/// <param name="Build">How far a breakdown has built up, 0 to 1, and 0 outside one.</param>
internal readonly record struct SectionReading(TrackSection Section, bool KickPlaying = false, bool KickBack = false, double Build = 0);

/// <summary>
/// Says from the audio alone, seeing only the past, whether a track is in a breakdown, how
/// far it has built up, and when its kick is back.
///
/// <b>A breakdown is the low end or the kick leaving, and the low end returning is not the
/// kick returning.</b> The low end is read from the raw power of the sub and hat bands, as
/// differences from what this track was playing, so the level of the source does not
/// matter. Stabs and held bass in a buildup bring the low end back under a thin top, so the
/// kick counts as back only with the top back too, or once it has played unbroken for bars.
/// A breakdown that keeps its bass is seen from the kick presence instead. No beat grid is
/// read, so it works without one.
///
/// <see cref="SectionLook"/> is its reader. It keeps its own reference and not
/// <see cref="BandDynamics"/>': that class's loudest falls all the time, while this one has
/// to hold still through a breakdown, or a long one turns into the new normal.
///
/// Flux's own throughout. The numbers were judged against band curves of recorded music,
/// only a few section boundaries confirmed by ear; <c>docs/light-engine.md</c> has how.
/// </summary>
internal sealed class SectionDetector {
  /// <summary>
  /// A kick presence under this, as <see cref="BandDynamics"/> measures it, is no kick
  /// playing: halfway up its ramp.
  /// </summary>
  internal const double KickAwayBelow = 0.5;

  /// <summary>
  /// How far back the low end is averaged, in power, as a time constant: about half a beat,
  /// so the gap between two kicks never reads as the low end leaving.
  /// </summary>
  private const double NowSeconds = 0.4;

  /// <summary>
  /// The average the reference is taken from, as a time constant. Three beats or so, so one
  /// loud bass hit does not set the level the whole track is then judged against.
  /// </summary>
  private const double ReferenceSeconds = 1.5;

  /// <summary>
  /// How fast the reference falls while the track is full, in decibels a second: the rate
  /// <see cref="BandDynamics"/> forgets its loudest at, which follows a quieter track
  /// mixed in within a minute or so.
  /// </summary>
  private const double ReferenceFallsDbPerSecond = 0.1;

  /// <summary>
  /// How far under the reference the low end has to be to count as gone. Full passages of
  /// the recordings stayed within about five and most breakdowns sat ten to forty under, but
  /// at ten two breakdowns that only thin the bass went unnoticed.
  /// </summary>
  private const double GoneBelowDb = 8;

  /// <summary>
  /// How far under the reference it may sit and count as back. Closer than
  /// <see cref="GoneBelowDb"/> so a level resting on one line cannot flicker across it.
  /// </summary>
  private const double BackWithinDb = 6;

  /// <summary>
  /// How far under its own reference the top - the hat band, 6 to 14 kHz - has to be for a
  /// low end that has only thinned to count as gone: a breakdown that starts by taking the
  /// top away and keeps some bass.
  /// </summary>
  private const double TopGoneDb = 10;

  /// <summary>How far the low end still has to have thinned for a missing top to count, so hats muted in a full part do not.</summary>
  private const double TopGoneLowDb = 3;

  /// <summary>
  /// How close to its reference the top has to be for a returned kick to be believed at
  /// once: a buildup puts stabs and held bass at full level under a thin top. <b>The
  /// narrowest number here</b>: in the mix it was chosen on, 6 loses real returns and 9
  /// lets a buildup through.
  /// </summary>
  private const double TopBackWithinDb = 8;

  /// <summary>
  /// How close the top has to be for <see cref="SectionReading.KickBack"/>, which answers
  /// on one reading with no wait and so asks more than the end of a breakdown does: at
  /// eight, the roll at the end of one recorded buildup let the room go ten seconds early.
  /// </summary>
  private const double KickBackTopWithinDb = 6;

  /// <summary>
  /// How long the kick has to have played unbroken for <see cref="SectionReading.KickBack"/>
  /// in a breakdown that kept its bass, where the presence is all there is to go by. Lone
  /// hits and rolls in one recorded break ran under three tenths of a second.
  /// </summary>
  private const double KickBackRunSeconds = 0.35;

  /// <summary>
  /// How long the low end has to be gone to make a breakdown: about a bar and a half at
  /// 128 BPM. Fills and one-bar stops in the recordings ran one to two seconds.
  /// </summary>
  private const double GoneForSeconds = 3.0;

  /// <summary>
  /// How long low end and top have to stay back, with the kick playing, to end a
  /// breakdown: two beats at 128 BPM.
  /// </summary>
  private const double BackForSeconds = 1.0;

  /// <summary>
  /// How long they have to stay back with no kick in them, for a low end that returns as a
  /// held or flattened bass: longer than the lone stabs in the recordings rang.
  /// </summary>
  private const double BackUnstruckForSeconds = 2.5;

  /// <summary>
  /// How long the kick has to keep playing to end a breakdown by itself, with the top
  /// within <see cref="TopBackWithinDb"/>; twice this with a thinner top, for a track that
  /// returns thinner than it left. The stabs and rolls of one recorded buildup kept the
  /// kick up for five seconds at most.
  /// </summary>
  private const double KickAloneSeconds = 7;

  /// <summary>
  /// The longest gap between two hits of a kick that still counts as it playing on: the
  /// presence falls between the kicks of a broken beat.
  /// </summary>
  private const double KickGapSeconds = 0.5;

  /// <summary>
  /// How long the kick has to be away to make a breakdown on its own, for one that keeps
  /// its bass and so never loses its low end. A recorded mix had six seconds of weak kick
  /// in a passage a listener called full, so four called that a breakdown; the price of six
  /// is that a real one is known that much later.
  /// </summary>
  private const double KickAwayForSeconds = 6;

  /// <summary>How long the kick has to be playing again to end that: about a bar, so a lone hit does not.</summary>
  private const double KickHereForSeconds = 2;

  /// <summary>
  /// How much faster a moment of low end takes back from the gone-time than a quiet moment
  /// adds to it, so scattered hits do not stop a breakdown being seen and a returning kick
  /// clears it at once.
  /// </summary>
  private const double ReturnCountsTimes = 2;

  /// <summary>
  /// The longest a breakdown is believed. Past this the low end is not coming back: a
  /// quieter track has taken over, so the level playing becomes the reference.
  /// </summary>
  private const double LongestBreakdownSeconds = 90;

  /// <summary>How long the level is only followed before the highest one starts to be kept.</summary>
  private const double LevelLearnedSeconds = 6;

  /// <summary>
  /// How long after the music starts before anything is judged, while the reference finds
  /// the level the track plays at.
  /// </summary>
  private const double SettleSeconds = 8;

  /// <summary>
  /// How long the source has to be silent to stop judging. Longer than any stop inside a
  /// breakdown of the recordings, and short enough that a stopped track is not called one.
  /// </summary>
  internal const double SilentForSeconds = 4;

  /// <summary>How long a silence has to last for the reference to be forgotten: the next music is another track.</summary>
  internal const double ForgetAfterSilentSeconds = 20;

  /// <summary>Every band under this is silence; the value <see cref="BandDynamics"/> uses for a band not playing.</summary>
  private const double SilentBelow = 0.02;

  /// <summary>The top is averaged over this, as a time constant, before its climb is read: about a bar.</summary>
  private const double TopSeconds = 2.0;

  /// <summary>
  /// How far the top - the highs band and the hat band, averaged - has to climb from its
  /// quietest in the breakdown before the build starts, and where the build is whole. A
  /// riser or a roll lifts the top. <b>The least trusted numbers here</b>: the top also
  /// climbs where a breakdown only fills out again, and of three recorded buildups one
  /// stayed flat to the end.
  /// </summary>
  private const double BuildFromDb = 10;

  /// <inheritdoc cref="BuildFromDb"/>
  private const double BuildFullDb = 26;

  /// <summary>
  /// The build a long breakdown reaches by time alone, the answer for a buildup the top
  /// does not show: from <see cref="BuildByTimeFromSeconds"/> in, it creeps up to
  /// <see cref="BuildByTimeShare"/> over <see cref="BuildByTimeOverSeconds"/>.
  /// </summary>
  private const double BuildByTimeShare = 0.35;

  /// <inheritdoc cref="BuildByTimeShare"/>
  private const double BuildByTimeFromSeconds = 12;

  /// <inheritdoc cref="BuildByTimeShare"/>
  private const double BuildByTimeOverSeconds = 30;

  private double hatsPower;
  private double hatsReferencePower;
  private double hatsReferenceDb;
  private bool hatsMeasured;
  private double nowPower;
  private double referencePower;
  private double referenceDb;
  private double topDb;
  private double quietestTopDb;
  private double lastBuild;
  private double heardSeconds;
  private double silentSeconds;
  private double goneSeconds;
  private double backSeconds;
  private double kickRunSeconds;
  private double kickSteadySeconds;
  private double kickQuietSeconds = KickGapSeconds;
  private double kickAwaySeconds;
  private double kickHereSeconds;
  private double breakdownSeconds;
  private double sectionSeconds;
  private bool inBreakdown;
  private bool kickless;
  private bool subMeasured;
  private int generation;

  /// <summary>
  /// Takes one reading of the bands and says what section it leaves the track in.
  /// </summary>
  /// <param name="heard">
  /// The newest band levels; all zero or null while nothing is heard. A new
  /// <see cref="SpectrumLevels.Generation"/> is another source, or the same one restarted,
  /// and nothing learned from the old one is carried into it.
  /// </param>
  /// <param name="elapsedSeconds">The time since the previous call.</param>
  /// <param name="kickPresence">
  /// <see cref="BandDynamics"/>' measure for the same reading, or null with none, which
  /// leaves a breakdown that keeps its bass unseen.
  /// </param>
  internal SectionReading Observe(SpectrumLevels? heard, double elapsedSeconds, double? kickPresence = null) {
    if(heard?.Generation is { } run && run != this.generation) {
      this.generation = run;
      this.Forget();
    }

    // Capped so a stalled frame cannot pass for seconds of music or of silence.
    double elapsed = Math.Clamp(elapsedSeconds, 0, NowSeconds);

    if(heard is not { } levels || levels.Peak < SilentBelow) {
      return this.Silence(elapsed);
    }

    this.silentSeconds = 0;
    this.Listen(levels, elapsed);

    bool playing = this.FollowHits(kickPresence >= KickAwayBelow, elapsed);
    if(this.heardSeconds < SettleSeconds) {
      return new SectionReading(TrackSection.Unknown, playing);
    }

    bool back = this.Judge(elapsed, playing);
    this.FollowKick(kickPresence, elapsed);

    return this.Reading(elapsed, playing, playing && back);
  }

  /// <summary>Drops everything learned from the audio heard so far.</summary>
  internal void Forget() {
    this.LeaveBreakdown();
    this.HearKickAgain();
    this.heardSeconds = 0;
    this.sectionSeconds = 0;
    this.silentSeconds = 0;
    this.kickRunSeconds = 0;
    this.kickSteadySeconds = 0;
    this.kickQuietSeconds = KickGapSeconds;
    this.hatsMeasured = false;
    this.subMeasured = false;
  }

  /// <summary>
  /// Times how long the kick has been heard unbroken and how long it has kept playing,
  /// and answers whether it is playing now.
  /// </summary>
  private bool FollowHits(bool heard, double elapsed) {
    this.kickRunSeconds = heard ? this.kickRunSeconds + elapsed : 0;
    this.kickQuietSeconds = heard ? 0 : this.kickQuietSeconds + elapsed;

    bool playing = this.kickQuietSeconds < KickGapSeconds;
    this.kickSteadySeconds = playing ? this.kickSteadySeconds + elapsed : 0;

    return playing;
  }

  /// <summary>What the two ways into a breakdown add up to, and how far it has built.</summary>
  private SectionReading Reading(double elapsed, bool playing, bool kickBack) {
    if(!this.inBreakdown && !this.kickless) {
      this.sectionSeconds = 0;

      return new SectionReading(TrackSection.Full, playing);
    }

    if(this.sectionSeconds == 0) {
      this.quietestTopDb = this.topDb;
    }

    this.sectionSeconds += elapsed;
    this.quietestTopDb = Math.Min(this.quietestTopDb, this.topDb);

    double climbed = (this.topDb - this.quietestTopDb - BuildFromDb) / (BuildFullDb - BuildFromDb);
    double waited = (this.sectionSeconds - BuildByTimeFromSeconds) / BuildByTimeOverSeconds;
    this.lastBuild = Math.Max(Math.Clamp(climbed, 0, 1), BuildByTimeShare * Math.Clamp(waited, 0, 1));

    return new SectionReading(TrackSection.Breakdown, playing, kickBack, this.lastBuild);
  }

  /// <summary>Brings the averages and the reference up to this reading.</summary>
  private void Listen(SpectrumLevels levels, double elapsed) {
    // Once the sub band has been measured, its silence is the low end gone. Before that -
    // a recording made without it - the kick band stands in. That is another scale, so a
    // sub band that turns up late has its level learned from the start.
    if(!this.subMeasured && levels.SubDb > SpectrumLevels.SilentDb) {
      if(this.heardSeconds > 0) {
        this.Forget();
      }

      this.subMeasured = true;
    }

    double power = this.subMeasured
      ? Math.Pow(10, levels.SubDb / 10)
      : Math.Pow(10, Math.Sqrt(Math.Max(levels.Kick, 0)) * SpectrumLevels.DecibelSpan / 10);

    this.hatsMeasured |= levels.HatsDb > SpectrumLevels.SilentDb;
    double hats = Math.Pow(10, levels.HatsDb / 10);
    double highsDb = Math.Sqrt(Math.Max(levels.Highs, 0)) * SpectrumLevels.DecibelSpan;
    double top = this.hatsMeasured ? (highsDb + levels.HatsDb) / 2 : highsDb;

    if(this.heardSeconds == 0) {
      this.hatsPower = hats;
      this.hatsReferencePower = hats;
      this.hatsReferenceDb = DecibelsOfPower(hats);
      this.nowPower = power;
      this.referencePower = power;
      this.referenceDb = DecibelsOfPower(power);
      this.topDb = top;
    }

    this.heardSeconds += elapsed;
    this.nowPower += (power - this.nowPower) * (1 - Math.Exp(-elapsed / NowSeconds));
    this.referencePower += (power - this.referencePower) * (1 - Math.Exp(-elapsed / ReferenceSeconds));
    this.hatsPower += (hats - this.hatsPower) * (1 - Math.Exp(-elapsed / NowSeconds));
    this.hatsReferencePower += (hats - this.hatsReferencePower) * (1 - Math.Exp(-elapsed / ReferenceSeconds));
    this.topDb += (top - this.topDb) * (1 - Math.Exp(-elapsed / TopSeconds));

    // The averages start on whatever the first reading caught, which can be the peak of a
    // kick, and a highest level taken from there would stay for minutes.
    if(this.heardSeconds < LevelLearnedSeconds) {
      this.referenceDb = DecibelsOfPower(this.referencePower);
      this.hatsReferenceDb = DecibelsOfPower(this.hatsReferencePower);

      return;
    }

    // Held through a breakdown, and while one may be starting.
    double fall = this.inBreakdown || this.goneSeconds > 0 ? 0 : ReferenceFallsDbPerSecond * elapsed;
    this.referenceDb = Math.Max(this.referenceDb - fall, this.inBreakdown ? this.referenceDb : DecibelsOfPower(this.referencePower));
    this.hatsReferenceDb = Math.Max(this.hatsReferenceDb - fall, this.inBreakdown ? this.hatsReferenceDb : DecibelsOfPower(this.hatsReferencePower));
  }

  /// <summary>
  /// The way in and out by the low end, and whether the low end and the top are back far
  /// enough for a kick heard now to be the track's own.
  /// </summary>
  private bool Judge(double elapsed, bool kicking) {
    double under = this.referenceDb - DecibelsOfPower(this.nowPower);
    double topUnder = this.hatsMeasured ? this.hatsReferenceDb - DecibelsOfPower(this.hatsPower) : 0;
    bool alone = this.kickSteadySeconds >= (topUnder <= TopBackWithinDb ? KickAloneSeconds : 2 * KickAloneSeconds);

    if(!this.inBreakdown) {
      bool gone = under > GoneBelowDb || (topUnder > TopGoneDb && under > TopGoneLowDb);
      this.goneSeconds = gone && !alone
        ? this.goneSeconds + elapsed
        : Math.Max(0, this.goneSeconds - (ReturnCountsTimes * elapsed));

      if(this.goneSeconds >= GoneForSeconds) {
        this.inBreakdown = true;
        this.breakdownSeconds = this.goneSeconds;
        this.backSeconds = 0;
      }

      // A breakdown the low end never left is seen by the kick alone.
      return this.kickRunSeconds >= KickBackRunSeconds;
    }

    this.breakdownSeconds += elapsed;
    bool back = under <= BackWithinDb && topUnder <= TopBackWithinDb;
    this.backSeconds = back ? this.backSeconds + elapsed : 0;

    bool returned = this.backSeconds >= (kicking ? BackForSeconds : BackUnstruckForSeconds);
    if(returned || alone) {
      this.LeaveBreakdown();
      this.HearKickAgain();
    } else if(this.breakdownSeconds >= LongestBreakdownSeconds) {
      this.LeaveBreakdown();
    }

    // Left without the level coming back: what plays now is the level from here on, or
    // every later fill would be judged against the louder one.
    if(!this.inBreakdown && !returned) {
      this.referenceDb = DecibelsOfPower(this.referencePower);
      this.hatsReferenceDb = DecibelsOfPower(this.hatsReferencePower);
    }

    return (back && topUnder <= KickBackTopWithinDb) || alone;
  }

  /// <summary>
  /// The second way into a breakdown, for one that keeps its bass. Past
  /// <see cref="LongestBreakdownSeconds"/> the kick is not coming back, and nothing is
  /// counted again until one is heard.
  /// </summary>
  private void FollowKick(double? presence, double elapsed) {
    bool away = presence < KickAwayBelow;

    if(!this.kickless) {
      if(this.kickAwaySeconds >= LongestBreakdownSeconds) {
        this.kickAwaySeconds = away ? this.kickAwaySeconds : 0;

        return;
      }

      this.kickAwaySeconds = away
        ? this.kickAwaySeconds + elapsed
        : Math.Max(0, this.kickAwaySeconds - (ReturnCountsTimes * elapsed));
      this.kickless = this.kickAwaySeconds >= KickAwayForSeconds;

      return;
    }

    this.kickAwaySeconds += elapsed;
    this.kickHereSeconds = away
      ? Math.Max(0, this.kickHereSeconds - elapsed)
      : this.kickHereSeconds + elapsed;

    if(this.kickHereSeconds >= KickHereForSeconds) {
      this.HearKickAgain();
    } else if(this.kickAwaySeconds >= LongestBreakdownSeconds) {
      this.kickless = false;
    }
  }

  private void HearKickAgain() {
    this.kickless = false;
    this.kickAwaySeconds = 0;
    this.kickHereSeconds = 0;
  }

  private void LeaveBreakdown() {
    this.inBreakdown = false;
    this.goneSeconds = 0;
    this.backSeconds = 0;
  }

  /// <summary>
  /// A short silence holds what was known; a long one is the source stopped.
  /// </summary>
  private SectionReading Silence(double elapsed) {
    this.silentSeconds += elapsed;
    this.backSeconds = 0;
    this.kickRunSeconds = 0;
    this.kickSteadySeconds = 0;

    if(this.silentSeconds >= ForgetAfterSilentSeconds) {
      this.Forget();
    } else if(this.silentSeconds >= SilentForSeconds) {
      this.LeaveBreakdown();
      this.HearKickAgain();
    } else if(this.inBreakdown || this.kickless) {
      this.breakdownSeconds += elapsed;

      return new SectionReading(TrackSection.Breakdown, Build: this.lastBuild);
    } else if(this.heardSeconds >= SettleSeconds) {
      return new SectionReading(TrackSection.Full);
    }

    return new SectionReading(TrackSection.Unknown);
  }

  private static double DecibelsOfPower(double power) {
    return 10 * Math.Log10(Math.Max(power, 1e-12));
  }
}
