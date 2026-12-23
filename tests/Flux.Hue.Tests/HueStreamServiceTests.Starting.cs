using Xunit;

namespace Flux.Hue.Tests;

// Another room chosen, or the bridge forgotten, while the stream is still opening. The bridge
// is slow on purpose: its answer to the pre-flight, or its handshake, waits for the test.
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

  private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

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
