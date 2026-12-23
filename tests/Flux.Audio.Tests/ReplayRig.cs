using Flux.Beat.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Runtime.InteropServices;

namespace Flux.Audio.Tests;

/// <summary>A recording in the temp folder whose every sample is its own index, so order shows.</summary>
internal sealed class TempRecording: IDisposable {
  public const int Rate = 1_000;

  public TempRecording(int samples, int rate = Rate) {
    this.Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"flux-replay-{Guid.NewGuid():N}.wav");

    float[] ramp = new float[samples];
    for(int index = 0; index < ramp.Length; index++) {
      ramp[index] = index;
    }

    using WaveFile file = new WaveFile(File.Create(this.Path), rate);
    file.Write(ramp);
  }

  public string Path { get; }

  public void Dispose() {
    File.Delete(this.Path);
  }
}

internal sealed class FakeSink: IReplaySink {
  public List<float> Fed { get; } = [];

  public List<int> Blocks { get; } = [];

  public int Restarts { get; private set; }

  public string? Opened { get; private set; }

  public string? Failed { get; private set; }

  public void Open(string name, int sampleRate) {
    this.Opened = name;
  }

  public void Fail(string name) {
    this.Failed = name;
  }

  public void Feed(ReadOnlySpan<byte> pcm) {
    ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(pcm);
    this.Blocks.Add(samples.Length);
    this.Fed.AddRange(samples);
  }

  public void Restart() {
    this.Restarts++;
  }
}

/// <summary>An output whose position the test sets; absent until <see cref="Present"/>.</summary>
internal sealed class FakeSpeaker: IReplaySpeaker {
  public bool Present { get; set; }

  public List<long> Starts { get; } = [];

  public FakePlayback? Latest { get; private set; }

  public IReplayPlayback? Play(string path, long fromSample) {
    if(!this.Present) {
      return null;
    }

    this.Starts.Add(fromSample);
    this.Latest = new FakePlayback();

    return this.Latest;
  }
}

internal sealed class FakePlayback: IReplayPlayback {
  public double? PlayedSeconds { get; set; } = 0;

  public bool Disposed { get; private set; }

  public void Dispose() {
    this.Disposed = true;
  }
}

internal sealed class ReplayRig: IDisposable {
  public ReplayRig(string? path) {
    this.Replay = new AudioReplay(
      Options.Create(new AudioOptions { ReplayAudioPath = path }),
      this.Clock,
      this.Speaker,
      NullLogger<AudioReplay>.Instance);
  }

  public FakeClock Clock { get; } = new FakeClock();

  public FakeSpeaker Speaker { get; } = new FakeSpeaker();

  public FakeSink Sink { get; } = new FakeSink();

  public AudioReplay Replay { get; }

  public void Run(int milliseconds) {
    this.Clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
    this.Replay.Step();
  }

  /// <summary>Steps every five milliseconds, as the running loop does.</summary>
  public void RunFor(int milliseconds) {
    for(int passed = 0; passed < milliseconds; passed += 5) {
      this.Run(5);
    }
  }

  public void Play() {
    this.Replay.SetPlaying(true);
    this.Replay.Step();
  }

  /// <summary>Lets go of the file, which the running loop does when the host stops.</summary>
  public void Dispose() {
    this.Replay.Close();
  }
}
