using Flux.Audio;
using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// <see cref="HeardKicks"/> through the engine: what the room does with music and no beat
/// grid, and that a grid which is running is left alone.
/// </summary>
public class HeardKicksTests {
  private const int FrameMs = 20;
  private const int KickEveryMs = 500;

  /// <summary>Lights from the centre of the room to its edge, enough of them for the travelling pulse to divide.</summary>
  private static readonly double[] Room = [0, 0.25, 0.5, 0.75, 1];

  [Fact]
  public void WithNoTempoYetTheRoomPulsesOnTheKicksItHears() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    PlayKicks(harness, fromMs: 0, forMs: 2000);

    List<double> levels = PlayKicks(harness, fromMs: 2000, forMs: KickEveryMs);

    Assert.True(levels[..5].Max() > 0.55, $"A kick landed and the room only reached {levels[..5].Max():F3}.");
    Assert.True(levels[^1] < 0.2, $"The room is still at {levels[^1]:F3} just before the next kick.");
  }

  [Fact]
  public void MusicWithoutAKickLeavesTheRoomAtRestRatherThanFull() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    for(int frame = 0; frame < 100; frame++) {
      harness.Heard.Bands = new SpectrumLevels(Kick: 0.4, Mids: 0.6, Highs: 0.4) { SubDb = -40 };
      harness.Clock.Advance(TimeSpan.FromMilliseconds(FrameMs));
      AssertSpent(harness.Engine.Render());
    }
  }

  [Fact]
  public void SilenceBeforeAnyBeatKeepsTheLightsFull() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.01, Mids: 0.01, Highs: 0.01);

    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 6);
  }

  /// <summary>
  /// The room's own loudness reference holds for over a minute after the music, so it cannot
  /// be what says that nothing is playing. A gap inside a track is not the end of it.
  /// </summary>
  [Fact]
  public void MusicThatStopsBeforeAnyBeatBringsTheLightsBackToFullWithoutAJump() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    PlayKicks(harness, fromMs: 0, forMs: 2000);

    List<double> levels = PlaySilence(harness, forMs: 6000);

    Assert.True(levels[3000 / FrameMs] < 0.2, $"Three seconds of silence took the room to {levels[3000 / FrameMs]:F3}.");
    Assert.Equal(1.0, levels[^1], 6);
    double jump = levels.Zip(levels.Skip(1), (before, after) => after - before).Max();
    Assert.True(jump < 0.05, $"The room jumped by {jump:F3} in one frame.");
  }

  [Fact]
  public void TheRoomAnswersTheFirstKickAfterASilenceThatFilledIt() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    PlayKicks(harness, fromMs: 0, forMs: 2000);
    PlaySilence(harness, forMs: 6000);

    List<double> levels = PlayKicks(harness, fromMs: 2000, forMs: KickEveryMs);

    Assert.True(levels[^1] < 0.2, $"The music is back and the room is still at {levels[^1]:F3}.");
  }

  /// <summary>
  /// House at 128 BPM with a plucked bass on every off-beat, which is under the least time
  /// between two kicks from the kick after it. The bass is heard first, so without a way for
  /// the kick to win it would hold the room half a beat off.
  /// </summary>
  [Fact]
  public void ABassNoteBetweenTheKicksDoesNotTakeTheirPlace() {
    const double beatMs = 60_000 / 128.0;
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 150 });
    PlaySilence(harness, forMs: 200);

    List<double> peaks = [];
    for(int at = 0; at < 16 * beatMs; at += FrameMs) {
      double sinceBass = at % beatMs / 1000;
      double sinceKick = at < beatMs / 2 ? 1 : (at + (beatMs / 2)) % beatMs / 1000;
      harness.Heard.Bands = new SpectrumLevels(
        Kick: 0.15 + (0.8 * Math.Exp(-sinceKick / 0.06)) + (0.6 * Math.Exp(-sinceBass / 0.06)),
        Mids: 0.5,
        Highs: 0.3) { SubDb = -48 + (28 * Math.Exp(-sinceKick / 0.08)) };
      double level = Brightness(harness.Engine.Render());
      harness.Clock.Advance(TimeSpan.FromMilliseconds(FrameMs));

      if(sinceKick < FrameMs / 1000.0) {
        peaks.Add(level);
      } else if(sinceKick < 0.1) {
        peaks[^1] = Math.Max(peaks[^1], level);
      }
    }

    // The first few settle what this track's kick is.
    Assert.All(peaks.Skip(3), peak => Assert.True(peak > 0.5, $"A kick landed and the room only reached {peak:F3}."));
  }

  [Fact]
  public void AKickBetweenTheBeatsOfARunningGridIsLeftToTheGrid() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    AssertKicksAreNotAnswered(harness);
  }

  /// <summary>
  /// The largest latency offset renders half a second ahead, a whole beat at this tempo, so
  /// a grid that runs perfectly looks two beats old just before each beat arrives.
  /// </summary>
  [Fact]
  public void TheLargestLatencyOffsetDoesNotMakeARunningGridLookGone() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 }, offsetMs: HueOptions.MaxLatencyOffsetMs);

    AssertKicksAreNotAnswered(harness);
  }

  [Fact]
  public void WhenTheTempoIsLostTheKicksCarryOn() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    PlayKicks(harness, fromMs: 0, forMs: 2000, beatEveryMs: KickEveryMs);

    // The first kick after the last beat is where the missing beat should have been.
    PlayKicks(harness, fromMs: 2000, forMs: KickEveryMs);
    List<double> levels = PlayKicks(harness, fromMs: 2500, forMs: KickEveryMs);

    Assert.True(levels[..5].Max() > 0.55, $"The grid is gone and the kick only reached {levels[..5].Max():F3}.");
  }

  /// <summary>
  /// The first beat lands while a heard kick is still fading, on a beat that reaches only the
  /// inner lights. The others have to go on fading, not fall to rest in one frame.
  /// </summary>
  [Fact]
  public void TheFirstBeatDoesNotCutOffTheKickThatIsStillFading() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    PlayKicks(harness, fromMs: 0, forMs: 2080);
    double before = Brightness(RenderRoom(harness, Room).Lights[0]);
    double edgeBefore = Brightness(RenderRoom(harness, Room).Lights[^1]);

    harness.BeatNow(index: 1);
    (_, HueColor[] lights) = RenderRoom(harness, Room);

    Assert.True(edgeBefore > 0.2, $"The outer light was already at {edgeBefore:F3}, so there was nothing to cut off.");
    Assert.Equal(edgeBefore, Brightness(lights[^1]), 3);
    Assert.True(Brightness(lights[0]) >= before - 1e-9, "The light the beat reaches fell when the beat landed.");
  }

  /// <summary>
  /// Plays kicks halfway between the beats and asserts that the room stays where the beat
  /// before left it for the first tenth of a second of each.
  /// </summary>
  private static void AssertKicksAreNotAnswered(EngineHarness harness) {
    PlayKicks(harness, fromMs: 0, forMs: 2000, beatEveryMs: KickEveryMs, beatOffsetMs: KickEveryMs / 2);

    for(int kick = 0; kick < 4; kick++) {
      List<double> levels = PlayKicks(harness, 2000 + (kick * KickEveryMs), KickEveryMs, beatEveryMs: KickEveryMs, beatOffsetMs: KickEveryMs / 2);

      Assert.True(levels[..5].Max() < 0.25, $"The grid is running and a kick beside it took the room to {levels[..5].Max():F3}.");
    }
  }

  /// <summary>Nothing playing, a frame at a time, and the room's level on each frame.</summary>
  private static List<double> PlaySilence(EngineHarness harness, int forMs) {
    List<double> levels = [];
    harness.Heard.Bands = new SpectrumLevels(Kick: 0, Mids: 0, Highs: 0);

    for(int at = 0; at < forMs; at += FrameMs) {
      levels.Add(Brightness(harness.Engine.Render()));
      harness.Clock.Advance(TimeSpan.FromMilliseconds(FrameMs));
    }

    return levels;
  }

  /// <summary>A kick every half second with a held top, a frame at a time, and the room's level on each frame.</summary>
  private static List<double> PlayKicks(EngineHarness harness, int fromMs, int forMs, int? beatEveryMs = null, int beatOffsetMs = 0) {
    List<double> levels = [];
    if(fromMs == 0) {
      // Out of quiet, as a track starts. Begun on top of a kick, that one frame would be
      // the loudest passage of the track and everything after it a quiet one.
      harness.Heard.Bands = new SpectrumLevels(Kick: 0.01, Mids: 0.01, Highs: 0.01);
      harness.Engine.Render();
      harness.Clock.Advance(TimeSpan.FromMilliseconds(FrameMs));
    }

    for(int at = fromMs; at < fromMs + forMs; at += FrameMs) {
      double sinceKick = at % KickEveryMs / 1000.0;
      harness.Heard.Bands = new SpectrumLevels(
        Kick: 0.25 + (0.7 * Math.Exp(-sinceKick / 0.12)),
        Mids: 0.5,
        Highs: 0.3) { SubDb = -48 + (28 * Math.Exp(-sinceKick / 0.15)) };

      if(beatEveryMs is { } period && (at - beatOffsetMs + period) % period < FrameMs) {
        harness.BeatNow((at - beatOffsetMs + period) / period);
      }

      levels.Add(Brightness(harness.Engine.Render()));
      harness.Clock.Advance(TimeSpan.FromMilliseconds(FrameMs));
    }

    return levels;
  }
}
