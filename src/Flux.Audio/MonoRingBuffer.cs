using Flux.Beat;

namespace Flux.Audio;

/// <summary>
/// The handover between the capture callback and the analyzer: the most recent
/// mono samples, overwritten in place.
///
/// A ring and not a queue, because the two ends may disagree about speed. The
/// callback must never wait - a blocked WASAPI callback is a glitch in someone's
/// audio - and an analyzer that fell behind wants the newest audio, not a backlog
/// of stale audio. Dropping the oldest is the trade the socket queue makes too.
///
/// The lock is deliberate rather than lock-free: it is held for a couple of memory
/// copies between exactly two threads at 100 Hz and 60 Hz, so it is effectively
/// never contended, and a torn read of an audio buffer is a bug nobody wants.
/// </summary>
internal sealed class MonoRingBuffer {
  private readonly Lock gate = new();
  private readonly float[] samples;

  /// <summary>
  /// How long the buffer may go without a block before what it holds stops counting
  /// as audio. A loopback endpoint delivers nothing at all while no program plays,
  /// so silence is only visible as time.
  ///
  /// Flux's own number. It is the window <see cref="AudioMeter"/> calls no data
  /// after, several times the 100 ms buffer a device is opened with, so late blocks
  /// do not reach it, and short enough for the picture to clear within half a
  /// second.
  /// </summary>
  private const double StalledAfterMicros = 250_000;

  /// <summary>Where the next sample goes; the oldest kept sample is here too.</summary>
  private int next;

  private long written;

  /// <summary>Samples since the last reset or stall: what a window may be read from.</summary>
  private long unbroken;

  private double lastWriteMicros;
  private readonly IMonotonicClock clock;

  public MonoRingBuffer(int capacity, IMonotonicClock clock) {
    ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);

    this.samples = new float[capacity];
    this.clock = clock;
  }

  /// <summary>How many samples the buffer holds at most.</summary>
  public int Capacity => this.samples.Length;

  /// <summary>
  /// Every sample ever offered, including those since overwritten. A counter for
  /// the diagnostics row.
  /// </summary>
  public long Written {
    get {
      lock(this.gate) {
        return this.written;
      }
    }
  }

  /// <summary>
  /// Appends samples, keeping only the newest <see cref="Capacity"/> of them.
  /// </summary>
  public void Write(ReadOnlySpan<float> block) {
    lock(this.gate) {
      // A window reaching back past a stall would splice two stretches of audio,
      // and the detector would call the join a beat.
      if(this.Stalled()) {
        this.unbroken = 0;
      }

      this.lastWriteMicros = this.clock.NowMicros;

      // A block larger than the whole buffer can only contribute its tail. This
      // does not happen at any sane buffer size, and handling it here is cheaper
      // than a caller having to know the capacity.
      ReadOnlySpan<float> tail = block.Length <= this.samples.Length
        ? block
        : block[^this.samples.Length..];

      int untilWrap = Math.Min(tail.Length, this.samples.Length - this.next);
      tail[..untilWrap].CopyTo(this.samples.AsSpan(this.next));
      if(untilWrap < tail.Length) {
        tail[untilWrap..].CopyTo(this.samples.AsSpan(0));
      }

      this.next = (this.next + tail.Length) % this.samples.Length;

      // Counts what was offered, not what was kept: this is "how much audio has
      // been captured", which is the question both callers actually ask.
      this.written += block.Length;
      this.unbroken += block.Length;
    }
  }

  /// <summary>
  /// Copies the newest samples, oldest first, filling
  /// <paramref name="destination"/> exactly.
  /// </summary>
  /// <returns>
  /// False when fewer samples than that have arrived without a break, when none
  /// have arrived lately, or when more were asked for than the buffer can hold.
  /// Nothing is copied in that case: a
  /// partially filled FFT window is a window with a step change in it, and the
  /// spectrum of a step change is a smear across every band that looks exactly
  /// like a snare.
  /// </returns>
  public bool CopyLatest(Span<float> destination) {
    lock(this.gate) {
      if(destination.Length > this.samples.Length || this.unbroken < destination.Length || this.Stalled()) {
        return false;
      }

      int start = ((this.next - destination.Length) % this.samples.Length + this.samples.Length)
        % this.samples.Length;
      int untilWrap = Math.Min(destination.Length, this.samples.Length - start);

      this.samples.AsSpan(start, untilWrap).CopyTo(destination);
      if(untilWrap < destination.Length) {
        this.samples.AsSpan(0, destination.Length - untilWrap).CopyTo(destination[untilWrap..]);
      }

      return true;
    }
  }

  /// <summary>
  /// Forgets everything, for a switch to a different device.
  ///
  /// The counter goes with the samples, so the analyzer waits for a full window of
  /// the new device rather than reading one built from two: audio spliced from two
  /// devices has a discontinuity in it, and the detector would call that a beat.
  /// </summary>
  public void Reset() {
    lock(this.gate) {
      Array.Clear(this.samples);
      this.next = 0;
      this.written = 0;
      this.unbroken = 0;
    }
  }

  private bool Stalled() {
    return this.clock.NowMicros - this.lastWriteMicros > StalledAfterMicros;
  }
}
