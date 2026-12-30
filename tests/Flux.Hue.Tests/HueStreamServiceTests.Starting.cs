using Xunit;

namespace Flux.Hue.Tests;

// Another room chosen or the bridge forgotten while the stream is still opening, and a start
// pressed while an earlier stream or attempt is on its way out. The bridge is slow on purpose:
// its answer to the pre-flight, its handshake, or the pump's send waits for the test.
public partial class HueStreamServiceTests {
  [Fact]
  public async Task ChoosingAnotherRoomDuringTheHandshakeEndsTheStart() {
    Harness harness = await TwoRoomsAsync();
    TaskCompletionSource handshake = HoldHandshake(harness);
    Task<bool> starting = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    await WaitUntilAsync(() => harness.Factory.Opens == 1);
    harness.Bridge.Note("Said before the start ended.");

    Assert.True(await harness.Bridge.SelectAreaAsync(Lounge.Id, TestContext.Current.CancellationToken));

    Assert.False(await starting.WaitAsync(Patience, TestContext.Current.CancellationToken));
    Assert.False(harness.Service.Status().Running);

    // Nothing was seen to work, so what is on screen stays there.
    Assert.Equal("Said before the start ended.", harness.Bridge.Connection.Message);

    // The handshake cannot be cancelled, so it gets through after all.
    handshake.SetResult();
    await WaitUntilAsync(() => harness.Stream.Disposed);
    Assert.Equal(0, harness.Stream.Sends);
    Assert.False(harness.Service.Status().Running);
  }

  [Fact]
  public async Task ForgettingTheBridgeDuringTheHandshakeLeavesNoStream() {
    Harness harness = await Harness.ReadyAsync();
    TaskCompletionSource handshake = HoldHandshake(harness);
    Task<bool> starting = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    await WaitUntilAsync(() => harness.Factory.Opens == 1);

    await harness.Bridge.ForgetAsync(TestContext.Current.CancellationToken);

    Assert.False(await starting.WaitAsync(Patience, TestContext.Current.CancellationToken));
    handshake.SetResult();
    await WaitUntilAsync(() => harness.Stream.Disposed);
    Assert.Equal(0, harness.Stream.Sends);
    Assert.False(harness.Service.Status().Running);
  }

  /// <summary>
  /// The choice waits behind the pre-flight's own question to the bridge, so it lands just as
  /// that question is answered.
  /// </summary>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task AChangeAskedForDuringThePreFlightLeavesNoStream(bool forget) {
    Harness harness = await TwoRoomsAsync();
    TaskCompletionSource handshake = HoldHandshake(harness);
    TaskCompletionSource<IReadOnlyList<HueArea>> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    harness.Client.AreasAnswer = () => answer.Task;
    Task<bool> starting = harness.Service.StartAsync(TestContext.Current.CancellationToken);

    Task changing = forget
      ? harness.Bridge.ForgetAsync(TestContext.Current.CancellationToken)
      : harness.Bridge.SelectAreaAsync(Lounge.Id, TestContext.Current.CancellationToken);
    answer.SetResult([Booth, Lounge]);
    await changing;

