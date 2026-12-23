using Flux.Beat;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Flux.Audio;

/// <summary>Where replayed audio goes: the same place a capture device's does.</summary>
internal interface IReplaySink {
  /// <summary>The recording is loaded and stands in for a device from now on.</summary>
  void Open(string name, int sampleRate);

  /// <summary>The recording could not be read.</summary>
  void Fail(string name);

  /// <summary>Mono 32-bit float samples, as bytes, following on from the last ones.</summary>
  void Feed(ReadOnlySpan<byte> pcm);

  /// <summary>What comes next does not follow on: nothing may analyze across the two.</summary>
  void Restart();
}

/// <summary>Plays a recording on a sound output. A seam, so the pacing is tested without one.</summary>
internal interface IReplaySpeaker {
  /// <summary>Starts sounding at a sample, or returns null when there is no output to do it on.</summary>
  IReplayPlayback? Play(string path, long fromSample);
}

/// <summary>One run of sound, from a start to the next pause or jump.</summary>
internal interface IReplayPlayback: IDisposable {
  /// <summary>Seconds heard since the start, or null once the output has stopped working.</summary>
  double? PlayedSeconds { get; }
}

/// <summary>
/// Feeds a recording to the analyzer at the speed it was played, and sounds it.
///
/// Two clocks could lead. The sound output's does when there is one: the samples fed are
/// the ones it reports as heard, so the lights cannot drift from the sound however far the
/// card's crystal is from the PC's, and its buffering is accounted for. With no output, or
/// one that stops, the monotonic clock leads. Either way what is due is computed from an
/// absolute start, never accumulated, and handed over in ten millisecond blocks as a
/// capture device would, so the analyzer sees what it sees live.
///
/// Commands arrive on socket threads and are applied by the thread that feeds.
/// </summary>
internal sealed class AudioReplay: IAudioReplay {
  /// <summary>Further behind than this, the samples are skipped rather than fed in one burst.</summary>
  private const double MaxBacklogSeconds = 0.25;

  /// <summary>How long an output may report no progress before it is given up on.</summary>
  private const double StallMicros = 1_000_000;

  private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(5);

  private readonly IMonotonicClock clock;
  private readonly IReplaySpeaker speaker;
  private readonly ILogger<AudioReplay> log;
  private readonly string? path;
  private readonly ConcurrentQueue<Command> commands = new();

  private ReplayStatus? status;

  // Everything below is the feeding thread's alone.
  private IReplaySink? sink;
  private WaveRecording? recording;
  private IReplayPlayback? playback;
  private float[] block = [];
  private long position;
  private bool playing;
  private long startSample;
  private double startMicros;
  private long heard;
  private double heardMovedMicros;

  public AudioReplay(
    IOptions<AudioOptions> options,
    IMonotonicClock clock,
    IReplaySpeaker speaker,
    ILogger<AudioReplay> log) {
    ArgumentNullException.ThrowIfNull(options);

    this.path = options.Value.ReplayAudioPath;
    this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
    this.speaker = speaker ?? throw new ArgumentNullException(nameof(speaker));
    this.log = log ?? throw new ArgumentNullException(nameof(log));
  }

  /// <summary>Whether a recording is to stand in for the capture device.</summary>
  public bool Configured => this.path is { Length: > 0 };

  /// <inheritdoc/>
  public ReplayStatus? Status => Volatile.Read(ref this.status);

  /// <inheritdoc/>
  public void SetPlaying(bool playing) {
    if(this.Status is not null) {
      this.commands.Enqueue(new Command(playing, null));
    }
  }

  /// <inheritdoc/>
  public bool TrySeek(double seconds) {
    if(this.Status is not ReplayStatus now || !(seconds >= 0 && seconds < now.DurationSeconds)) {
      return false;
    }

    this.commands.Enqueue(new Command(null, seconds));

    return true;
  }

