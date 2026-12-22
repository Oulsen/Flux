using Xunit;

namespace Flux.Hue.Tests;

// A stream the bridge drops while it runs. The bridge's answers are the only sign of it, so
// each test is a sequence of answers and what Flux makes of them.
public partial class HueStreamServiceTests {
  private static readonly Guid Flux = Guid.Parse("44444444-4444-4444-4444-444444444444");
  private static readonly Guid SomebodyElse = Guid.Parse("55555555-5555-5555-5555-555555555555");

  private static readonly HueArea Ours = Booth with { Streaming = true, Streamer = Flux };
  private static readonly HueArea Theirs = Booth with { Streaming = true, Streamer = SomebodyElse };

  private static readonly HueStreamService.RecoveryTimes Never = HueStreamService.RecoveryTimes.Default with {
    Every = TimeSpan.FromHours(1),
    Again = TimeSpan.FromHours(1),
    FirstRetry = TimeSpan.FromHours(1),
    LongestRetry = TimeSpan.FromHours(1),
  };

  private static readonly HueStreamService.RecoveryTimes Quick = HueStreamService.RecoveryTimes.Default with {
    Every = TimeSpan.FromMilliseconds(30),
    Again = TimeSpan.FromMilliseconds(15),
    Answer = TimeSpan.FromMilliseconds(100),
    FirstRetry = TimeSpan.FromMilliseconds(30),
    LongestRetry = TimeSpan.FromMilliseconds(60),
  };

  [Fact]
  public async Task AStreamTheBridgeDropsIsOpenedAgain() {
    Harness harness = await StreamingAsync();

    harness.Client.Areas = [Booth];

    await WaitUntilAsync(() => harness.Factory.Reopened.Sends > 0);

    HueStreamStatus status = harness.Service.Status();
    Assert.True(status.Running);
    Assert.False(status.Reopening);
    Assert.True(harness.Stream.Disposed);
    Assert.Equal(2, harness.Factory.Opens);
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is null);

