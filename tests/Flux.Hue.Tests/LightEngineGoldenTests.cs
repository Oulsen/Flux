using Flux.Audio;
using Flux.Hue.Tests.Replay;
using Xunit;

namespace Flux.Hue.Tests;

/// <summary>
/// The engine's output over whole scenarios, held to files recorded from it. The unit
/// tests above them say what each decision is; these say that the decisions, run
/// together over a few thousand frames, still produce the same colours on every light, so
/// a change to how the engine is built can be shown to have changed nothing.
/// </summary>
public class LightEngineGoldenTests {
  private const string Columns = "frame time in milliseconds | the room's shared colour | each light's colour, as R G B";

  [Fact]
  public void ATrackWithABreakADropAndATempoChangeAnswersWithTheRecordedFrames() {
    GoldenFrames.Check("track", Columns, ReplayScenarios.Track());
  }

  [Fact]
  public void PhrasesAnchorsAndALatencyOffsetAnswerWithTheRecordedFrames() {
    GoldenFrames.Check("phrases-and-anchors", Columns, ReplayScenarios.PhrasesAndAnchors());
  }

  [Fact]
  public void SixBeatsToTheBarInAResizingRoomAnswerWithTheRecordedFrames() {
    GoldenFrames.Check("six-to-the-bar", Columns, ReplayScenarios.SixToTheBar());
  }

  [Fact]
  public void ABuildWithNoAudioAnswersWithTheRecordedFrames() {
    GoldenFrames.Check("link-without-audio", Columns, ReplayScenarios.LinkWithoutAudio());
  }

  [Fact]
  public void ThreeBeatsToTheBarAnswerWithTheRecordedFrames() {
    GoldenFrames.Check("waltz", Columns, ReplayScenarios.Waltz());
  }

  [Fact]
  public void MusicWithNoTempoAndATempoLostHalfwayAnswerWithTheRecordedFrames() {
    GoldenFrames.Check("before-the-tempo", Columns, ReplayScenarios.BeforeTheTempo());
  }

  [Fact]
  public void MovementAcrossAStandingRoomAnswersWithTheRecordedFrames() {
    GoldenFrames.Check("across-the-room", Columns, ReplayScenarios.AcrossTheRoom(LightMovement.Lively));
  }

  [Fact]
  public void CalmMovementAcrossAStandingRoomAnswersWithTheRecordedFrames() {
    GoldenFrames.Check("across-the-room-calm", Columns, ReplayScenarios.AcrossTheRoom(LightMovement.Calm));
  }

  [Fact]
  public void ASnareOnEverySecondBeatAnswersWithTheRecordedFrames() {
    GoldenFrames.Check("snare", Columns, ReplayScenarios.WithASnare(LightMovement.Lively));
  }

  [Fact]
  public void ASnareInACalmRoomAnswersWithTheRecordedFrames() {
    GoldenFrames.Check("snare-calm", Columns, ReplayScenarios.WithASnare(LightMovement.Calm));
  }

  /// <summary>
  /// What makes a golden file worth anything: that replaying a scenario twice gives the
  /// same frames. A leak of real time or of an unseeded random draw would show here
  /// before it showed as a golden file that fails on one machine in three.
  /// </summary>
  [Fact]
  public void ReplayingAScenarioTwiceGivesTheSameFramesBothTimes() {
    Assert.Equal(ReplayScenarios.Track(), ReplayScenarios.Track());
    Assert.Equal(ReplayScenarios.PhrasesAndAnchors(), ReplayScenarios.PhrasesAndAnchors());
  }

  /// <summary>
  /// A file of frames that never moved would pass any change. The scenarios have to
  /// leave the room doing something: dark between beats, full on them, white when the
  /// strobe runs, and a different colour from one end of the room to the other.
  /// </summary>
  [Fact]
  public void TheTrackScenarioMovesTheRoomThroughManyColoursAndFlashesWhite() {
    IReadOnlyList<string> frames = ReplayScenarios.Track();

    Assert.True(frames.Distinct().Count() > frames.Count * 0.6, "Most frames of the scenario should be unlike the others.");
    Assert.Contains(frames, frame => IsWhite(frame));
    Assert.Contains(frames, frame => frame.Split(" | ")[1..].Distinct().Count() > 3);
  }

