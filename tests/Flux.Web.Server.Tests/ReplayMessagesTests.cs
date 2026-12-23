using Flux.Audio;
using Flux.Beat;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Xunit;

namespace Flux.Web.Server.Tests;

/// <summary>The replay frame, the two commands on a replay, and what a run without one answers.</summary>
public sealed class ReplayMessagesTests {
  [Fact]
  public async Task TellsAnArrivingClientWhereTheReplayIs() {
    FakeReplay replay = new FakeReplay { Status = new ReplayStatus(12.3, 90, true) };
    await using Page page = await Page.OpenAsync(replay);

    JsonElement data = await page.NextAsync("replay");

    Assert.Equal(12.3, data.GetProperty("position").GetDouble());
    Assert.Equal(90, data.GetProperty("duration").GetDouble());
    Assert.True(data.GetProperty("playing").GetBoolean());
  }

  [Fact]
  public async Task PlaysAndJumps() {
    FakeReplay replay = new FakeReplay { Status = new ReplayStatus(0, 90, false) };
    await using Page page = await Page.OpenAsync(replay);
    await page.NextAsync("replay");

    page.Send("""{"type":"setReplayPlaying","data":{"playing":true}}""");
    page.Send("""{"type":"seekReplay","data":{"position":42}}""");
    await page.SettleAsync();

    Assert.Equal([true], replay.Playing);
    Assert.Equal([42], replay.Seeks);
  }

  [Theory]
  [InlineData("""{"type":"setReplayPlaying","data":{"playing":1}}""", "invalid_data")]
  [InlineData("""{"type":"seekReplay","data":{"position":"1:00"}}""", "invalid_data")]
  [InlineData("""{"type":"seekReplay","data":{"position":900}}""", "rejected")]
  public async Task RefusesWhatItCannotDo(string message, string code) {
    FakeReplay replay = new FakeReplay { Status = new ReplayStatus(0, 90, false) };
    await using Page page = await Page.OpenAsync(replay);
    await page.NextAsync("replay");

    page.Send(message);

    Assert.Equal(code, (await page.NextAsync("error")).GetProperty("code").GetString());
  }

  [Theory]
  [InlineData("""{"type":"setReplayPlaying","data":{"playing":true}}""")]
  [InlineData("""{"type":"seekReplay","data":{"position":1}}""")]
  public async Task RejectsBothCommandsAndSendsNoFrameWithoutARecording(string message) {
    await using Page page = await Page.OpenAsync(new FakeReplay());

    page.Send(message);

    Assert.Equal("rejected", (await page.NextAsync("error")).GetProperty("code").GetString());
  }

  [Fact]
  public async Task BroadcastsOnlyWhatHasChanged() {
    FakeReplay replay = new FakeReplay { Status = new ReplayStatus(1, 90, true) };
    await using Page page = await Page.OpenAsync(replay);
    await page.NextAsync("replay");
    using ReplayBroadcaster broadcaster = new ReplayBroadcaster(page.Hub, replay);

    // The client is registered by the time it has been answered.
    await page.SettleAsync();

    Assert.True(broadcaster.TryBroadcast());
    Assert.False(broadcaster.TryBroadcast());

    replay.Status = new ReplayStatus(1.3, 90, true);
    Assert.True(broadcaster.TryBroadcast());
  }

  private sealed class FakeReplay: IAudioReplay {
    public ReplayStatus? Status { get; set; }

    public List<bool> Playing { get; } = [];

    public List<double> Seeks { get; } = [];

    public void SetPlaying(bool playing) {
      this.Playing.Add(playing);
    }

    public bool TrySeek(double seconds) {
      if(this.Status is not ReplayStatus now || seconds >= now.DurationSeconds) {
        return false;
      }

      this.Seeks.Add(seconds);
      return true;
    }
  }

  /// <summary>One connected client, past the greeting and the stage.</summary>
  private sealed class Page: IAsyncDisposable {
    private readonly FakeWebSocket socket = new FakeWebSocket();
    private Task? serving;

    private Page(SocketHub hub) {
      this.Hub = hub;
    }

    public SocketHub Hub { get; }

    public static async Task<Page> OpenAsync(IAudioReplay replay) {
      BeatOptions beat = new BeatOptions();
      MonotonicClock clock = new MonotonicClock();
      SyncSourceManager sources = new SyncSourceManager(
        new BeatGrid(clock, beat.Quantum, beat.StaleAfter),
        Options.Create(beat),
        settings: null,
        NullLogger<SyncSourceManager>.Instance);

      Page page = new Page(new SocketHub(
        Options.Create(new WebOptions()),
        Options.Create(beat),
        sources,
        new ManualSource(clock, sources),
        audio: null,
        hue: null,
        stream: null,
        new StageService(new MemoryStageSettingsStore()),
        updates: null,
        new FakeHostLifetime(),
        NullLogger<SocketHub>.Instance,
        replay: replay));

      page.serving = page.Hub.ServeAsync(page.socket, CancellationToken.None, thisPc: true);
      await page.NextAsync("hello");
      await page.NextAsync("stage");

      return page;
    }

    public void Send(string json) {
      this.socket.Client(json);
    }

    public async Task<JsonElement> NextAsync(string type) {
      using JsonDocument frame = JsonDocument.Parse(await this.socket.NextAsync());
      Assert.Equal(type, frame.RootElement.GetProperty("type").GetString());

      return frame.RootElement.GetProperty("data").Clone();
    }

    /// <summary>A pong proves everything sent before the ping has been acted on.</summary>
    public async Task SettleAsync() {
      this.Send("""{"type":"ping","data":{"t":7}}""");
      await this.NextAsync("pong");
    }

    public async ValueTask DisposeAsync() {
      this.socket.ClientClose();
      await this.serving!;
      this.socket.Dispose();
    }
  }
}
