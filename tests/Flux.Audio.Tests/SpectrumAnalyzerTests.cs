using Flux.Beat;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Flux.Audio.Tests;

/// <summary>
/// A signal generator standing in for a sound card.
///
/// Every window it hands out is identical, which is exactly what a calibration test
/// wants: the analyzer's smoothing then converges on the true magnitude instead of
/// chasing a moving one, so an assertion about a level is an assertion about the
/// scaling rather than about how long the test waited.
/// </summary>
internal sealed class ToneSamples: IAudioSamples {
  public int SampleRate { get; set; } = 48_000;

  public double Amplitude { get; set; }

  public double Frequency { get; set; }

  public bool Delivering { get; set; } = true;

  public int Epoch { get; set; }

  public bool TryReadLatest(Span<float> destination) {
    if(!this.Delivering || this.SampleRate <= 0) {
      return false;
    }

    for(int index = 0; index < destination.Length; index++) {
      destination[index] = (float)(this.Amplitude
        * Math.Sin(2.0 * Math.PI * this.Frequency * index / this.SampleRate));
    }

    return true;
  }
}

/// <summary>A band count somebody can move while the analyzer is running.</summary>
internal sealed class FixedBands: ISpectrumBands {
  public FixedBands(int count) {
    this.Count = count;
  }

  public int Count { get; set; }
}

public class SpectrumAnalyzerTests {
  /// <summary>
  /// Bin 43 at 48 kHz over 2048 samples, which is 1007.8125 Hz exactly. A bin
  /// centre, so a Hann window puts the whole amplitude in that one bin rather than
  /// spreading it over its neighbours: the point of the test is the scaling, not
  /// the leakage.
  /// </summary>
  private const double ToneHz = 43 * 48_000.0 / AudioConstants.FftSize;

  /// <summary>
  /// The column bin 43 lands in: 71 of 128, spanning about 977 to 1026 Hz.
  ///
  /// Hardcoded rather than derived from the spacing, so that a change to
  /// <see cref="AudioConstants.DisplayBins"/> or to either display edge fails here
  /// instead of quietly moving the picture. It was 35 of 64.
  /// </summary>
  private const int ToneColumn = 71;

  /// <summary>
  /// A tone at the middle of the decibel window, which is the only level worth
  /// calibrating a magnitude scale against: near the top of the window everything
  /// clamps to 255, and near the bottom everything reads 0, so a scaling that was
  /// out by a factor of two would look perfect at either end.
  ///
  /// Derived from the window rather than written down as a level, because the
  /// window has moved once already. The claim being tested is a relationship - the
  /// middle of the window reads the middle of the byte range - and a hardcoded
  /// amplitude turns it into a coincidence that has to be re-derived by hand every
  /// time <see cref="AudioConstants.SpectrumMaxDb"/> is revisited.
  /// </summary>
  private static readonly double MidWindowTone = Math.Pow(
    10.0,
    (AudioConstants.SpectrumMinDb + AudioConstants.SpectrumMaxDb) / 2.0 / 20.0);

  private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

  [Fact]
  public async Task FiresFramesOnItsOwnThread() {
    // The test the whole IAudioSamples seam exists for. Phase 1's beat scheduler
    // shipped a loop that resynced to the next deadline whenever it woke up late,
    // which meant it fired nothing at all, and every unit test of its arithmetic
    // passed. Only running the real thread finds that.
    ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = ToneHz };
    SpectrumAnalyzer analyzer = Build(source);

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      Assert.True(
        await WaitUntil(() => analyzer.Frames >= 20, Patience),
        $"The analyzer produced {analyzer.Frames} frames, so its frame loop is not firing.");

