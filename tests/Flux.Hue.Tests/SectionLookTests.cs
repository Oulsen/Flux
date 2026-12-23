using Flux.Audio;
using Flux.Beat;
using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// <see cref="SectionLook"/>: how a breakdown, a buildup, a returning kick and a full part
/// change the room, from the audio and from phrases.
/// </summary>
public class SectionLookTests {
  private const double FrameSeconds = 0.02;
  private const double BeatSeconds = 60.0 / 128;

  private readonly SectionLook section = new SectionLook();
  private readonly BandDynamics dynamics = new BandDynamics();
  private readonly List<Look> looks = [];
  private PhraseMap? phrases;
  private double now;

  private Look Last => this.looks[^1];

  [Fact]
  public void WithNoAudioAndNoPhrasesNothingChanges() {
    this.Play(30, () => null);

    Assert.All(this.looks, look => Assert.Equal(new Look(Ceiling: 1, Build: 0, Full: 0, Hit: 0, WaveCycles: 1), look));
  }

  [Fact]
  public void ABreakdownEasesTheRoomDownAndTheKickLetsItGoAtOnce() {
    this.PlayFull(20);
    Assert.Equal(1, this.Last.Ceiling, 3);

    // Three seconds of no low end make the breakdown, and the room then eases down.
    this.PlayBreakdown(4);
    Assert.InRange(this.Last.Ceiling, 0.6, 0.95);
    this.PlayBreakdown(6);
    Assert.InRange(this.Last.Ceiling, 0.54, 0.62);

    this.PlayFull(0.8);
    Assert.InRange(this.Last.Ceiling, 0.95, 1);
  }

  [Fact]
  public void StabsUnderAThinTopDoNotLetTheRoomGo() {
    this.PlayFull(20);
    this.PlayBreakdown(10);
    int before = this.looks.Count;

    for(int stab = 0; stab < 4; stab++) {
      this.Play(0.4, () => this.Bands(this.Struck(), 0.05, -5, -55));
      this.PlayBreakdown(1);
    }

    Assert.All(this.looks.Skip(before), look => Assert.True(look.Ceiling < 0.7, $"Let go to {look.Ceiling:F2}."));
  }

  [Fact]
  public void ABuildGrowsInBrightnessAndSpeedAndFadesWithoutAJump() {
    this.PlayFull(20);
    this.PlayBreakdown(10);
    double held = this.Last.Ceiling;

    for(int second = 0; second < 12; second++) {
      this.PlayBreakdown(1, highs: 0.05 + (second * 0.07), hatsDb: -55 + (second * 2.5));
    }

    Assert.InRange(this.Last.Build, 0.8, 1);
    Assert.Equal(4, this.Last.WaveCycles);
    Assert.True(this.Last.Ceiling > held + 0.25);
    Assert.True(SectionLook.LiftOf(this.Last, 0.5, wavePosition: null) > 0.2);

    int before = this.looks.Count;
    this.PlayBreakdown(8);

    Assert.InRange(this.Last.Build, 0, 0.3);
    for(int frame = before; frame < this.looks.Count; frame++) {
      Assert.InRange(Math.Abs(this.looks[frame].Ceiling - this.looks[frame - 1].Ceiling), 0, 0.02);
    }
  }

  [Fact]
  public void ADeviceThatGoesAwayLetsTheRoomGo() {
    this.PlayFull(20);
    this.PlayBreakdown(10);

    this.Play(1, () => null);

    Assert.InRange(this.Last.Ceiling, 0.95, 1);
  }

  [Fact]
  public void PhrasesHoldADownBuildAnUpToTheChorusAndHitIt() {
    this.phrases = Map((PhraseKind.Chorus, 0), (PhraseKind.Down, 8), (PhraseKind.Up, 16), (PhraseKind.Chorus, 24));

    this.Play(8, () => null);
    Assert.Equal(1, this.Last.Ceiling, 3);

    this.Play(7.9, () => null);
    Assert.InRange(this.Last.Ceiling, 0.54, 0.57);
    Assert.Equal(0, this.Last.Build, 3);

    this.Play(8, () => null);
    Assert.InRange(this.Last.Build, 0.8, 1);
    Assert.Equal(0, this.Last.Hit);

    this.Play(0.2, () => null);
    Assert.InRange(this.Last.Hit, 0.9, 1);

    this.Play(1, () => null);
    Assert.Equal(0, this.Last.Hit);
    Assert.InRange(this.Last.Ceiling, 0.99, 1);
    Assert.InRange(this.Last.Build, 0, 0.01);
  }

