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
    LetGo = TimeSpan.FromMilliseconds(400),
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

  /// <summary>
  /// A question still open when the light sync stops, which then fails. Nobody is waiting
  /// for it any more, and an error nobody looked at is reported as a failure of Flux's own.
  /// </summary>
  [Fact]
  public async Task AQuestionThatFailsAfterTheStopIsNotAnUnobservedError() {
    string marker = Guid.NewGuid().ToString();
    int unobserved = 0;
    void Count(object? sender, UnobservedTaskExceptionEventArgs e) {
      if(e.Exception.ToString().Contains(marker, StringComparison.Ordinal)) {
        Interlocked.Increment(ref unobserved);
      }
    }

    TaskScheduler.UnobservedTaskException += Count;
    try {
      await AskStopAndFailAsync(marker);

      // An unobserved error is only noticed when the task that holds it is collected.
      for(int i = 0; i < 5; i++) {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        await Task.Delay(20, TestContext.Current.CancellationToken);
      }
    } finally {
      TaskScheduler.UnobservedTaskException -= Count;
    }

    Assert.Equal(0, unobserved);
  }

  /// <summary>Apart from the test, so that nothing of it is still held when the test looks.</summary>
  private static async Task AskStopAndFailAsync(string marker) {
    Harness harness = await Harness.ReadyAsync();
    TaskCompletionSource<IReadOnlyList<HueArea>> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    harness.Client.AreasAnswer = () => answer.Task;
    using CancellationTokenSource stop = new CancellationTokenSource();

    Task<HueAreaReading> reading = harness.Bridge.ReadAreaAsync(Booth.Id, TimeSpan.FromMinutes(1), stop.Token);
    await stop.CancelAsync();
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);

    answer.SetException(new HueBridgeException(marker));
  }

  /// <summary>
  /// A stop and an error from the bridge in the same instant. The error must not carry the
  /// loop past the place where it takes its message back.
  /// </summary>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task AStopWhileTheBridgeAnswersWithAnErrorStillTakesTheMessageAway(bool reopening) {
    Harness harness = await StreamingAsync();

    if(reopening) {
      harness.Factory.Throws = new HueBridgeException("refused");
      harness.Client.Areas = [Booth];
      await WaitUntilAsync(() => harness.Service.Status().Reopening);
    }

    harness.Client.AreasThrows = new HueBridgeException("no answer");
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is not null);

    TaskCompletionSource stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    harness.Client.AreasAsked = () => {
      harness.Service.Stop();
      stopped.TrySetResult();
    };
    await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    await WaitUntilAsync(() => harness.Bridge.Connection.Message is null);
    Assert.False(harness.Service.Status().Running);
    Assert.False(harness.Service.Status().Reopening);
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

  /// <summary>One answer that leaves the room out is not yet a room that was deleted.</summary>
  [Fact]
  public async Task ARoomMissingFromOneAnswerKeepsItsStream() {
    Harness harness = await StreamingAsync();

    harness.Client.NextAreas.Enqueue([]);
    await WaitUntilAsync(() => harness.Client.NextAreas.IsEmpty);
    int seen = harness.Client.AreaCalls;
    await WaitUntilAsync(() => harness.Client.AreaCalls >= seen + 3);

    Assert.True(harness.Service.Status().Running);
    Assert.Null(harness.Bridge.Connection.Message);
    Assert.Equal(1, harness.Factory.Opens);

    harness.Service.Stop();
  }

  /// <summary>An answer nobody foresaw must not end the watch, or the next drop goes unnoticed.</summary>
  [Fact]
  public async Task AnUnexpectedAnswerDoesNotEndTheWatch() {
    Harness harness = await StreamingAsync();

    harness.Client.AreasThrows = new InvalidOperationException("a web page instead of an answer");
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is not null);
    harness.Client.AreasThrows = null;
    harness.Client.Areas = [Booth];

    await WaitUntilAsync(() => harness.Factory.Reopened.Sends > 0);

    harness.Service.Stop();
  }

  [Fact]
  public async Task AnUnexpectedFailureWhileReopeningIsTriedAgain() {
    Harness harness = await StreamingAsync();

    harness.Factory.Throws = new InvalidOperationException("nobody foresaw this");
    harness.Client.Areas = [Booth];
    await WaitUntilAsync(() => harness.Factory.Opens >= 3);
    Assert.True(harness.Service.Status().Reopening);

    harness.Factory.Throws = null;
    await WaitUntilAsync(() => harness.Factory.Reopened.Sends > 0);

    harness.Service.Stop();
  }

  /// <summary>
  /// The handshake cannot be called off, so a stop walks away from it. The session it still
  /// produces would hold the bridge's one slot with nobody sending to it.
  /// </summary>
  [Fact]
  public async Task ASessionThatOpensAfterAStopIsClosed() {
    Harness harness = await StreamingAsync();

    TaskCompletionSource handshake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    harness.Factory.Handshake = handshake;
    harness.Client.Areas = [Booth];
    await WaitUntilAsync(() => harness.Factory.Opens == 2);

    harness.Service.Stop();
    Assert.False(harness.Factory.Reopened.Disposed);
    handshake.SetResult();

    await WaitUntilAsync(() => harness.Factory.Reopened.Disposed);
    Assert.False(harness.Service.Status().Running);
    Assert.Equal(0, harness.Factory.Reopened.Sends);
  }

  /// <summary>The bridge serves one stream, so one starting in another room ends this one.</summary>
  [Theory]
  [InlineData(0)]
  [InlineData(2)]
  public async Task AnApplicationStreamingToAnotherRoomIsLeftAlone(int looksBeforeItShows) {
    Harness harness = await StreamingAsync(times: null, Lounge);

    for(int look = 0; look < looksBeforeItShows; look++) {
      harness.Client.NextAreas.Enqueue([Booth, Lounge]);
    }

    harness.Client.Areas = [Booth, Lounge with { Streaming = true, Streamer = SomebodyElse }];

    await WaitUntilAsync(() => harness.Bridge.Connection.Message is { } said && said.Contains("Lounge", StringComparison.Ordinal));
    await WaitUntilAsync(() => !harness.Service.Status().Reopening);
    await Task.Delay(200, TestContext.Current.CancellationToken);

    Assert.False(harness.Service.Status().Running);
    Assert.Equal(1, harness.Factory.Opens);
  }

  /// <summary>
  /// A stream that ends before the first look leaves Flux without its own id, and the bridge
  /// still calls the room busy with the session that just ended.
  /// </summary>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ABusyRoomWithNobodysNameKnownIsWaitedForAndThenLeftAlone(bool letsGo) {
    Harness harness = await Harness.ReadyAsync();
    harness.Service.Times = Quick with { Every = TimeSpan.FromHours(1), Again = TimeSpan.FromHours(1) };
    harness.Factory.Opening = () => harness.Client.Areas = [Ours];
    harness.Stream.ThrowOnSend = true;

    Assert.True(await harness.Service.StartAsync(TestContext.Current.CancellationToken));
    await WaitUntilAsync(() => harness.Service.Status().Reopening);

    if(letsGo) {
      int seen = harness.Client.AreaCalls;
      await WaitUntilAsync(() => harness.Client.AreaCalls >= seen + 2);
      harness.Client.Areas = [Booth];
      await WaitUntilAsync(() => harness.Factory.Reopened.Sends > 0);
      harness.Service.Stop();
    } else {
      await AssertGivenUpAsync(harness);
    }
  }

  /// <summary>The watch takes back its own message and nobody else's.</summary>
  [Fact]
  public async Task ABridgeThatAnswersAgainLeavesAnotherMessageStanding() {
    Harness harness = await StreamingAsync();

    harness.Client.AreasThrows = new HueBridgeException("no answer");
    await WaitUntilAsync(() => harness.Bridge.Connection.Message is not null);
    harness.Bridge.Note("something else");
    harness.Client.AreasThrows = null;

    int seen = harness.Client.AreaCalls;
    await WaitUntilAsync(() => harness.Client.AreaCalls >= seen + 3);
    Assert.Equal("something else", harness.Bridge.Connection.Message);

    harness.Service.Stop();
  }

  /// <summary>Whether the session lived through the silence or had to be opened again.</summary>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task LightsThatComeBackTakeAFailedRefreshOffThePage(bool sessionSurvives) {
    Harness harness = await StreamingAsync();

    harness.Client.AreasThrows = new HueBridgeException("no answer");
    await harness.Bridge.RefreshAsync(TestContext.Current.CancellationToken);
    Assert.Equal(HueConnectionState.Failed, harness.Bridge.Connection.State);

    harness.Client.Areas = [sessionSurvives ? Ours : Booth];
    harness.Client.AreasThrows = null;
    await WaitUntilAsync(() => harness.Factory.Opens == (sessionSurvives ? 1 : 2) && harness.Bridge.Connection.State == HueConnectionState.Ready);

    await WaitUntilAsync(() => harness.Bridge.Connection.Message is null && harness.Service.Status().Running);
    harness.Service.Stop();
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ABridgeThatComesBackAtAnotherAddressIsFound(bool whileReopening) {
    Harness harness = await StreamingAsync(Quick with { Search = TimeSpan.FromMilliseconds(50) });
    HueBridge moved = harness.Bridge.Connection.Bridge! with { Address = "192.168.1.77" };

    if(whileReopening) {
      harness.Factory.Throws = new HueBridgeException("not yet");
      harness.Client.Areas = [Booth];
      await WaitUntilAsync(() => harness.Service.Status().Reopening);
      harness.Factory.Throws = null;
    }

    harness.Client.LivesAt = moved.Address;
    harness.Client.Areas = [Booth];
    harness.Client.Bridges = [moved];
    harness.Client.AtAddress[moved.Address] = moved;

    await WaitUntilAsync(() => harness.Factory.Reopened.Sends > 0);
    Assert.Equal(moved, harness.Bridge.Connection.Bridge);

    harness.Service.Stop();
  }

  [Fact]
  public async Task ABridgeForgottenDuringTheSearchStaysForgotten() {
    Harness harness = await Harness.ReadyAsync();
    HueBridge moved = harness.Bridge.Connection.Bridge! with { Address = "192.168.1.77" };
    TaskCompletionSource<IReadOnlyList<HueBridge>> answer = new TaskCompletionSource<IReadOnlyList<HueBridge>>();
    harness.Client.DiscoverAnswer = () => answer.Task;
    harness.Client.AtAddress[moved.Address] = moved;

    Task search = harness.Bridge.FindMovedBridgeAsync(TestContext.Current.CancellationToken);
    await harness.Bridge.ForgetAsync(TestContext.Current.CancellationToken);
    answer.SetResult([moved]);
    await search;

    Assert.Null(harness.Bridge.Connection.Bridge);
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