    harness.Service.Stop();
  }

  [Fact]
  public async Task ADroppedStreamSaysSoWhileItIsBeingReopened() {
    Harness harness = await StreamingAsync(Quick with { FirstRetry = TimeSpan.FromHours(1), LongestRetry = TimeSpan.FromHours(1) });
    int changes = 0;
    harness.Service.Changed += () => Interlocked.Increment(ref changes);

    harness.Client.Areas = [Booth];
    await WaitUntilAsync(() => harness.Service.Status().Reopening && harness.Bridge.Connection.Message is not null && Volatile.Read(ref changes) > 0);

    // Not running: the room is dark, and a page reading "light sync on" is the defect.
    Assert.False(harness.Service.Status().Running);
    Assert.Contains("lost their stream", harness.Bridge.Connection.Message, StringComparison.Ordinal);

    // The second page to press start is watching the attempts, not being refused.
    Assert.True(await harness.Service.StartAsync(TestContext.Current.CancellationToken));
    Assert.Equal(1, harness.Factory.Opens);

    harness.Service.Stop();
    Assert.False(harness.Service.Status().Reopening);
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is null);
  }

  [Fact]
  public async Task ARoomAnotherApplicationTookIsNotTakenBack() {
    Harness harness = await StreamingAsync();

    harness.Client.Areas = [Theirs];

    await AssertGivenUpAsync(harness);
  }

  /// <summary>
  /// An application taking over stops the old session before it starts its own, so the room
  /// reads as free for a moment in between.
  /// </summary>
  [Fact]
  public async Task ARoomThatIsFreeForOneLookDuringATakeoverIsNotTakenBack() {
    Harness harness = await StreamingAsync();

    harness.Client.NextAreas.Enqueue([Booth]);
    harness.Client.Areas = [Theirs];

    await AssertGivenUpAsync(harness);
  }

  [Fact]
  public async Task ARoomTakenBetweenTheDropAndTheAttemptIsLeftAlone() {
    Harness harness = await StreamingAsync();

    harness.Client.NextAreas.Enqueue([Booth]);
    harness.Client.NextAreas.Enqueue([Booth]);
    harness.Client.Areas = [Theirs];

    await AssertGivenUpAsync(harness);
  }

  /// <summary>
  /// A handshake Flux gave up on can still get through, and then the bridge reports the room
  /// as busy with Flux itself. Reading that as another application would end the attempts.
  /// </summary>
  [Fact]
  public async Task ARoomStillHeldByFluxItselfIsWaitedFor() {
    Harness harness = await StreamingAsync();

    harness.Client.NextAreas.Enqueue([Booth]);
    harness.Client.NextAreas.Enqueue([Booth]);
    harness.Client.NextAreas.Enqueue([Ours]);
    harness.Client.NextAreas.Enqueue([Ours]);
    harness.Client.Areas = [Booth];

    await WaitUntilAsync(() => harness.Factory.Reopened.Sends > 0);
    Assert.Equal(2, harness.Factory.Opens);

    harness.Service.Stop();
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ABridgeThatGoesQuietIsReportedAndItsSessionLeftOpen(bool hangs) {
    Harness harness = await StreamingAsync();

    harness.Client.AreasHang = hangs;
    harness.Client.AreasThrows = hangs ? null : new HueBridgeException("no answer");
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is { } said && said.Contains("not answering", StringComparison.Ordinal));
    Assert.True(harness.Service.Status().Running);

    harness.Client.AreasHang = false;
    harness.Client.AreasThrows = null;
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is null);

    Assert.True(harness.Service.Status().Running);
    Assert.Equal(1, harness.Factory.Opens);

    harness.Service.Stop();
  }

  [Fact]
  public async Task StoppingWhileTheBridgeIsQuietTakesTheMessageAway() {
    Harness harness = await StreamingAsync();

    harness.Client.AreasThrows = new HueBridgeException("no answer");
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is not null);

    harness.Service.Stop();

    await WaitUntilAsync(() => harness.Bridge.Connection.Message is null);
  }

  [Fact]
  public async Task ABridgeThatRefusesTheReopeningIsTriedUntilSomebodyStopsIt() {
    Harness harness = await StreamingAsync();

    harness.Factory.Throws = new HueBridgeException("refused");
    harness.Client.Areas = [Booth];
    await WaitUntilAsync(() => harness.Factory.Opens >= 4);
    Assert.True(harness.Service.Status().Reopening);

    harness.Service.Stop();
    Assert.False(harness.Service.Status().Reopening);

    // One attempt may be past the point of being called off; none may follow it.
    await Task.Delay(50, TestContext.Current.CancellationToken);
    int opens = harness.Factory.Opens;
    await Task.Delay(300, TestContext.Current.CancellationToken);

    Assert.Equal(opens, harness.Factory.Opens);
    Assert.False(harness.Service.Status().Running);
    Assert.Null(harness.Bridge.Connection.Message);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ChoosingAnotherRoomOrForgettingTheBridgeEndsTheAttempts(bool forget) {
    Harness harness = await StreamingAsync(Quick with { FirstRetry = TimeSpan.FromHours(1), LongestRetry = TimeSpan.FromHours(1) }, Lounge);

    harness.Client.Areas = [Booth, Lounge];
    await WaitUntilAsync(() => harness.Service.Status().Reopening);

    if(forget) {
      await harness.Bridge.ForgetAsync(TestContext.Current.CancellationToken);
    } else {
      Assert.True(await harness.Bridge.SelectAreaAsync(Lounge.Id, TestContext.Current.CancellationToken));
    }

    await WaitUntilAsync(() => !harness.Service.Status().Reopening);
    Assert.Equal(1, harness.Factory.Opens);
  }

  [Fact]
  public async Task ARoomThatIsGoneFromTheBridgeEndsTheStreamAndSaysSo() {
    Harness harness = await StreamingAsync();

    harness.Client.Areas = [Lounge];

    await WaitUntilAsync(() => harness.Bridge.Connection.Message is { } said && said.Contains("no longer on the bridge", StringComparison.Ordinal));
    Assert.False(harness.Service.Status().Running);
    Assert.False(harness.Service.Status().Reopening);
    Assert.Equal(1, harness.Factory.Opens);
  }

  /// <summary>This computer losing its network makes the send itself fail, and the room is as dark.</summary>
  [Fact]
  public async Task AStreamThatEndsOnAFailedSendIsOpenedAgain() {
    Harness harness = await StreamingAsync();

    harness.Client.Areas = [Booth];
    harness.Stream.ThrowOnSend = true;

    await WaitUntilAsync(() => harness.Factory.Reopened.Sends > 0);
    Assert.True(harness.Service.Status().Running);

    harness.Service.Stop();
  }

  private static async Task<Harness> StreamingAsync(HueStreamService.RecoveryTimes? times = null, params HueArea[] others) {
    Harness harness = await Harness.ReadyAsync();
    harness.Service.Times = times ?? Quick;
    harness.Client.Areas = [Booth, .. others];
    await harness.Bridge.TryRefreshAreasAsync(TestContext.Current.CancellationToken);
    harness.Factory.Opening = () => harness.Client.Areas = [Ours, .. others];

    Assert.True(await harness.Service.StartAsync(TestContext.Current.CancellationToken));

    // Until the watch has seen the stream twice, so it knows which application Flux is.
    int seen = harness.Client.AreaCalls;
    await WaitUntilAsync(() => harness.Client.AreaCalls >= seen + 2);

    return harness;
  }

  private static async Task AssertGivenUpAsync(Harness harness) {
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is { } said && said.Contains("another application", StringComparison.Ordinal));
    await WaitUntilAsync(() => !harness.Service.Status().Reopening);

    Assert.False(harness.Service.Status().Running);
    Assert.Equal(1, harness.Factory.Opens);

    await Task.Delay(200, TestContext.Current.CancellationToken);
    Assert.Equal(1, harness.Factory.Opens);
    Assert.Contains("Booth", harness.Bridge.Connection.Message, StringComparison.Ordinal);
  }
}