  [Fact]
  public void AMapWithoutDownOrUpLeavesTheSectionsToTheAudio() {
    this.phrases = Map((PhraseKind.Verse, 0), (PhraseKind.Bridge, 20), (PhraseKind.Chorus, 40));

    this.PlayFull(20);
    this.PlayBreakdown(10);

    Assert.InRange(this.Last.Ceiling, 0.54, 0.62);
  }

  [Fact]
  public void PhrasesOverrideWhatTheAudioMakesOfTheSamePassage() {
    this.phrases = Map((PhraseKind.Chorus, 0), (PhraseKind.Down, 100));

    this.PlayFull(20);
    this.PlayBreakdown(10);

    Assert.Equal(1, this.Last.Ceiling, 3);
  }

  [Fact]
  public void AFullPartBringsTheOtherBeatsTowardTheDownbeatAndNoFurther() {
    this.PlayFull(10);

    Assert.InRange(this.Last.Full, 0.6, 1);
    Assert.InRange(SectionLook.AccentDrive(this.Last), 0.3, 0.5);
    Assert.InRange(SectionLook.ShareOf(takesPulse: false, 1, this.Last), 0.3, 0.5);
    Assert.InRange(SectionLook.ShareOf(takesPulse: true, 0.5, this.Last), 0.65, 0.75);

    this.PlayBreakdown(8);
    Assert.InRange(this.Last.Full, 0, 0.01);
    Assert.Equal(0, SectionLook.ShareOf(takesPulse: false, 1, this.Last), 2);
  }

