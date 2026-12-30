using Flux.Audio;
using Flux.Beat;

namespace Flux.Hue;

/// <summary>
/// Hears which of the grid's beats carry the snare or the clap, so the lights can expect it.
///
/// <b>It learns a pattern and does not answer hits.</b> A snare is known a few hundredths of a
/// second after it sounded, which is late next to lights that land on the grid, and a stab or
/// a voice in the same band looks the same. But a backbeat is on every other beat for minutes
/// on end: which of the two it is can be heard over a few bars, and the next one is then known
/// before it sounds. A track with no steady backbeat gets no answer rather than a guess.
///
/// Every number here is <b>Flux's own</b>, measured on recordings and not carried across;
/// <c>docs/light-engine.md</c> has the measurements.
/// </summary>
internal sealed class SnareBeats {
  /// <summary>
  /// How much of a beat is listened to, from its start. A fifth: a snare is over by then, and
  /// a hi-hat on the next sixteenth has not begun.
  /// </summary>
  private const double ListenBeats = 0.2;

  /// <summary>How many beats back it remembers: four bars, half of them on each side.</summary>
  private const int Memory = 16;

  /// <summary>How many beats of each side it has to have heard, so a stall costs a beat and not the pattern.</summary>
  private const int EnoughOfASide = 6;

  /// <summary>
  /// How much louder one side has to be than the other, on average and in decibels, to be the
  /// snare's, and how much it has to stay so. Apart, so a fill does not switch it off and on.
  /// </summary>
  private const double BeginsAtDb = 3;

  /// <inheritdoc cref="BeginsAtDb"/>
  private const double EndsBelowDb = 1.5;

  /// <summary>How far off a whole number of beats a beat may land and still be counted on from the last one.</summary>
  private const double SameGridBeats = 0.25;

  /// <summary>
  /// How much the tempo may move from one beat to the next, as a share of it. A corrected half
  /// tempo or another track can land on a whole number of beats all the same, and its beats
  /// are not the ones that were heard. On recordings a tempo that held moved 3% at most, and
  /// one that jumped 14% at least.
  /// </summary>
  private const double SameTempo = 0.1;

  /// <summary>
  /// How many readings are kept: over a second at fifty frames a second, since a beat rendered
  /// late by the latency offset asks for sound that has already passed.
  /// </summary>
  private const int Readings = 64;

  private readonly double[] readingAt = [.. Enumerable.Repeat(double.NegativeInfinity, Readings)];
  private readonly double[] readingDb = new double[Readings];
  private int nextReading;

  /// <summary>The beats whose sound has not all been heard yet: a beat is handed over ahead of its sound.</summary>
  private readonly Queue<(long Count, double From, double Until)> unheard = new();

  /// <summary>How loud the band was on each of the last beats, by its count, or not a number where nothing was heard.</summary>
  private readonly double[] beatDb = [.. Enumerable.Repeat(double.NaN, Memory)];

  private int? generation;
  private double? lastBeatMicros;
  private double lastPeriod;

  /// <summary>
  /// Counts the beats, for which side each is on. Its own count and not the place in the bar:
  /// moving the downbeat does not move the snare.
  /// </summary>
  private long count;

  /// <summary>Which side carries the snare: 1 the even beats, -1 the odd ones, 0 neither.</summary>
  private int side;

  /// <summary>Whether there is a steady backbeat.</summary>
  internal bool Steady => this.side != 0;

  /// <summary>Whether the beat that landed last is one the snare is expected on.</summary>
  internal bool OnSnare { get; private set; }

  /// <summary>Takes this frame's sound. The instant is the unshifted one, which is when the sound is.</summary>
  internal void Listen(double clockMicros, SpectrumLevels? heard) {
    if(heard is { Generation: { } run } && run != this.generation) {
      this.generation = run;
      this.Forget();
    }

    if(heard is { SnareDb: > SpectrumLevels.SilentDb } levels) {
      this.readingAt[this.nextReading] = clockMicros;
      this.readingDb[this.nextReading] = levels.SnareDb;
      this.nextReading = (this.nextReading + 1) % Readings;
    }

    while(this.unheard.Count > 0 && this.unheard.Peek().Until <= clockMicros) {
      (long beat, double from, double until) = this.unheard.Dequeue();
      this.beatDb[beat % Memory] = this.LoudnessBetween(from, until);
      this.Judge();
    }
  }

  /// <summary>Takes a beat, and answers through <see cref="OnSnare"/> whether the snare is expected on it.</summary>
  internal void Land(BeatEvent beat) {
    if(beat.Bpm <= 0) {
      this.Forget();
      return;
    }

    double period = 60 * LightClock.MicrosPerSecond / beat.Bpm;
    this.CountTo(beat.ScheduledMicros, period);
    this.unheard.Enqueue((this.count, beat.ScheduledMicros, beat.ScheduledMicros + (ListenBeats * period)));
    this.OnSnare = this.side == (this.count % 2 == 0 ? 1 : -1);
  }

  /// <summary>Counts on to a beat, over any that were missed, or starts again on another grid.</summary>
  private void CountTo(double beatMicros, double period) {
    double beats = this.lastBeatMicros is { } last ? (beatMicros - last) / period : 0;
    int steps = (int)Math.Round(Math.Clamp(beats, 0, Memory + 1));

    bool sameTempo = Math.Abs(period - this.lastPeriod) <= SameTempo * this.lastPeriod;

    if(steps < 1 || steps > Memory || Math.Abs(beats - steps) > SameGridBeats || !sameTempo) {
      this.Forget();
      steps = 1;
    }

    for(int step = 0; step < steps; step++) {
      this.count++;
      this.beatDb[this.count % Memory] = double.NaN;
    }

    this.lastBeatMicros = beatMicros;
    this.lastPeriod = period;
  }

  private double LoudnessBetween(double from, double until) {
    double sum = 0;
    int heard = 0;

    for(int index = 0; index < Readings; index++) {
      if(this.readingAt[index] >= from && this.readingAt[index] <= until) {
        sum += this.readingDb[index];
        heard++;
      }
    }

    return heard > 0 ? sum / heard : double.NaN;
  }

  private void Judge() {
    double evenOver = this.AverageOf(0) - this.AverageOf(1);

    if(double.IsNaN(evenOver)) {
      this.side = 0;
    } else if(this.side == 0 || evenOver * this.side < EndsBelowDb) {
      this.side = Math.Abs(evenOver) >= BeginsAtDb ? Math.Sign(evenOver) : 0;
    }
  }

  /// <summary>The average loudness of the even or the odd beats, or not a number with too few of them heard.</summary>
  private double AverageOf(int odd) {
    double sum = 0;
    int heard = 0;

    for(int index = odd; index < Memory; index += 2) {
      if(!double.IsNaN(this.beatDb[index])) {
        sum += this.beatDb[index];
        heard++;
      }
    }

    return heard >= EnoughOfASide ? sum / heard : double.NaN;
  }

  private void Forget() {
    this.unheard.Clear();
    Array.Fill(this.beatDb, double.NaN);
    this.side = 0;
    this.OnSnare = false;
    this.lastBeatMicros = null;
  }
}