    Assert.False(await starting.WaitAsync(Patience, TestContext.Current.CancellationToken));
    handshake.SetResult();
    await WaitUntilAsync(() => harness.Factory.Opens == 0 || harness.Stream.Disposed);
    Assert.False(harness.Service.Status().Running);
    Assert.Equal(0, harness.Stream.Sends);
  }

  /// <summary>
  /// Pressed before the first attempt has wound down, so a yes here would be about a stream
  /// that is never going to open.
  /// </summary>
  [Fact]
  public async Task AStartRightAfterAnotherRoomIsChosenOpensThatRoom() {
    Harness harness = await TwoRoomsAsync();
    TaskCompletionSource handshake = HoldHandshake(harness);
    Task<bool> first = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    await WaitUntilAsync(() => harness.Factory.Opens == 1);

    Assert.True(await harness.Bridge.SelectAreaAsync(Lounge.Id, TestContext.Current.CancellationToken));
    harness.Factory.Handshake = null;

    Assert.True(await harness.Service.StartAsync(TestContext.Current.CancellationToken));
    Assert.False(await first.WaitAsync(Patience, TestContext.Current.CancellationToken));
    Assert.Equal([Booth.Id, Lounge.Id], harness.Factory.Rooms);

    handshake.SetResult();
    await WaitUntilAsync(() => harness.Stream.Disposed);
    Assert.True(harness.Service.Status().Running);
    Assert.False(harness.Factory.Reopened.Disposed);

    harness.Service.Stop();
  }

  /// <summary>
  /// The pre-flight reads the rooms itself, and every page's change is announced the same way,
  /// so most of what arrives during a start says nothing about its room.
  /// </summary>
  [Fact]
  public async Task NewsAboutTheSameRoomDoesNotEndTheStart() {
    Harness harness = await Harness.ReadyAsync();
    TaskCompletionSource handshake = HoldHandshake(harness);
    Task<bool> starting = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    await WaitUntilAsync(() => harness.Factory.Opens == 1);

    await harness.Bridge.TryRefreshAreasAsync(TestContext.Current.CancellationToken);
    Assert.True(harness.Bridge.TrySetLatencyOffset(40));
    Assert.True(await harness.Bridge.SelectAreaAsync(Booth.Id, TestContext.Current.CancellationToken));
    handshake.SetResult();

    Assert.True(await starting.WaitAsync(Patience, TestContext.Current.CancellationToken));
    Assert.True(harness.Service.Status().Running);

    harness.Service.Stop();
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task ChoosingAnotherRoomWhileADroppedStreamIsReopenedCallsThatOff(bool duringTheHandshake) {
    Harness harness = await TwoRoomsAsync();
    harness.Service.Times = duringTheHandshake
      ? Quick
      : Quick with { FirstRetry = TimeSpan.FromHours(1), LongestRetry = TimeSpan.FromHours(1) };
    harness.Factory.Opening = () => harness.Client.Areas = [Ours, Lounge];
    Assert.True(await harness.Service.StartAsync(TestContext.Current.CancellationToken));
    TaskCompletionSource handshake = HoldHandshake(harness);
    int changes = 0;

    harness.Client.Areas = [Booth, Lounge];
    await WaitUntilAsync(() => duringTheHandshake ? harness.Factory.Opens == 2 : harness.Service.Status().Reopening);
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is not null);
    harness.Service.Changed += () => Interlocked.Increment(ref changes);

    Assert.True(await harness.Bridge.SelectAreaAsync(Lounge.Id, TestContext.Current.CancellationToken));

    Assert.False(harness.Service.Status().Reopening);
    Assert.False(harness.Service.Status().Running);
    await WaitUntilAsync(() => Volatile.Read(ref changes) > 0 && harness.Bridge.Connection.Message is null);

    // The new room is started at once, and is the only one opened from here on.
    harness.Factory.Handshake = null;
    harness.Service.Times = Never;
    Assert.True(await harness.Service.StartAsync(TestContext.Current.CancellationToken));
    Assert.Equal(Lounge.Id, harness.Factory.Rooms[^1]);
    Assert.Equal(duringTheHandshake ? 3 : 2, harness.Factory.Opens);

    handshake.SetResult();
    if(duringTheHandshake) {
      await WaitUntilAsync(() => harness.Factory.Reopened.Disposed);
    }

    harness.Service.Stop();
  }

  [Fact]
  public async Task AStartRightAfterAStopDuringThePreFlightOpensTheLights() {
    Harness harness = await Harness.ReadyAsync();
    TaskCompletionSource<IReadOnlyList<HueArea>> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    harness.Client.AreasAnswer = () => answer.Task;
    Task<bool> first = harness.Service.StartAsync(TestContext.Current.CancellationToken);

    harness.Service.Stop();
    Task<bool> second = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    answer.SetResult([Booth]);

    Assert.True(await second.WaitAsync(Patience, TestContext.Current.CancellationToken));
    Assert.False(await first.WaitAsync(Patience, TestContext.Current.CancellationToken));
    Assert.True(harness.Service.Status().Running);
    Assert.Equal(1, harness.Factory.Opens);

    harness.Service.Stop();
  }

  /// <summary>
  /// The handshake goes on after the stop, and the bridge would leave a second one beside it
  /// unanswered.
  /// </summary>
  [Fact]
  public async Task AStartRightAfterAStopDuringTheHandshakeWaitsForThatHandshake() {
    Harness harness = await Harness.ReadyAsync();
    TaskCompletionSource handshake = HoldHandshake(harness);
    Task<bool> first = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    await WaitUntilAsync(() => harness.Factory.Opens == 1);

    Task stopping = harness.Service.StopAsync();
    Assert.False(await first.WaitAsync(Patience, TestContext.Current.CancellationToken));
    harness.Factory.Handshake = null;
    bool oldOneClosedFirst = false;
    harness.Factory.Opening = () => oldOneClosedFirst = harness.Stream.Disposed;
    Task<bool> second = harness.Service.StartAsync(TestContext.Current.CancellationToken);

    Assert.False(second.IsCompleted);
    Assert.Equal(1, harness.Factory.Opens);
    handshake.SetResult();

    Assert.True(await second.WaitAsync(Patience, TestContext.Current.CancellationToken));
    await stopping.WaitAsync(Patience, TestContext.Current.CancellationToken);
    Assert.True(oldOneClosedFirst, "two sessions were open at once");
    Assert.True(harness.Service.Status().Running);
    Assert.Equal(2, harness.Factory.Opens);

    harness.Service.Stop();
  }

  /// <summary>The pump is held in a send, so the old room's stream is still open when start is pressed.</summary>
  [Fact]
  public async Task AStartRightAfterAnotherRoomIsChosenWithTheLightsOnOpensThatRoom() {
    Harness harness = await StreamingWithThePumpHeldAsync();
    bool oldOneClosedFirst = false;
    harness.Factory.Opening = () => oldOneClosedFirst = harness.Stream.Disposed;

    Assert.True(await harness.Bridge.SelectAreaAsync(Lounge.Id, TestContext.Current.CancellationToken));
    Task<bool> second = harness.Service.StartAsync(TestContext.Current.CancellationToken);

    // No answer yet: the bridge has one session, and the old one still holds it.
    Assert.False(second.IsCompleted);
    Assert.Equal(1, harness.Factory.Opens);
    harness.Stream.ReleaseSends();

    Assert.True(await second.WaitAsync(Patience, TestContext.Current.CancellationToken));
    Assert.Equal([Booth.Id, Lounge.Id], harness.Factory.Rooms);
    Assert.True(oldOneClosedFirst, "two streams were open at once");
    Assert.True(harness.Service.Status().Running);

    harness.Service.Stop();
  }

  [Fact]
  public async Task AStartWhileAnOpenStreamIsStillClosingOpensANewOne() {
    Harness harness = await StreamingWithThePumpHeldAsync();
    Task stopping = harness.Service.StopAsync();
    await WaitUntilAsync(() => !harness.Service.Status().Running);
    Assert.False(stopping.IsCompleted);

    Task<bool> second = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    harness.Stream.ReleaseSends();

    Assert.True(await second.WaitAsync(Patience, TestContext.Current.CancellationToken));
    await stopping.WaitAsync(Patience, TestContext.Current.CancellationToken);
    Assert.True(harness.Service.Status().Running);
    Assert.Equal(2, harness.Factory.Opens);

    harness.Service.Stop();
  }

  [Fact]
  public async Task AStopEndsAStartThatWaitsForTheOldStreamToClose() {
    Harness harness = await StreamingWithThePumpHeldAsync();
    Assert.True(await harness.Bridge.SelectAreaAsync(Lounge.Id, TestContext.Current.CancellationToken));
    Task<bool> second = harness.Service.StartAsync(TestContext.Current.CancellationToken);

    Task stopping = harness.Service.StopAsync();

    Assert.False(await second.WaitAsync(Patience, TestContext.Current.CancellationToken));
    harness.Stream.ReleaseSends();
    await stopping.WaitAsync(Patience, TestContext.Current.CancellationToken);
    Assert.False(harness.Service.Status().Running);
    Assert.Equal(1, harness.Factory.Opens);
  }

  /// <summary>Flux closing right after a room change must not leave the bridge's session held.</summary>
  [Fact]
  public async Task DisposingRightAfterAnotherRoomIsChosenWaitsForTheStreamToClose() {
    Harness harness = await StreamingWithThePumpHeldAsync();
    Assert.True(await harness.Bridge.SelectAreaAsync(Lounge.Id, TestContext.Current.CancellationToken));

    Task disposing = Task.Run(harness.Service.Dispose, TestContext.Current.CancellationToken);
    harness.Stream.ReleaseSends();
    await disposing.WaitAsync(Patience, TestContext.Current.CancellationToken);

    Assert.True(harness.Stream.Disposed);
  }

  /// <summary>
  /// The old handshake got through on the bridge although its start was stopped, so the bridge
  /// calls the room busy, and that is Flux itself and no other application.
  /// </summary>
  [Fact]
  public async Task AStartWaitsForARoomThatFluxItselfStillHolds() {
    Harness harness = await HeldByAStoppedStartAsync(Quick);

    Task<bool> second = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    int seen = harness.Client.AreaCalls;
    await WaitUntilAsync(() => harness.Client.AreaCalls >= seen + 2);
    Assert.False(second.IsCompleted);
    harness.Client.Areas = [Booth];

    Assert.True(await second.WaitAsync(Patience, TestContext.Current.CancellationToken));
    Assert.True(harness.Service.Status().Running);

    harness.Service.Stop();
  }

  [Fact]
  public async Task AStartGivesUpOnARoomThatStaysBusyAfterAStop() {
    Harness harness = await HeldByAStoppedStartAsync(Quick with { LetGo = TimeSpan.FromMilliseconds(200) });

    Assert.False(await harness.Service.StartAsync(TestContext.Current.CancellationToken).WaitAsync(Patience, TestContext.Current.CancellationToken));

    Assert.Contains("another application", harness.Bridge.Connection.Message);
  }

  [Fact]
  public async Task AStartIsRefusedAtOnceWhenAnotherApplicationTookTheRoomAfterAStop() {
    Harness harness = await Harness.ReadyAsync();
    harness.Service.Times = Quick with { LetGo = TimeSpan.FromHours(1) };
    harness.Factory.Opening = () => harness.Client.Areas = [Ours];
    Assert.True(await harness.Service.StartAsync(TestContext.Current.CancellationToken));

    // Until the watch has seen the stream twice, so it knows which application Flux is.
    int seen = harness.Client.AreaCalls;
    await WaitUntilAsync(() => harness.Client.AreaCalls >= seen + 2);
    harness.Service.Stop();
    harness.Client.Areas = [Ours with { Streamer = Guid.NewGuid() }];

    Assert.False(await harness.Service.StartAsync(TestContext.Current.CancellationToken).WaitAsync(Patience, TestContext.Current.CancellationToken));

    Assert.Contains("another application", harness.Bridge.Connection.Message);
  }

  /// <summary>The refused start never held the room, so the next one has nothing to wait for.</summary>
  [Fact]
  public async Task PressingStartAgainInARoomOfAnotherApplicationIsRefusedAtOnce() {
    Harness harness = await Harness.ReadyAsync();
    harness.Service.Times = Quick with { LetGo = TimeSpan.FromHours(1) };
    harness.Client.Areas = [Theirs];
    Assert.False(await harness.Service.StartAsync(TestContext.Current.CancellationToken));

    Assert.False(await harness.Service.StartAsync(TestContext.Current.CancellationToken).WaitAsync(Patience, TestContext.Current.CancellationToken));
  }

  /// <summary>A start that was stopped before the bridge answered, and a bridge that then calls the room busy.</summary>
  private static async Task<Harness> HeldByAStoppedStartAsync(HueStreamService.RecoveryTimes times) {
    Harness harness = await Harness.ReadyAsync();
    harness.Service.Times = times;
    TaskCompletionSource handshake = HoldHandshake(harness);
    Task<bool> first = harness.Service.StartAsync(TestContext.Current.CancellationToken);
    await WaitUntilAsync(() => harness.Factory.Opens == 1);

    Task stopping = harness.Service.StopAsync();
    Assert.False(await first.WaitAsync(Patience, TestContext.Current.CancellationToken));
    harness.Factory.Handshake = null;
    handshake.SetResult();
    await stopping.WaitAsync(Patience, TestContext.Current.CancellationToken);
    harness.Client.Areas = [Ours];

    return harness;
  }

  private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

  private static async Task<Harness> StreamingWithThePumpHeldAsync() {
    Harness harness = await TwoRoomsAsync();
    harness.Stream.HoldSends();
    Assert.True(await harness.Service.StartAsync(TestContext.Current.CancellationToken));
    await WaitUntilAsync(() => harness.Stream.Sends > 0);

    return harness;
  }

  private static TaskCompletionSource HoldHandshake(Harness harness) {
    return harness.Factory.Handshake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  }

  private static async Task<Harness> TwoRoomsAsync() {
    Harness harness = await Harness.ReadyAsync();
    harness.Client.Areas = [Booth, Lounge];
    await harness.Bridge.TryRefreshAreasAsync(TestContext.Current.CancellationToken);

    return harness;
  }
}
