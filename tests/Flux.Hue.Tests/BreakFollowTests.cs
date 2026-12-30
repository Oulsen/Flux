using Flux.Audio;
using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary><see cref="BreakFollow"/> through the engine: what the room does once the kick has gone.</summary>
public class BreakFollowTests {
  /// <summary>
  /// Once the kick has gone the room is lifted by the music and a soft spot sweeps it
  /// once a bar, out from the centre and back, so a break moves on the grid rather than
  /// sitting at one level; while the kick plays, the same steady band leaves the lights
  /// to the beat.
  /// </summary>
  [Fact]
  public void WithTheKickGoneTheRoomFollowsTheMusicAndAWaveSweepsIt() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240, ColorChangeBars = 16 });
    double[] ats = [0, 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875, 1];
    long beat = 0;

    HueColor[] Play(int milliseconds) {
      HueColor[] lights = [];
      for(int elapsed = 0; elapsed < milliseconds; elapsed += 20) {
        if(elapsed % 500 == 0) {
          harness.Engine.OnBeat(harness.BeatAt(beat++, harness.Clock.NowMicros));
        }

        harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
        (_, lights) = RenderRoom(harness, ats);
      }

      return lights;
    }

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0.9, Highs: 0.9);
    HueColor[] playing = Play(4000);
    Assert.True(Brightness(playing[4]) < 0.2, $"A steady band lifted its light to {Brightness(playing[4]):F3} between beats while the kick played.");

    // The break, as loud as what came before and a whole number of bars long, so the next read is on a downbeat.
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.1, Mids: 0.9, Highs: 0.9);
    Play(6000);

    HueColor[] downbeat = Play(100);
    HueColor[] midBar = Play(1000);

    int Brightest(HueColor[] lights) => Array.IndexOf(lights, lights.MaxBy(Brightness));

    Assert.All(midBar, light => Assert.True(Brightness(light) > 0.25, $"A light sat at {Brightness(light):F3} through the break."));
    Assert.True(
      Math.Abs(Brightest(downbeat) - Brightest(midBar)) >= 4,
      $"The brightest light was {Brightest(downbeat)} on the downbeat and {Brightest(midBar)} half a bar on, so nothing swept the room.");
  }
}
