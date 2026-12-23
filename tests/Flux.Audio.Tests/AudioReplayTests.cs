using Xunit;

namespace Flux.Audio.Tests;

/// <summary>
/// The pacing of a replay: what is fed, when, and in what order, against a clock and an
/// output the test drives.
/// </summary>
public sealed class AudioReplayTests {
  [Fact]
  public void WaitsAtTheStartUntilToldToPlay() {
    using TempRecording file = new TempRecording(2_000);
    using ReplayRig rig = new ReplayRig(file.Path);

    Assert.True(rig.Replay.TryLoad(rig.Sink));
    rig.RunFor(500);

    Assert.Empty(rig.Sink.Fed);
    Assert.Equal(new ReplayStatus(0, 2, false), rig.Replay.Status);
    Assert.StartsWith("Replay: ", rig.Sink.Opened, StringComparison.Ordinal);
  }

  [Fact]
  public void FeedsTenMillisecondBlocksInOrderAsTheyFallDue() {
    using TempRecording file = new TempRecording(2_000);
    using ReplayRig rig = Loaded(file);

    rig.Play();
    rig.Run(9);
    Assert.Empty(rig.Sink.Fed);

    rig.Run(1);
    Assert.Equal([10], rig.Sink.Blocks);

    rig.RunFor(1_000);
    Assert.All(rig.Sink.Blocks, block => Assert.Equal(10, block));
    Assert.Equal(Enumerable.Range(0, 1_010).Select(index => (float)index), rig.Sink.Fed);
  }

  [Fact]
  public void DoesNotDriftWhenTheTurnsComeUnevenly() {
    using TempRecording file = new TempRecording(20_000);
    using ReplayRig rig = Loaded(file);

    rig.Play();
    for(int turn = 0; turn < 1_000; turn++) {
      rig.Run(13);
    }

    Assert.Equal(13_000, rig.Sink.Fed.Count);
  }

  [Fact]
  public void SkipsAheadRatherThanFeedingABurst() {
    using TempRecording file = new TempRecording(5_000);
    using ReplayRig rig = Loaded(file);

    rig.Play();
    rig.Run(2_000);

    Assert.Empty(rig.Sink.Fed);
    Assert.Equal(1, rig.Sink.Restarts);

    rig.Run(10);
    Assert.Equal(2_000, rig.Sink.Fed[0]);
  }

  [Fact]
  public void HoldsItsPlaceWhilePaused() {
    using TempRecording file = new TempRecording(2_000);
    using ReplayRig rig = Loaded(file);

    rig.Play();
    rig.RunFor(100);
    rig.Replay.SetPlaying(false);
    rig.RunFor(5_000);
    Assert.Equal(100, rig.Sink.Fed.Count);
    Assert.False(rig.Replay.Status!.Playing);

    rig.Play();
    rig.RunFor(100);

    Assert.Equal(200, rig.Sink.Fed.Count);
    Assert.Equal(199, rig.Sink.Fed[^1]);
    Assert.Equal(0, rig.Sink.Restarts);
  }

  [Fact]
  public void JumpsAndTellsTheSinkTheAudioDoesNotFollowOn() {
    using TempRecording file = new TempRecording(5_000);
    using ReplayRig rig = Loaded(file);

    rig.Play();
    rig.RunFor(50);
    rig.Sink.Fed.Clear();

    Assert.True(rig.Replay.TrySeek(3));
    rig.Replay.Step();
    Assert.Equal(1, rig.Sink.Restarts);
    Assert.Equal(3, rig.Replay.Status!.PositionSeconds);

    rig.RunFor(20);
    Assert.Equal(3_000, rig.Sink.Fed[0]);
    Assert.Equal(20, rig.Sink.Fed.Count);
  }

  [Fact]
  public void JumpsWhilePausedAndStaysPaused() {
    using TempRecording file = new TempRecording(5_000);
    using ReplayRig rig = Loaded(file);

    Assert.True(rig.Replay.TrySeek(2.5));
    rig.RunFor(100);

    Assert.Empty(rig.Sink.Fed);
    Assert.Equal(new ReplayStatus(2.5, 5, false), rig.Replay.Status);
  }

  [Theory]
  [InlineData(-1)]
  [InlineData(2)]
  [InlineData(100)]
  [InlineData(double.NaN)]
  public void RefusesAJumpOutsideTheRecording(double seconds) {
    using TempRecording file = new TempRecording(2_000);

    using ReplayRig rig = Loaded(file);

    Assert.False(rig.Replay.TrySeek(seconds));
  }

