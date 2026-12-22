using Flux.Audio;
using Xunit;
using static Flux.Hue.Tests.EngineTestKit;

namespace Flux.Hue.Tests;

/// <summary>
/// Where a light is decides how hard the beat hits it: the share each band takes, the
/// shimmer between beats and what the room does with nothing to listen to.
/// </summary>
public class BandShareTests {
  /// <summary>The largest channel of a fully saturated colour, which is its brightness.</summary>
  /// <summary>
  /// The step's whole claim, in one assertion: on a kick-heavy frame the lights nearest
  /// the centre of the room take the beat and the outer ones sit still.
  ///
  /// The history is established first and that is not a formality. Each band is measured
  /// against its own recent loudest, so a bare frame with nothing before it reads every
  /// band as being at its peak and every light leads - see <see cref="BandDynamics"/>.
  /// What this sets up is the ordinary case: a track whose kick is habitually louder
  /// than its top end, on a frame where the kick is hitting and the top is not.
  /// </summary>
  [Fact]
  public void ALightNearTheCentreTakesTheKickWhileOneAtTheEdgeTakesTheTop() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 0.3, Mids: 0.5, Highs: 0.5);
    RenderRoom(harness, 0, 0.5, 1);

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0.25, Highs: 0.05);
    harness.BeatNow(index: 0);

    (HueColor shared, HueColor[] lights) = RenderRoom(harness, 0, 0.5, 1);

    Assert.Equal(1.0, Brightness(lights[0]), 3);
    Assert.Equal(0.575, Brightness(lights[1]), 3);

    // The edge light's band is at a tenth of its own recent loudest, so it takes a tenth
    // of the beat. Nothing holds every light up alike between beats any more, so a
    // band that is not playing leaves its light near the floor.
    Assert.Equal(0.235, Brightness(lights[2]), 3);

    // The room's own colour is the full pulse, not the average of the three: it is what
    // the engine decided this beat was worth before any light's position was consulted.
    Assert.Equal(1.0, Brightness(shared), 3);
  }

  /// <summary>
  /// <b>The ordering has to be able to invert, or there is no information in it.</b>
  ///
  /// This is the defect the per-band measurement was built for, found by reading sixty
  /// frames off the live socket on 2026-09-11: comparing the raw band levels made the
  /// kick the leader on essentially every frame of every track, so the room was a fixed
  /// bright-in-the-middle gradient that pulsed in unison and never rearranged. Here the
  /// kick is still four times louder than the top in absolute terms and the outer light
  /// leads anyway, because the top is at the top of its own range and the kick is not.
  /// </summary>
  [Fact]
  public void ABandAtTheTopOfItsOwnRangeLeadsEvenWhileAnotherIsLouder() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0.5, Highs: 0.1);
    RenderRoom(harness, 0, 1);

    // A break: the kick has dropped to a fifth of what it does, and the hats are the only
    // thing still hitting.
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.2, Mids: 0.1, Highs: 0.25);
    harness.BeatNow(index: 0);
    RiseOver(harness, 100, 0, 1);

    (_, HueColor[] lights) = RenderRoom(harness, 0, 1);

    Assert.True(
      Brightness(lights[1]) > Brightness(lights[0]),
      $"The outer light is at {Brightness(lights[1]):F3} and the centre at {Brightness(lights[0]):F3}, so the ordering did not invert.");
  }

  /// <summary>
  /// A light whose band is busy stays lifted between beats, which is the difference
  /// between a room the music moves through and a set of simultaneous flashes at
  /// different heights.
  ///
  /// Measured well after the pulse is spent, so nothing of the beat is left to account
  /// for it: whatever is holding the light up is its own band and nothing else.
  /// </summary>
  [Fact]
  public void ALightWhoseBandIsHittingStaysLiftedBetweenBeats() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 0.2);
    harness.BeatNow(index: 0);
    RenderRoom(harness, 0, 1);

    // Past the pulse, and the top end does something the bottom end does not.
    harness.Clock.Advance(TimeSpan.FromMilliseconds(500));
    harness.Heard.Bands = new SpectrumLevels(Kick: 0, Mids: 0, Highs: 0.6);

    (_, HueColor[] lights) = RenderRoom(harness, 0, 1);

    Assert.True(Brightness(lights[0]) < 0.2, $"The silent band should have fallen back to resting and is at {Brightness(lights[0]):F3}.");
    Assert.True(Brightness(lights[1]) > 0.3, $"The band that is hitting should still be lifted and is at {Brightness(lights[1]):F3}.");
  }

  /// <summary>
  /// <b>It is the hitting and not the loudness that lifts a light between beats.</b> That
  /// distinction is the second correction made to this on 2026-09-11: driving the lift
  /// from how loud a band is moves every light together, because a band's level changes
  /// slowly and all three change together, so the room went on reading as every light
  /// doing the same thing at different heights. A sustained tone contributes nothing here
  /// however loud it is, and what keeps those lights alive is the beat share and the
  /// floor.
  /// </summary>
  [Fact]
  public void ABandThatIsLoudButSteadyDoesNotLiftItsLightBetweenBeats() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1);
    harness.BeatNow(index: 0);
    RenderRoom(harness, 0, 1);

    // Same levels, still at full, and a whole second of nothing changing.
    harness.Clock.Advance(TimeSpan.FromMilliseconds(1000));

    (_, HueColor[] lights) = RenderRoom(harness, 0, 1);

    Assert.All(lights, light => Assert.True(
      Brightness(light) < 0.2,
      $"A band holding steady lifted its light to {Brightness(light):F3}, so the lift is reading loudness rather than movement."));
  }

  /// <summary>
  /// The floor is the reason a light's own band scales the pulse and never the resting
  /// level. A light that goes out looks exactly like a light that has stopped receiving
  /// anything, which is the argument the floor already existed for.
  /// </summary>
  [Fact]
  public void ALightWhoseBandIsSilentRestsRatherThanGoingOut() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0, Highs: 0);

    harness.BeatNow(index: 0);

    (_, HueColor[] lights) = RenderRoom(harness, 1);

    double brightness = Brightness(lights[0]);
    Assert.True(brightness > 0.14, $"A light listening to a silent band is at {brightness:F3}, which is off rather than resting.");
    Assert.True(brightness < 0.16, $"A light listening to a silent band is at {brightness:F3} and took the beat anyway.");
  }

  /// <summary>
  /// One palette, one colour, and position decides only how hard the beat lands. Eight
  /// hues at once is a different product and is deliberately not this one.
  /// </summary>
  [Fact]
  public void EveryLightIsOnTheSameHueWhateverItListensTo() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0.5, Highs: 0.2);

    harness.BeatNow(index: 0);

    (HueColor shared, HueColor[] lights) = RenderRoom(harness, 0, 0.5, 1);

    Assert.Equal(HueOf(shared), HueOf(lights[0]), HueTolerance);
    Assert.Equal(HueOf(shared), HueOf(lights[1]), HueTolerance);
    Assert.Equal(HueOf(shared), HueOf(lights[2]), HueTolerance);
  }

  /// <summary>
  /// A beat during a breakdown is still a beat, and a room that answers it as hard as it
  /// answers the drop is reacting to the grid rather than to the music.
  /// </summary>
  [Fact]
  public void AQuietPassagePulsesLessHardThanTheDropBeforeIt() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    // A background for the kick to stand out from, or nothing stands out from anything.
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.1, Mids: 0.3, Highs: 0.3);
    harness.Engine.Render();

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1);
    harness.BeatNow(index: 0);
    HueColor loud = harness.Engine.Render();

    // A kick still landing on its beat, in a passage a fraction of the volume. The kick
    // gate is wide open in both, so what separates them here is the loudness and nothing
    // else - which is the thing under test.
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.15, Mids: 0.05, Highs: 0.05);
    harness.BeatNow(index: 1);
    HueColor quiet = harness.Engine.Render();

    Assert.Equal(1.0, Brightness(loud), 3);
    Assert.True(
      Brightness(quiet) < Brightness(loud) / 2,
      $"The drop was at {Brightness(loud):F3} and the break at {Brightness(quiet):F3}, which is not the room reacting to the music.");
  }

  /// <summary>
  /// <b>A drop pulses at full height even when its kick does not stand out</b>, and a
  /// build whose kick band holds only the low end of its strings does not pulse.
  ///
  /// Both cases were watched failing on 2026-09-30, one after the fix for the other. In
  /// a drop the bassline fills the kick band, so its kicks barely rise above their own
  /// last second, and a pulse sized by that sat at a fifth. The patch - letting the
  /// room's running-hot energy vouch for the beat - then pulsed a vocal and strings
  /// build at full, since a build runs hot by definition. What tells them apart is the
  /// kick band against this track's own kick, which is what is asserted: flat against
  /// its own second in the drop and still at the track's level, and at a third of it
  /// in the build while the rest of the room swells.
  /// </summary>
  [Fact]
  public void ADropPulsesFullyEvenWhenItsKickDoesNotStandOut() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    // The track's kick, held flat: nothing for a beat to stand out from.
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.9, Mids: 0.6, Highs: 0.6);
    harness.Engine.Render();
    harness.Clock.Advance(TimeSpan.FromSeconds(1));
    harness.BeatNow(index: 0);
    Assert.Equal(1.0, Brightness(harness.Engine.Render()), 3);

    // A second later the pulse is spent, and nothing holds the room up.
    harness.Clock.Advance(TimeSpan.FromSeconds(1));
    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 3);

    // The build: the kick band at a third of the track's kick, the strings swelling.
    harness.Clock.Advance(TimeSpan.FromSeconds(1));
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.3, Mids: 0.9, Highs: 0.8);
    harness.Engine.Render();
    harness.BeatNow(index: 1);
    double build = Brightness(harness.Engine.Render());
    Assert.True(build < 0.5, $"The build pulsed to {build:F3} on a kick band at a third of the track's kick.");
  }


  /// <summary>
  /// Between beats a room playing steadily rests on the floor: nothing but the pulse and
  /// a band doing something right now lifts a light, and a steady band is doing nothing.
  /// </summary>
  [Fact]
  public void ARoomHoldingItsUsualLevelRestsOnTheFloor() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 0.5, Mids: 0.5, Highs: 0.5);
    harness.BeatNow(index: 0);
    harness.Engine.Render();

    harness.Clock.Advance(TimeSpan.FromSeconds(1));
    Assert.Equal(0.15, Brightness(harness.Engine.Render()), 3);
  }

  /// <summary>
  /// <b>A beat with no kick under it does not pulse the room.</b>
  ///
  /// A grid keeps publishing beats through a breakdown - Link is a clock, and the audio
  /// detector holds its timeline - so the lights were firing a synchronous pulse right
  /// through a passage with no kick in it. Scaling that by how loud the room was made it
  /// quieter and left it synchronous, and it is the unison rather than the brightness
  /// that gives it away: the room is announcing a beat nobody can hear.
  ///
  /// What carries the break is the other half of the same arrangement, and it is asserted
  /// here rather than left implied: with the pulse out of the way the lights follow their
  /// own bands, so the one whose band is hitting is lifted and the one whose band is idle
  /// is not. There is no break *mode* - this is what the room already does once the pulse
  /// stops sitting on top of it.
  /// </summary>
  [Fact]
  public void ABeatWithNoKickUnderItLeavesTheRoomToTheBandsThatAreHitting() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 0.5, Mids: 0.3, Highs: 0.1);
    RenderRoom(harness, 0, 1);

    // The break: the kick has gone, the hats have not.
    harness.Heard.Bands = new SpectrumLevels(Kick: 0.2, Mids: 0.3, Highs: 0.3);
    harness.BeatNow(index: 0);
    RiseOver(harness, 100, 0, 1);

    (_, HueColor[] lights) = RenderRoom(harness, 0, 1);

    Assert.True(
      Brightness(lights[0]) < 0.2,
      $"The beat pulsed a room with no kick in it: the kick light is at {Brightness(lights[0]):F3}.");
    Assert.True(
      Brightness(lights[1]) > Brightness(lights[0]),
      $"The band that is still hitting should carry the break, and is at {Brightness(lights[1]):F3} against {Brightness(lights[0]):F3}.");
  }

  /// <summary>
  /// A finished track leaves the lights at their resting level rather than going on
  /// flashing, which is the form the problem was first noticed in: a grid driven by a
  /// clock publishes beats whether or not anything is playing, and before this the room
  /// answered every one of them at full height.
  ///
  /// Resting and not off, on the argument the floor has always carried: a room that
  /// fades out altogether is indistinguishable from a stream that has dropped.
  /// </summary>
  [Fact]
  public void WhenTheMusicStopsTheRoomSettlesRatherThanGoingOnPulsing() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 1, Highs: 1);
    harness.BeatNow(index: 0);
    harness.Engine.Render();

    harness.Heard.Bands = new SpectrumLevels(Kick: 0, Mids: 0, Highs: 0);
    harness.Clock.Advance(TimeSpan.FromSeconds(1));
    harness.BeatNow(index: 2);

    (HueColor shared, HueColor[] lights) = RenderRoom(harness, 0, 0.5, 1);

    Assert.Equal(0.15, Brightness(shared), 3);
    Assert.All(lights, light => Assert.Equal(0.15, Brightness(light), 3));
  }

  /// <summary>
  /// A build with no audio project, a closed device and a silent room all arrive here,
  /// and all three mean the same thing: no opinion about which lights should lead. What
  /// Flux did for the whole of Phase 3 is the right answer to that.
  /// </summary>
  [Fact]
  public void WithNothingBeingHeardEveryLightGetsTheRoomsOwnEnvelope() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });

    harness.BeatNow(index: 0);

    (HueColor shared, HueColor[] lights) = RenderRoom(harness, 0, 0.5, 1);

    Assert.All(lights, light => Assert.Equal(shared, light));
  }

  [Fact]
  public void AFrameWithNoEnergyInAnyBandLightsTheRoomEvenly() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 240 });
    harness.Heard.Bands = new SpectrumLevels(Kick: 0, Mids: 0, Highs: 0);

    harness.BeatNow(index: 0);

    (HueColor shared, HueColor[] lights) = RenderRoom(harness, 0, 1);

    Assert.All(lights, light => Assert.Equal(shared, light));
  }

  /// <summary>
  /// Somebody who turns the pulse off asked for one steady colour, not for a room that
  /// shimmers by position. The envelope collapsing to a point is what makes that fall
  /// out rather than needing a branch.
  /// </summary>
  [Fact]
  public void WithThePulseOffTheSpectrumChangesNothing() {
    EngineHarness harness = new EngineHarness(LightSettings.Default with { PulseMs = 0 });
    harness.Heard.Bands = new SpectrumLevels(Kick: 1, Mids: 0, Highs: 0);

    harness.BeatNow(index: 0);

    (HueColor shared, HueColor[] lights) = RenderRoom(harness, 0, 1);

    Assert.All(lights, light => Assert.Equal(shared, light));
  }
}