      // A ceiling as well as a floor, and the ceiling is the interesting half: a
      // loop that catches up after a late frame would produce two frames from one
      // window of audio, and the second would measure a change the music never
      // made. The floor is deliberately far below 60 because nothing here raises the
      // system timer resolution, which the host does and a test host does not.
      Assert.True(
        await WaitUntil(() => analyzer.Fps > 0, Patience),
        "The analyzer never reported a frame rate.");
      Assert.InRange(analyzer.Fps, 15, AudioConstants.FrameRateHz * 1.2);
    } finally {
      await Stop(analyzer);
    }
  }

  [Fact]
  public async Task ReadsAToneAtTheLevelTheScalePromises() {
    // This is what pins SpectrumAnalyzer.MagnitudeScale, and through it the Hann
    // normalization and the transform's own scaling convention. If any of the three
    // changes, every threshold in AudioConstants silently moves with it, because
    // they are all numbers on this byte scale. A test is the only thing standing
    // between that and a detector that is merely slightly deaf.
    ToneSamples source = new ToneSamples { Amplitude = MidWindowTone, Frequency = ToneHz };
    SpectrumAnalyzer analyzer = Build(source);

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      // Enough frames for the smoothing to have converged: 0.8 to the fortieth is
      // about one part in eight thousand, well under a single byte step.
      Assert.True(
        await WaitUntil(() => analyzer.Frames >= 40, Patience),
        "The analyzer did not produce enough frames to have settled.");

      SpectrumFrame frame = Assert.IsType<SpectrumFrame>(analyzer.Latest);

      Assert.Equal(48_000, frame.SampleRate);
      Assert.Equal(AudioConstants.DisplayBins, frame.Bins.Length);
      Assert.InRange(frame.Bins[ToneColumn], 125, 131);

      // The tone is at 1008 Hz, which is inside the high band and nowhere near the
      // kick band. A leak into the kick band is worth failing on: it would be
      // spectral energy the detector triggers on, arriving from a frequency that has
      // nothing to do with a kick drum.
      Assert.True(frame.Highs > frame.Kick, "The tone did not land in the band it belongs to.");
      Assert.InRange(frame.Kick, 0, 0.001);
    } finally {
      await Stop(analyzer);
    }
  }

  /// <summary>
  /// The hat band hears a tone inside it and not one outside it. A 10 kHz tone has to
  /// read tens of decibels over the 1 kHz tone the other tests use, or the lights are
  /// finding hats in a band that is not listening to them.
  /// </summary>
  [Fact]
  public async Task MeasuresTheHatBandFromTonesInsideIt() {
    async Task<double> HatsFor(double hertz) {
      ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = hertz };
      SpectrumAnalyzer analyzer = Build(source);

      await analyzer.StartAsync(TestContext.Current.CancellationToken);

      try {
        Assert.True(await WaitUntil(() => analyzer.Frames >= 5, Patience), "The analyzer produced no frames.");

        return Assert.IsType<SpectrumFrame>(analyzer.Latest).HatsDb;
      } finally {
        await Stop(analyzer);
      }
    }

    double inside = await HatsFor(10_000);
    double outside = await HatsFor(ToneHz);

    Assert.True(inside - outside > 40, $"A 10 kHz tone read {inside:F1} dB in the hat band and a 1 kHz one {outside:F1} dB.");
  }

  /// <summary>
  /// The sub band hears a tone inside it and not one outside it, on the same terms as the
  /// hat band: a 60 Hz tone tens of decibels over the 1 kHz one.
  /// </summary>
  [Fact]
  public async Task MeasuresTheSubBandFromTonesInsideIt() {
    async Task<double> SubFor(double hertz) {
      ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = hertz };
      SpectrumAnalyzer analyzer = Build(source);

      await analyzer.StartAsync(TestContext.Current.CancellationToken);

      try {
        Assert.True(await WaitUntil(() => analyzer.Frames >= 5, Patience), "The analyzer produced no frames.");

        return Assert.IsType<SpectrumFrame>(analyzer.Latest).SubDb;
      } finally {
        await Stop(analyzer);
      }
    }

    double inside = await SubFor(60);
    double outside = await SubFor(ToneHz);

    Assert.True(inside - outside > 40, $"A 60 Hz tone read {inside:F1} dB in the sub band and a 1 kHz one {outside:F1} dB.");
  }

  /// <summary>
  /// The snare band hears a tone inside it, and neither one from a kick's click below it nor
  /// one from a hat above it.
  /// </summary>
  [Fact]
  public async Task MeasuresTheSnareBandFromTonesInsideIt() {
    async Task<double> SnareFor(double hertz) {
      ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = hertz };
      SpectrumAnalyzer analyzer = Build(source);

      await analyzer.StartAsync(TestContext.Current.CancellationToken);

      try {
        Assert.True(await WaitUntil(() => analyzer.Frames >= 5, Patience), "The analyzer produced no frames.");

        return Assert.IsType<SpectrumFrame>(analyzer.Latest).SnareDb;
      } finally {
        await Stop(analyzer);
      }
    }

    double inside = await SnareFor(2_500);

    foreach(double outside in (double[])[ToneHz, 8_000]) {
      double read = await SnareFor(outside);
      Assert.True(inside - read > 40, $"A 2.5 kHz tone read {inside:F1} dB in the snare band and one at {outside} Hz {read:F1} dB.");
    }
  }

  [Fact]
  public async Task ProducesTheNumberOfColumnsItWasAskedFor() {
    // The claim the whole ISpectrumBands seam exists to make, and the one that was
    // false for an evening: the count reached the server, was stored, was echoed to
    // every page and moved every control, while the analyzer went on producing the
    // ceiling because a factory lambda had skipped an optional argument. Asserted
    // through a produced frame rather than through the field, because the field was
    // never the thing that was wrong.
    ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = ToneHz };
    FixedBands bands = new FixedBands(32);
    SpectrumAnalyzer analyzer = Build(source, bands);

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      Assert.True(await WaitUntil(() => analyzer.Latest is not null, Patience), "Nothing was ever analyzed.");
      Assert.Equal(32, Assert.IsType<SpectrumFrame>(analyzer.Latest).Bins.Length);

      // And it is read per frame rather than cached, which is the point of it being an
      // interface: somebody is dragging a slider while the music plays.
      bands.Count = 96;

      Assert.True(
        await WaitUntil(() => analyzer.Latest?.Bins.Length == 96, Patience),
        "The analyzer kept its old column count after the setting moved.");
    } finally {
      await Stop(analyzer);
    }
  }

  [Fact]
  public async Task ProducesTheCeilingWithNobodyToAsk() {
    // A host with no web layer - a recorder, a console build - has no opinion about the
    // count and should get the whole picture rather than a default somebody guessed.
    ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = ToneHz };
    SpectrumAnalyzer analyzer = Build(source);

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      Assert.True(await WaitUntil(() => analyzer.Latest is not null, Patience), "Nothing was ever analyzed.");
      Assert.Equal(AudioConstants.DisplayBins, Assert.IsType<SpectrumFrame>(analyzer.Latest).Bins.Length);
    } finally {
      await Stop(analyzer);
    }
  }

  [Fact]
  public async Task ForgetsTheSpectrumWhenAudioStops() {
    // A spectrum frozen at the last thing it heard is the most misleading picture a
    // visualizer can draw, because it looks like music. Null is the honest answer
    // and the page can say so.
    ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = ToneHz };
    SpectrumAnalyzer analyzer = Build(source);

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      Assert.True(await WaitUntil(() => analyzer.Latest is not null, Patience), "Nothing was ever analyzed.");

      source.Delivering = false;

      Assert.True(
        await WaitUntil(() => analyzer.Latest is null, Patience),
        "The analyzer kept publishing a spectrum after the audio stopped.");
    } finally {
      await Stop(analyzer);
    }
  }

  [Fact]
  public async Task StartsANewGenerationWhenAudioResumes() {
    // The generation is how the detector's side of the join learns the smoothing
    // was cleared: a device switch refills the capture buffer faster than any
    // timestamp test can safely call a break, so the frames themselves have to say
    // they belong to a new run of audio.
    ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = ToneHz };
    SpectrumAnalyzer analyzer = Build(source);

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      Assert.True(await WaitUntil(() => analyzer.Latest is not null, Patience), "Nothing was ever analyzed.");
      int before = Assert.IsType<SpectrumFrame>(analyzer.Latest).Generation;

      source.Delivering = false;
      Assert.True(
        await WaitUntil(() => analyzer.Latest is null, Patience),
        "The spectrum was never forgotten.");

      source.Delivering = true;
      Assert.True(await WaitUntil(() => analyzer.Latest is not null, Patience), "Analysis never resumed.");

      // Exactly one generation, however many idle polls the silence covered: a
      // run of audio only ends once.
      Assert.Equal(before + 1, Assert.IsType<SpectrumFrame>(analyzer.Latest).Generation);
    } finally {
      await Stop(analyzer);
    }
  }

  [Fact]
  public async Task KeepsRunningWhenAHandlerThrows() {
    // The visualizer is fed from this thread too, and it is the instrument the
    // detector is judged with. One bad subscriber must not take it down.
    ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = ToneHz };
    SpectrumAnalyzer analyzer = Build(source);

    analyzer.Analyzed += _ => throw new InvalidOperationException("A handler misbehaving on purpose.");

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      Assert.True(
        await WaitUntil(() => analyzer.Frames >= 10, Patience),
        "A throwing handler stopped the analyzer thread.");
    } finally {
      await Stop(analyzer);
    }
  }

  [Fact]
  public async Task HandsEveryPublishedFrameToItsHandlers() {
    ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = ToneHz };
    SpectrumAnalyzer analyzer = Build(source);

    // Counted with an interlocked increment because the writer is the analyzer
    // thread and the reader is this one.
    int seen = 0;
    analyzer.Analyzed += _ => Interlocked.Increment(ref seen);

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      Assert.True(await WaitUntil(() => Volatile.Read(ref seen) >= 10, Patience), "The handler was never called.");
    } finally {
      await Stop(analyzer);
    }

    // Compared after the thread has stopped, so the two numbers cannot be read a
    // frame apart. The detector is driven from this event, so a frame that reached
    // the slot and not the handler is a frame the detector never hears.
    Assert.Equal(analyzer.Frames, seen);
  }

  [Fact]
  public async Task StartsANewGenerationWhenTheEpochChangesThoughTheBufferNeverRanEmpty() {
    // A jump in a replay can refill the buffer between two frames, and the detector must not
    // carry its history across it.
    ToneSamples source = new ToneSamples { Amplitude = 0.5, Frequency = ToneHz };
    SpectrumAnalyzer analyzer = Build(source);

    await analyzer.StartAsync(TestContext.Current.CancellationToken);

    try {
      Assert.True(await WaitUntil(() => analyzer.Latest is not null, Patience), "No frame arrived.");
      int before = analyzer.Latest!.Generation;

      source.Epoch++;

      Assert.True(
        await WaitUntil(() => analyzer.Latest?.Generation == before + 1, Patience),
        "The jump did not start a new generation.");
    } finally {
      await Stop(analyzer);
    }
  }

  /// <summary>
  /// A default is fine on a test helper, where every call site is visible and named -
  /// unlike the constructor itself, where one silently skipped an argument.
  /// </summary>
  private static SpectrumAnalyzer Build(IAudioSamples source, ISpectrumBands? bands = null) {
    return new SpectrumAnalyzer(source, new MonotonicClock(), NullLogger<SpectrumAnalyzer>.Instance, bands);
  }

  private static async Task Stop(SpectrumAnalyzer analyzer) {
    await analyzer.StopAsync(CancellationToken.None);
    analyzer.Dispose();
  }

  private static async Task<bool> WaitUntil(Func<bool> condition, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;

    while(DateTime.UtcNow < deadline) {
      if(condition()) {
        return true;
      }

      await Task.Delay(20, CancellationToken.None);
    }

    return condition();
  }
}