  /// <summary>A lock on the file stands in for a drive that went away: both fail the read.</summary>
  [Fact]
  public void PausesWhenTheRecordingCannotBeReadAndPlaysOnOnceItCan() {
    // Longer than the reader's own buffer, which would otherwise hold the whole file.
    using TempRecording file = new TempRecording(100_000);
    using ReplayRig rig = new ReplayRig(file.Path);
    Assert.True(rig.Replay.TryLoad(rig.Sink));
    rig.Play();
    rig.RunFor(50);
    Assert.True(rig.Replay.TrySeek(90));

    using(FileStream holder = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
      holder.Lock(0, holder.Length);
      rig.RunFor(50);

      Assert.Equal(new ReplayStatus(90, 100, Playing: false), rig.Replay.Status);
      holder.Unlock(0, holder.Length);
    }

    rig.Play();
    rig.RunFor(200);

    Assert.True(rig.Replay.Status!.Playing);
    Assert.Equal(90.2, rig.Replay.Status.PositionSeconds, 3);
  }

  [Fact]
  public void StopsAtTheEndAndStartsOverOnlyWhenPlayedAgain() {
    using TempRecording file = new TempRecording(105);
    using ReplayRig rig = Loaded(file);

    rig.Play();
    rig.RunFor(1_000);

    Assert.Equal(105, rig.Sink.Fed.Count);
    Assert.Equal(5, rig.Sink.Blocks[^1]);
    Assert.False(rig.Replay.Status!.Playing);

    rig.Play();
    rig.RunFor(20);

    Assert.Equal(1, rig.Sink.Restarts);
    Assert.Equal(0, rig.Sink.Fed[105]);
  }

  [Fact]
  public void FeedsWhatTheOutputReportsAsHeardRatherThanWhatTheClockSays() {
    using TempRecording file = new TempRecording(5_000);
    using ReplayRig rig = Loaded(file);
    rig.Speaker.Present = true;

    rig.Play();
    rig.RunFor(100);
    Assert.Empty(rig.Sink.Fed);

    rig.Speaker.Latest!.PlayedSeconds = 0.04;
    rig.Run(100);
    Assert.Equal(40, rig.Sink.Fed.Count);
  }

  [Fact]
  public void StartsANewOutputWhereAJumpOrAResumeLands() {
    using TempRecording file = new TempRecording(5_000);
    using ReplayRig rig = Loaded(file);
    rig.Speaker.Present = true;

    rig.Play();
    FakePlayback first = rig.Speaker.Latest!;
    rig.Replay.TrySeek(3);
    rig.Replay.Step();
    rig.Replay.SetPlaying(false);
    rig.Replay.Step();

    Assert.True(first.Disposed);
    Assert.True(rig.Speaker.Latest!.Disposed);
    Assert.Equal([0, 3_000], rig.Speaker.Starts);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void GoesOnByTheClockWhenTheOutputStops(bool saysSo) {
    using TempRecording file = new TempRecording(5_000);
    using ReplayRig rig = Loaded(file);
    rig.Speaker.Present = true;

    rig.Play();
    rig.Speaker.Latest!.PlayedSeconds = saysSo ? null : 0;
    rig.RunFor(1_500);

    Assert.True(rig.Speaker.Latest.Disposed);
    Assert.InRange(rig.Sink.Fed.Count, 400, 1_500);
    Assert.Equal(0, rig.Sink.Restarts);
  }

  [Theory]
  [InlineData("missing")]
  [InlineData("not a wave")]
  [InlineData("empty")]
  public void SaysItCannotReplayABadFileAndStaysUnloaded(string what) {
    using TempRecording file = new TempRecording(0);
    if(what == "not a wave") {
      File.WriteAllText(file.Path, "not a recording at all");
    }

    using ReplayRig rig = new ReplayRig(what == "missing" ? file.Path + ".gone" : file.Path);

    Assert.False(rig.Replay.TryLoad(rig.Sink));
    Assert.NotNull(rig.Sink.Failed);
    Assert.Null(rig.Replay.Status);
    Assert.False(rig.Replay.TrySeek(0));
  }

  private static ReplayRig Loaded(TempRecording file) {
    ReplayRig rig = new ReplayRig(file.Path);
    Assert.True(rig.Replay.TryLoad(rig.Sink));

    return rig;
  }
}
