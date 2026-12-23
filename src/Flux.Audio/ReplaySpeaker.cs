using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Runtime.InteropServices;

namespace Flux.Audio;

/// <summary>
/// Sounds a recording on Windows' default output.
///
/// A new output for every start, rather than one that is paused and moved: WASAPI keeps
/// what was already buffered across a pause, and its position count cannot be rewound, so
/// a fresh one is what makes "heard since the start" mean exactly that.
/// </summary>
internal sealed class ReplaySpeaker: IReplaySpeaker {
  private const int LatencyMillis = 100;

  private readonly ILogger<ReplaySpeaker> log;

  public ReplaySpeaker(ILogger<ReplaySpeaker> log) {
    this.log = log ?? throw new ArgumentNullException(nameof(log));
  }

  public IReplayPlayback? Play(string path, long fromSample) {
    WaveRecording? recording = null;
    WasapiOut? output = null;

    try {
      recording = WaveRecording.Open(path);
      output = new WasapiOut(AudioClientShareMode.Shared, useEventSync: true, LatencyMillis);
      output.Init(new Source(recording, fromSample));
      output.Play();

      return new Playback(output, recording, this.log);
    } catch(Exception ex) when(AudioDeviceErrors.Covers(ex)) {
      this.log.LogWarning(ex, "Could not play the replay's sound. It goes on without.");
      output?.Dispose();
      recording?.Dispose();

      return null;
    }
  }

  /// <summary>
  /// The recording as NAudio pulls it, on its playback thread. Silence past the end, so the
  /// output keeps counting until the feed has seen the last sample heard.
  /// </summary>
  private sealed class Source: IWaveProvider {
    private readonly WaveRecording recording;
    private long position;

    public Source(WaveRecording recording, long position) {
      this.recording = recording;
      this.position = position;
      this.WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(recording.SampleRate, 1);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(byte[] buffer, int offset, int count) {
      Span<float> samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
      int read = this.recording.Read(this.position, samples);

      samples[read..].Clear();
      this.position += read;

      return count;
    }
  }

  private sealed class Playback: IReplayPlayback {
    private readonly WasapiOut output;
    private readonly WaveRecording recording;
    private readonly ILogger log;

    public Playback(WasapiOut output, WaveRecording recording, ILogger log) {
      this.output = output;
      this.recording = recording;
      this.log = log;
    }

    public double? PlayedSeconds {
      get {
        try {
          return this.output.PlaybackState == PlaybackState.Playing
            ? this.output.GetPosition() / (double)this.output.OutputWaveFormat.AverageBytesPerSecond
            : null;
        } catch(Exception ex) when(AudioDeviceErrors.Covers(ex)) {
          this.log.LogDebug(ex, "The replay's output gave no position.");
          return null;
        }
      }
    }

    public void Dispose() {
      try {
        this.output.Dispose();
      } catch(Exception ex) when(AudioDeviceErrors.Covers(ex)) {
        this.log.LogDebug(ex, "Stopping the replay's sound failed.");
      }

      this.recording.Dispose();
    }
  }
}
