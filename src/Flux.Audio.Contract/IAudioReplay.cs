namespace Flux.Audio;

/// <summary>Where a replay is.</summary>
/// <param name="PositionSeconds">How far into the recording, to a tenth of a second.</param>
/// <param name="DurationSeconds">The recording's length, to the same tenth.</param>
/// <param name="Playing">False while paused, and once the end is reached.</param>
public sealed record ReplayStatus(double PositionSeconds, double DurationSeconds, bool Playing);

/// <summary>
/// A recording standing in for the capture device, and the controls on it.
/// </summary>
public interface IAudioReplay {
  /// <summary>Null when no replay is loaded, which is every normal run.</summary>
  ReplayStatus? Status { get; }

  /// <summary>Plays or pauses. Playing at the end starts from the beginning.</summary>
  void SetPlaying(bool playing);

  /// <summary>Jumps to a time. False, and nothing changed, with no replay or outside the recording.</summary>
  bool TrySeek(double seconds);
}