  /// <summary>Loads the recording and feeds it until the host stops.</summary>
  public async Task RunAsync(IReplaySink target, CancellationToken stoppingToken) {
    if(!this.TryLoad(target)) {
      return;
    }

    try {
      using PeriodicTimer timer = new PeriodicTimer(Tick);

      while(await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false)) {
        this.Step();
      }
    } finally {
      this.Close();
    }
  }

  /// <summary>Opens the file, paused at its start. Internal, like <see cref="Step"/>, for the tests.</summary>
  internal bool TryLoad(IReplaySink target) {
    ArgumentNullException.ThrowIfNull(target);

    if(this.path is not { Length: > 0 } file) {
      return false;
    }

    string name = $"Replay: {Path.GetFileName(file)}";

    try {
      this.recording = WaveRecording.Open(file);

      // A rate under a hundred would make the block empty and the feed loop endless.
      if(this.recording.Length == 0 || this.recording.SampleRate < 100) {
        throw new InvalidDataException($"{file} holds no audio.");
      }
    } catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
      this.Close();
      this.log.LogError(ex, "Cannot replay {Path}. No audio is captured either: fix Audio:ReplayAudioPath or remove it.", file);
      target.Fail(name);

      return false;
    }

    this.sink = target;
    this.block = new float[this.recording.SampleRate / 100];
    target.Open(name, this.recording.SampleRate);
    this.Publish();

    this.log.LogInformation(
      "Replaying {Path}: {Seconds:F0} s at {SampleRate} Hz, paused. Press play on the page.",
      file,
      this.recording.Length / (double)this.recording.SampleRate,
      this.recording.SampleRate);

    return true;
  }

  /// <summary>One turn: the commands that arrived, then every block that has become due.</summary>
  internal void Step() {
    if(this.recording is not WaveRecording file || this.sink is not IReplaySink target) {
      return;
    }

    while(this.commands.TryDequeue(out Command command)) {
      this.Apply(command, file, target);
    }

    if(this.playing) {
      try {
        this.Feed(file, target);
      } catch(IOException ex) {
        // A stick pulled out or a share gone. Paused rather than ended, so the page says
        // it is not playing and pressing play tries again.
        this.playing = false;
        this.StopSound();
        this.log.LogError(ex, "The recording could not be read any further, so the replay is paused.");
      }
    }

    this.Publish();
  }

  internal void Close() {
    this.StopSound();
    this.recording?.Dispose();
    this.recording = null;
  }

  private void Apply(Command command, WaveRecording file, IReplaySink target) {
    if(command.Seconds is double seconds) {
      this.StopSound();
      this.position = Math.Min((long)(seconds * file.SampleRate), file.Length);
      target.Restart();

      if(this.playing) {
        this.Start(file);
      }
    } else if(command.Playing == true && !this.playing) {
      if(this.position >= file.Length) {
        this.position = 0;
        target.Restart();
      }

      this.playing = true;
      this.Start(file);
    } else if(command.Playing == false) {
      this.playing = false;
      this.StopSound();
    }
  }

  /// <summary>Starts both clocks at the current position; the output's leads if it starts.</summary>
  private void Start(WaveRecording file) {
    // Opening an output takes long enough to matter, so the clock is read after it.
    this.playback = this.speaker.Play(this.path!, this.position); // Configured, or nothing loaded.
    this.startSample = this.position;
    this.startMicros = this.clock.NowMicros;
    this.heard = this.position;
    this.heardMovedMicros = this.startMicros;
  }

  private void Feed(WaveRecording file, IReplaySink target) {
    long due = this.Due(file.SampleRate);

    if(due - this.position > MaxBacklogSeconds * file.SampleRate) {
      this.log.LogWarning("The replay fell behind and skipped ahead.");
      this.position = Math.Min(due, file.Length);
      target.Restart();
    }

    while(this.position < file.Length) {
      int count = (int)Math.Min(this.block.Length, file.Length - this.position);
      if(this.position + count > due) {
        return;
      }

      file.Read(this.position, this.block.AsSpan(0, count));
      this.position += count;
      target.Feed(MemoryMarshal.AsBytes(this.block.AsSpan(0, count)));
    }

    this.playing = false;
    this.StopSound();
    this.log.LogInformation("The replay reached its end.");
  }

  /// <summary>The sample the recording should have reached by now.</summary>
  private long Due(int rate) {
    double now = this.clock.NowMicros;

    if(this.playback is IReplayPlayback sound) {
      if(sound.PlayedSeconds is double seconds) {
        long reached = this.startSample + (long)(seconds * rate);
        if(reached > this.heard) {
          this.heard = reached;
          this.heardMovedMicros = now;
        }

        if(now - this.heardMovedMicros < StallMicros) {
          return this.heard;
        }
      }

      this.log.LogWarning("The sound output stopped. The replay goes on without sound until it is paused or moved.");
      this.StopSound();
      this.startSample = this.position;
      this.startMicros = now;
    }

    return this.startSample + (long)((now - this.startMicros) * rate / 1_000_000.0);
  }

  private void StopSound() {
    this.playback?.Dispose();
    this.playback = null;
  }

  private void Publish() {
    if(this.recording is not WaveRecording file) {
      return;
    }

    double at = Math.Floor(this.position * 10.0 / file.SampleRate) / 10.0;
    double length = Math.Floor(file.Length * 10.0 / file.SampleRate) / 10.0;

    if(this.status is not ReplayStatus last || last.PositionSeconds != at || last.Playing != this.playing) {
      Volatile.Write(ref this.status, new ReplayStatus(at, length, this.playing));
    }
  }

  private readonly record struct Command(bool? Playing, double? Seconds);
}