  [Fact]
  public void TheEngineHitsTheOffBeatHarderInAFullPartAndTheDownbeatStillHardest() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1);
    for(int frame = 0; frame < 300; frame++) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      harness.Engine.Render();
    }

    harness.BeatNow(index: 1);
    double offBeat = Brightness(harness.Engine.Render());
    harness.Clock.Advance(TimeSpan.FromMilliseconds(470));
    harness.BeatNow(index: 4);
    double downbeat = Brightness(harness.Engine.Render());

    Assert.InRange(offBeat, 0.68, 0.74);
    Assert.Equal(1.0, downbeat, 3);
  }

  [Fact]
  public void ThePhraseLookReachesTheRoomEvenWithPhraseColoursOff() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 0, FollowPhrases = false });
    harness.Grid.SetPhrases(new PhraseMap(
      [new PhraseMark(PhraseKind.Down, 0, harness.Start)], harness.Start + 60_000_000));

    for(int frame = 0; frame < 500; frame++) {
      harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      harness.Engine.Render();
    }

    // Held back, and still a clearly lit room.
    Assert.Equal(0.55, Brightness(harness.Engine.Render()), 2);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void AQuieterTrackAfterAnotherSourceOrALongStopIsNotHeldBack(bool restarted) {
    this.PlayFull(20);
    if(!restarted) {
      this.Play(25, () => new SpectrumLevels(0, 0, 0));
    }

    // Eighteen decibels under the track before it, which is no kick against that one's.
    double Quieter(double energy) {
      return Math.Pow(Math.Sqrt(energy) - (18 / SpectrumLevels.DecibelSpan), 2);
    }

    this.Play(20, () => new SpectrumLevels(Quieter(this.Struck()), Quieter(0.4), Quieter(0.3)) {
      SubDb = -23 - (this.now % BeatSeconds * 10),
      HatsDb = -48,
      Generation = restarted ? 1 : null,
    });

    Assert.InRange(this.Last.Ceiling, 0.99, 1);
  }

  [Theory]
  [InlineData(PhraseKind.Outro)]
  [InlineData(PhraseKind.Down)]
  [InlineData(null)]
  public void AnUpAfterADownThatLeadsToNoChorusIsLeftToTheAudio(PhraseKind? after) {
    (PhraseKind, double)[] marks = [(PhraseKind.Down, 0), (PhraseKind.Up, 8)];
    this.phrases = Map(after is { } kind ? [.. marks, (kind, 60)] : marks);

    this.PlayFull(20);

    Assert.InRange(this.Last.Ceiling, 0.99, 1);
  }

  [Fact]
  public void SeveralUpsInARowBuildAsOneIntoTheChorus() {
    this.phrases = Map((PhraseKind.Down, 0), (PhraseKind.Up, 8), (PhraseKind.Up, 16), (PhraseKind.Chorus, 24));

    this.Play(14, () => null);
    Assert.InRange(this.Last.Build, 0.2, 0.4);

    this.Play(9.9, () => null);
    Assert.InRange(this.Last.Build, 0.85, 1);
  }

  [Fact]
  public void ABeatThatComesLateDoesNotPassForANewBar() {
    this.phrases = Map((PhraseKind.Down, 0), (PhraseKind.Up, 1), (PhraseKind.Chorus, 11));
    Look At(double seconds, double barPhase) {
      return this.section.Step(null, null, this.phrases, seconds * 1_000_000, FrameSeconds, barPhase, 4);
    }

    At(0, 0);
    for(int frame = 1; frame < 500; frame++) {
      At(frame * FrameSeconds, 0.5);
    }

    Assert.Equal(1, At(10, 0.45).WaveCycles);
    Assert.Equal(1, At(10.02, 0.9).WaveCycles);
    Assert.Equal(4, At(10.04, 0.02).WaveCycles);
  }

  [Fact]
  public void TheBuildsWaveStaysAtTheCentreWhenTheColourChangeTurnsThePulseRound() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 100, ColorChangeBars = 1, FollowPhrases = false });
    harness.Grid.SetPhrases(new PhraseMap(
      [new PhraseMark(PhraseKind.Up, 0, harness.Start), new PhraseMark(PhraseKind.Chorus, 0, harness.MomentOf(48))],
      harness.MomentOf(64)));

    for(int beat = 0; beat < 48; beat++) {
      harness.BeatNow(beat);
      for(int frame = 0; frame < 25; frame++) {
        (_, HueColor[] lights) = RenderRoom(harness, 0, 1);

        // Just past a downbeat's pulse, where the wave's spot has barely left the centre.
        if(beat % 4 == 0 && frame == 6) {
          Assert.True(Brightness(lights[0]) >= Brightness(lights[1]) - 1e-9, $"The edge leads at beat {beat}.");
        }

        harness.Clock.Advance(TimeSpan.FromMilliseconds(20));
      }
    }
  }

  private static PhraseMap Map(params (PhraseKind Kind, double Seconds)[] marks) {
    return new PhraseMap([.. marks.Select(mark => new PhraseMark(mark.Kind, 0, mark.Seconds * 1_000_000))], 1_000_000_000);
  }

  private double Struck() {
    return this.now % BeatSeconds < 0.12 ? 0.7 : 0.5;
  }

  private void PlayFull(double seconds) {
    this.Play(seconds, () => this.Bands(this.Struck(), 0.3, -5 - (this.now % BeatSeconds * 10), -30));
  }

  private void PlayBreakdown(double seconds, double highs = 0.05, double hatsDb = -55) {
    this.Play(seconds, () => this.Bands(0.1, highs, -40, hatsDb));
  }

  private SpectrumLevels Bands(double kick, double highs, double subDb, double hatsDb) {
    return new SpectrumLevels(kick, 0.4, highs) { SubDb = subDb, HatsDb = hatsDb };
  }

  private void Play(double seconds, Func<SpectrumLevels?> hearing) {
    for(int left = (int)Math.Round(seconds / FrameSeconds); left > 0; left--) {
      SpectrumLevels? heard = hearing();
      RoomSound? sound = heard is { } bands ? this.dynamics.Observe(bands, FrameSeconds) : null;
      double barPhase = this.now / (BeatSeconds * 4) % 1.0;
      this.looks.Add(this.section.Step(heard, sound, this.phrases, this.now * 1_000_000, FrameSeconds, barPhase, 4));
      this.now += FrameSeconds;
    }
  }
}
