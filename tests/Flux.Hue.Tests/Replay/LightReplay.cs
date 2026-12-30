using Flux.Audio;
using Flux.Beat;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Text;

namespace Flux.Hue.Tests.Replay;

/// <summary>
/// What an engine is built from for a replay: the look, the room's own latency offset,
/// the seed its colours are drawn from, how many beats make a bar, and whether there is
/// a microphone at all.
/// </summary>
/// <param name="Light">The look in force when the replay starts.</param>
/// <param name="OffsetMs">The latency offset, positive meaning early.</param>
/// <param name="Seed">The seed of the engine's random colour draws.</param>
/// <param name="Quantum">Beats to the bar, for the grid and the engine alike.</param>
/// <param name="WithAudio">False builds the engine with no spectrum at all, as a Link-only build has.</param>
internal sealed record ReplaySetup(LightSettings Light, int OffsetMs = 0, int Seed = 20261217, int Quantum = 4, bool WithAudio = true);

/// <summary>
/// One moment of a replay: where the clock is, what the room sounds like, the beats the
/// scheduler has handed over since the last one, and anything the test itself does at
/// that moment - a setting moved, a button held, the downbeat anchored.
/// </summary>
/// <param name="AtMicros">The clock when the frame is rendered.</param>
/// <param name="Heard">The room's bands, or null when the analyzer has nothing fresh.</param>
/// <param name="Beats">Beats delivered before the frame, each carrying the moment it is aimed at.</param>
/// <param name="Act">Run before anything else at this moment.</param>
internal sealed record ReplayStep(double AtMicros, SpectrumLevels? Heard, IReadOnlyList<BeatEvent> Beats, Action<ReplayRig>? Act = null);

/// <summary>What the analyzer last published, by hand.</summary>
internal sealed class ReplaySpectrum: IAudioSpectrum {
  internal SpectrumLevels? Bands { get; set; }

  public SpectrumSnapshot? Spectrum() {
    throw new InvalidOperationException("The light engine must read Levels(), which consumes nothing, and never Spectrum().");
  }

  public SpectrumLevels? Levels() {
    return this.Bands;
  }
}

/// <summary>
/// A light engine with a fake clock in front of it, a spectrum a replay writes to and no
/// bridge anywhere, which plays a sequence of <see cref="ReplayStep"/>s into it and
/// records every colour it answers with.
///
/// The engine is a function of the beats it was handed, the bands it heard and the
/// clock, so the same steps and the same seed give the same colours exactly, on any
/// machine: nothing here reads a real clock, starts a thread or draws from a random
/// source the seed does not own. That is what makes a recorded answer a fact a later
/// change can be held to, and it is also what a bench for replaying a real session needs.
/// </summary>
internal sealed class ReplayRig {
  internal ReplayRig(ReplaySetup setup) {
    ArgumentNullException.ThrowIfNull(setup);

    this.Quantum = setup.Quantum;
    this.Settings.Stored = HueSettings.Empty with { Light = setup.Light, LatencyOffsetMs = setup.OffsetMs };

    this.Bridge = new HueBridgeService(
      new FakeHueBridgeClient(),
      new InMemoryCredentialStore(),
      this.Settings,
      Options.Create(new HueOptions()),
      this.Clock,
      NullLogger<HueBridgeService>.Instance);

    // A real scheduler, never started: the engine subscribes to it and the replay hands
    // it beats directly, so nothing here runs a thread or invents a tempo.
    this.Grid = new BeatGrid(this.Clock, setup.Quantum, TimeSpan.FromSeconds(2));
    BeatScheduler scheduler = new BeatScheduler(this.Grid, this.Clock, NullLogger<BeatScheduler>.Instance);

    this.Engine = new LightEngine(
      scheduler,
      this.Bridge,
      this.Clock,
      setup.WithAudio ? this.Heard : null,
      NullLogger<LightEngine>.Instance,
      new Random(setup.Seed));
  }

  internal FakeClock Clock { get; } = new FakeClock();

  internal ReplaySpectrum Heard { get; } = new ReplaySpectrum();

  internal InMemorySettingsStore Settings { get; } = new InMemorySettingsStore();

  internal HueBridgeService Bridge { get; }

  internal BeatGrid Grid { get; }

  internal LightEngine Engine { get; }

  internal int Quantum { get; }

  /// <summary>Where the room's lights sit on the frequency axis. Empty asks for the shared colour alone.</summary>
  internal LightPlacement[] Lights { get; set; } = [];

  /// <summary>Changes how the engine turns beats into colour, as the page's sliders do.</summary>
  internal void Look(LightSettings settings) {
    if(!this.Bridge.TrySetLightSettings(settings)) {
      throw new ArgumentException("The replay was given a look the bridge service refuses.", nameof(settings));
    }
  }

  /// <summary>Spreads <paramref name="count"/> lights evenly along the axis, centre first.</summary>
  internal void Room(int count) {
    this.Lights = [.. Enumerable.Range(0, count).Select(index => new LightPlacement(index + 1, count == 1 ? 0 : index / (double)(count - 1)))];
  }

  /// <summary>
  /// <paramref name="count"/> lights as <see cref="Room"/> spreads them, standing in a
  /// spiral out from the middle of the room, so there is room to move across.
  /// </summary>
  internal void StandingRoom(int count) {
    this.Room(count);
    this.Lights = [.. this.Lights.Select((light, index) => {
      double radius = 0.2 + (0.8 * light.At);

      return light with { Position = new LightPosition(radius * Math.Cos(index * 2.4), radius * Math.Sin(index * 2.4), 0) };
    })];
  }

  /// <summary>
  /// Plays the steps in order and returns one line per frame: the time in milliseconds,
  /// the room's shared colour and then each light's colour.
  /// </summary>
  internal IReadOnlyList<string> Play(IEnumerable<ReplayStep> steps) {
    ArgumentNullException.ThrowIfNull(steps);

    List<string> frames = [];
    foreach(ReplayStep step in steps) {
      double behind = step.AtMicros - this.Clock.NowMicros;
      if(behind > 0) {
        // Ticks are tenths of a microsecond, so a whole number of microseconds is exact.
        this.Clock.Advance(TimeSpan.FromTicks((long)Math.Round(behind * 10)));
      }

      step.Act?.Invoke(this);
      this.Heard.Bands = step.Heard;
      foreach(BeatEvent beat in step.Beats) {
        this.Engine.OnBeat(beat);
      }

      frames.Add(this.Render(step.AtMicros));
    }

    return frames;
  }

  private string Render(double atMicros) {
    Span<HueColor> colors = new HueColor[this.Lights.Length];
    HueColor shared = this.Engine.Render(this.Lights, colors);

    StringBuilder line = new StringBuilder();
    line.Append(((long)Math.Round(atMicros / 1000)).ToString(CultureInfo.InvariantCulture).PadLeft(6)).Append(" | ");
    Append(line, shared);
    foreach(HueColor color in colors) {
      line.Append(" | ");
      Append(line, color);
    }

    return line.ToString();
  }

  /// <summary>
  /// Six decimals, which is a millionth of full brightness: far finer than any bulb can
  /// show, and coarse enough that two machines whose last bit of a transcendental
  /// function differs still agree on every digit but the one at a rounding boundary.
  /// </summary>
  private static void Append(StringBuilder line, HueColor color) {
    line
      .Append(color.R.ToString("F6", CultureInfo.InvariantCulture)).Append(' ')
      .Append(color.G.ToString("F6", CultureInfo.InvariantCulture)).Append(' ')
      .Append(color.B.ToString("F6", CultureInfo.InvariantCulture));
  }
}
