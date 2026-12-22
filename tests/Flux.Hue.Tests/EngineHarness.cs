using Flux.Audio;
using Flux.Beat;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// A room the test decides the sound of.
///
/// <see cref="Spectrum"/> throws rather than answering, and that is the point of the
/// class rather than an oversight: it consumes the beat verdict the visualizer needs,
/// so the engine reading it would take beat markers off the canvas whenever the
/// lights were streaming. The contract is pinned here because no assertion about
/// colour could ever catch it.
/// </summary>
internal sealed class FakeSpectrum: IAudioSpectrum {
  internal SpectrumLevels? Bands { get; set; }

  public SpectrumSnapshot? Spectrum() {
    throw new InvalidOperationException("The light engine must read Levels(), which consumes nothing, and never Spectrum().");
  }

  public SpectrumLevels? Levels() {
    return this.Bands;
  }
}

internal sealed class EngineHarness {
  internal EngineHarness(LightSettings? light = null, int offsetMs = 0, int seed = 20260909, int quantum = 4) {
    Settings.Stored = HueSettings.Empty with { Light = light, LatencyOffsetMs = offsetMs };

    Bridge = new HueBridgeService(
      new FakeHueBridgeClient(),
      new InMemoryCredentialStore(),
      Settings,
      Options.Create(new HueOptions()),
      Clock,
      NullLogger<HueBridgeService>.Instance);

    // A real scheduler, never started. The engine needs one to subscribe to and the
    // tests hand it beats directly, so nothing here runs a thread or invents a tempo.
    Grid = new BeatGrid(Clock, quantum, TimeSpan.FromSeconds(2));
    BeatScheduler scheduler = new BeatScheduler(Grid, Clock, NullLogger<BeatScheduler>.Instance);

    Quantum = quantum;
    Start = Clock.NowMicros;

    Engine = new LightEngine(
      scheduler,
      Bridge,
      Clock,
      Heard,
      NullLogger<LightEngine>.Instance,
      new Random(seed));
  }

  internal FakeClock Clock { get; } = new FakeClock();

  /// <summary>What the room sounds like. Silent by default, which is every test that predates the spectrum.</summary>
  internal FakeSpectrum Heard { get; } = new FakeSpectrum();

  internal InMemorySettingsStore Settings { get; } = new InMemorySettingsStore();

  internal HueBridgeService Bridge { get; }

  internal LightEngine Engine { get; }

  /// <summary>The grid behind the scheduler, which is where a source's phrases land.</summary>
  internal BeatGrid Grid { get; }

  /// <summary>When the harness was built, which is where <see cref="MomentOf"/> puts beat 0.</summary>
  internal double Start { get; }

  /// <summary>Beats to the bar, which the grid and the engine are both built on.</summary>
  internal int Quantum { get; }

  /// <summary>
  /// The downbeat the harness numbers bars from, as the grid would, or null before
  /// <see cref="Anchor"/> - when the count runs from beat 0, which is also what the grid
  /// does before anything anchors it.
  /// </summary>
  internal long? AnchorBeat { get; private set; }

  /// <summary>
  /// A beat as the grid would stamp it: position and bar both counted from the anchor.
  /// </summary>
  /// <param name="index">The grid's own beat index, which is absolute and not counted from the anchor.</param>
  /// <param name="scheduledMicros">The moment the beat is aimed at.</param>
  /// <param name="barAligned">Whether a downbeat is known at all.</param>
  internal BeatEvent BeatAt(long index, double scheduledMicros, bool barAligned = true) {
    long fromAnchor = index - (AnchorBeat ?? 0);

    return new BeatEvent(
      index,
      (int)FloorMod(fromAnchor, Quantum) + 1,
      barAligned,
      Bpm: 120,
      scheduledMicros,
      Bar: (fromAnchor - FloorMod(fromAnchor, Quantum)) / Quantum);
  }

  /// <summary>Delivers a beat aimed at this instant.</summary>
  internal void BeatNow(long index, bool barAligned = true) {
    Engine.OnBeat(BeatAt(index, Clock.NowMicros, barAligned));
  }

  /// <summary>
  /// Presses anchor: every later beat is stamped from this one, and the engine hears
  /// where the new downbeat falls, which is what <see cref="BeatGrid.BarAligned"/> does.
  /// </summary>
  /// <param name="index">The beat that becomes position 1.</param>
  /// <param name="downbeatMicros">That beat's moment, which may be past or still to come.</param>
  internal void Anchor(long index, double downbeatMicros) {
    AnchorBeat = index;
    Engine.OnBarAligned(downbeatMicros);
  }

  /// <summary>
  /// The hue after a beat has been rendered and the transition has finished.
  ///
  /// Two seconds is well past the point where the slide clamps and lands exactly on
  /// its target, which is what makes "did the colour change" a question with a yes or
  /// no answer rather than one about how far it had got.
  /// </summary>
  /// <param name="index">The grid's own beat index, which is absolute and not counted from the anchor.</param>
  /// <param name="barAligned">Whether a downbeat is known at all.</param>
  internal double SettledHue(long index, bool barAligned = true) {
    BeatNow(index, barAligned);

    return Settle();
  }

  /// <summary>Renders, lets the transition finish, and reads the hue it landed on.</summary>
  internal double Settle() {
    Engine.Render();

    Clock.Advance(TimeSpan.FromSeconds(2));

    return HueOf(Engine.Render());
  }

  /// <summary>
  /// The moment beat <paramref name="index"/> falls on at the 120 BPM every beat is
  /// stamped with, for tests where the beats' moments have to agree with their tempo -
  /// a phrase is counted from in time, and <see cref="SettledHue"/> spaces beats two
  /// seconds apart.
  /// </summary>
  internal double MomentOf(double index) => Start + (index * 500_000);

  /// <summary>The hue after beat <paramref name="index"/> arrives at <see cref="MomentOf"/> and settles.</summary>
  internal double SettledHueOnTime(long index) {
    Engine.OnBeat(BeatAt(index, MomentOf(index)));

    return Settle();
  }

  /// <summary>Phrases starting at the moments of the given beats, the last one ending at <paramref name="endIndex"/>'s.</summary>
  internal void OfferPhrases(double endIndex, params double[] starts) {
    Grid.SetPhrases(new PhraseMap(
      [.. starts.Select(start => new PhraseMark(PhraseKind.Verse, 0, MomentOf(start)))],
      MomentOf(endIndex)));
  }

  /// <summary>Which of beats 0 to <paramref name="count"/> - 1 changed the colour, each arriving on time.</summary>
  internal List<long> ChangesOnTime(int count) {
    List<long> changes = [];
    double previous = SettledHueOnTime(0);
    for(long index = 1; index < count; index++) {
      double hue = SettledHueOnTime(index);
      if(Separation(hue, previous) > HueTolerance) {
        changes.Add(index);
      }

      previous = hue;
    }

    return changes;
  }

  private static long FloorMod(long value, long divisor) {
    long remainder = value % divisor;

    return remainder < 0 ? remainder + divisor : remainder;
  }
}
