namespace Flux.Audio;

// A recording entering where a device session does: the same ring buffer, meter and tap, so
// nothing downstream can tell the two apart.
public sealed partial class AudioCaptureService: IReplaySink {
  private static readonly PcmFormat ReplayFormat = new PcmFormat(Channels: 1, BitsPerSample: 32, IsFloat: true);

  private float[] replayScratch = [];
  private int epoch;

  /// <summary>Counts the jumps in a replay. See <see cref="IAudioSamples.Epoch"/>.</summary>
  public int Epoch => Volatile.Read(ref this.epoch);

  void IReplaySink.Open(string name, int sampleRate) {
    AudioDevice device = new AudioDevice("replay", name, AudioDeviceKind.Capture);

    lock(this.statusGate) {
      this.devices = [device];
      this.wanted = device;
      this.open = device;
      this.sampleRate = sampleRate;
    }
  }

  void IReplaySink.Fail(string name) {
    AudioDevice device = new AudioDevice("replay", name, AudioDeviceKind.Capture);

    lock(this.statusGate) {
      this.devices = [device];
      this.wanted = device;
      this.failed = true;
    }
  }

  void IReplaySink.Feed(ReadOnlySpan<byte> pcm) {
    int frames = pcm.Length / ReplayFormat.BytesPerFrame;
    if(this.replayScratch.Length < frames) {
      this.replayScratch = new float[frames];
    }

    Span<float> mono = this.replayScratch.AsSpan(0, frames);
    PcmBlock block = PcmDownmix.ToMono(pcm, ReplayFormat, mono);

    this.ring.Write(mono[..block.Frames]);
    this.meter.Add(block);
    this.tap.Write(mono[..block.Frames], this.SampleRate);
  }

  void IReplaySink.Restart() {
    this.ring.Reset();
    this.meter.Reset();

    // Last, so that whoever sees the new number also sees the emptied buffer.
    Interlocked.Increment(ref this.epoch);
  }
}