  [Fact]
  public void EveryScenarioAnswersWithColoursInsideTheRange() {
    foreach(IReadOnlyList<string> frames in new[] { ReplayScenarios.Track(), ReplayScenarios.PhrasesAndAnchors(), ReplayScenarios.SixToTheBar(), ReplayScenarios.LinkWithoutAudio(), ReplayScenarios.Waltz(), ReplayScenarios.BeforeTheTempo(), ReplayScenarios.AcrossTheRoom(LightMovement.Lively), ReplayScenarios.AcrossTheRoom(LightMovement.Calm) }) {
      foreach(string frame in frames) {
        foreach(string colour in frame.Split(" | ")[1..]) {
          double[] channels = [.. colour.Split(' ').Select(channel => double.Parse(channel, System.Globalization.CultureInfo.InvariantCulture))];

          Assert.Equal(3, channels.Length);
          Assert.All(channels, channel => Assert.InRange(channel, 0.0, 1.0));
        }
      }
    }
  }

  /// <summary>
  /// The replay can take a recording made with <c>Audio:RecordFramesPath</c>, which the
  /// repository does not hold: it is several megabytes of somebody's music. Point
  /// <c>FLUX_REPLAY_FRAMES</c> at one to replay it here; without one this skips, which is
  /// the intended state.
  /// </summary>
  [Fact]
  public void ARecordingGivenByPathReplaysToTheSameFramesTwiceAndSkipsWhenThereIsNone() {
    string? path = Environment.GetEnvironmentVariable("FLUX_REPLAY_FRAMES");
    if(string.IsNullOrEmpty(path) || !File.Exists(path)) {
      Assert.Skip("No recording given in FLUX_REPLAY_FRAMES.");
    }

    IReadOnlyList<string> first = ReplayRecording(path);
    IReadOnlyList<string> second = ReplayRecording(path);

    Assert.NotEmpty(first);
    Assert.Equal(first, second);
  }

  /// <summary>
  /// The recording reader against the format the recorder writes, which a test can lay
  /// out itself: one JSON object a line, timestamps in microseconds, the display columns
  /// ignored, and the hats, sub and snare bands defaulting to silence on a line that predates
  /// them.
  /// </summary>
  [Fact]
  public void ARecordingInTheRecordersFormatIsReadAndReplayed() {
    string path = Path.Combine(Path.GetTempPath(), "flux-replay-" + Guid.NewGuid().ToString("n") + ".jsonl");
    try {
      File.WriteAllLines(path, [
        """{"t":1000000,"rate":48000,"kick":0.9,"mids":0.5,"highs":0.3,"bins":[1,2,3],"gen":0,"hats":-30.5,"sub":-20.25,"snare":-35.5}""",
        "",
        """{"t":1023000,"rate":48000,"kick":0.4,"mids":0.5,"highs":0.3,"bins":[1,2,3]}""",
        """{"t":1046000,"rate":48000,"kick":0.2,"mids":0.5,"highs":0.3,"bins":[1,2,3],"gen":1,"hats":-60,"sub":-40}""",
      ]);

      RecordedFrame[] frames = [.. RecordedFrames.Read(path)];

      Assert.Equal(3, frames.Length);
      Assert.Equal(new RecordedFrame(1_000_000, 0.9, 0.5, 0.3, -30.5, -20.25, -35.5), frames[0]);
      Assert.Equal(SpectrumLevels.SilentDb, frames[1].Hats);
      Assert.Equal(SpectrumLevels.SilentDb, frames[1].Sub);
      Assert.Equal(SpectrumLevels.SilentDb, frames[1].Snare);

      IReadOnlyList<string> replayed = ReplayRecording(path);
      Assert.Equal(3, replayed.Count);
      Assert.StartsWith("     0 | ", replayed[0], StringComparison.Ordinal);
      Assert.StartsWith("    23 | ", replayed[1], StringComparison.Ordinal);
    } finally {
      File.Delete(path);
    }
  }

  private static IReadOnlyList<string> ReplayRecording(string path) {
    ReplayRig rig = new ReplayRig(new ReplaySetup(new LightSettings(LightPalette.Random, ColorChangeBars: 4, PulseMs: 240)));
    rig.Room(5);

    return rig.Play(ReplayScores.Recording(path, quantum: 4, bpm: 120));
  }

  private static bool IsWhite(string frame) {
    string[] colours = frame.Split(" | ")[1..];

    return colours.All(colour => {
      string[] channels = colour.Split(' ');

      return channels[0] == channels[1] && channels[1] == channels[2] && channels[0] != "0.000000";
    }) && colours.Distinct().Count() == 1;
  }
}
