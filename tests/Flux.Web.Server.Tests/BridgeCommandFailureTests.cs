using Flux.Beat;
using Flux.Hue;
using Flux.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Xunit;

namespace Flux.Web.Server.Tests;

/// <summary>
/// A bridge command that fails for a reason of its own - a settings file that cannot be
/// written - is answered and logged, not left to vanish on a task nobody awaits.
/// </summary>
public sealed class BridgeCommandFailureTests {
  private static readonly HueBridge Bridge = new HueBridge("ecb5fafffe0d1234", "192.168.1.51");
  private static readonly HueArea Booth = new HueArea(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Booth", 3, Streaming: true);

  [Fact]
  public async Task AnAreaThatCannotBeSavedIsAnsweredAsRejectedAndLogged() {
    RecordingLogger<SocketHub> log = new RecordingLogger<SocketHub>();
    ThrowingSettingsStore settings = new ThrowingSettingsStore();
    (SocketHub hub, HueBridgeService service) = await PairedAsync(settings, log);
    FakeWebSocket socket = new FakeWebSocket();
    Task serving = hub.ServeAsync(socket, CancellationToken.None, thisPc: true);
    for(int frame = 0; frame < 3; frame++) {
      await socket.NextAsync();
    }

    settings.Fails = true;
    socket.Client($$$"""{"type":"selectArea","data":{"areaId":"{{{Booth.Id}}}"}}""");

    using JsonDocument error = JsonDocument.Parse(await socket.NextAsync());
    Assert.Equal("error", error.RootElement.GetProperty("type").GetString());
    Assert.Equal("rejected", error.RootElement.GetProperty("data").GetProperty("code").GetString());
    Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Error is IOException);
    Assert.Null(service.Connection.SelectedAreaId);

    socket.ClientClose();
    await serving;
  }

  [Theory]
  [InlineData("""{"type":"setLatencyOffset","data":{"offsetMs":90}}""")]
  [InlineData("""{"type":"setLightSettings","data":{"palette":"neon","colorChangeBars":8,"pulseMs":300,"brightness":60,"pulseDepth":40,"colorCount":2,"colorLayout":"alternating","strobe":true,"strobeCycle":25,"followPhrases":false,"movement":"calm"}}""")]
  public async Task ASettingThatCannotBeSavedIsAnsweredAsRejectedLoggedAndKeepsTheConnection(string message) {
    RecordingLogger<SocketHub> log = new RecordingLogger<SocketHub>();
    ThrowingSettingsStore settings = new ThrowingSettingsStore();
    (SocketHub hub, HueBridgeService service) = await PairedAsync(settings, log);
    FakeWebSocket socket = new FakeWebSocket();
    Task serving = hub.ServeAsync(socket, CancellationToken.None, thisPc: true);
    for(int frame = 0; frame < 3; frame++) {
      await socket.NextAsync();
    }

    int offsetBefore = service.Connection.LatencyOffsetMs;
    settings.Fails = true;
    socket.Client(message);

    using JsonDocument error = JsonDocument.Parse(await socket.NextAsync());
    Assert.Equal("rejected", error.RootElement.GetProperty("data").GetProperty("code").GetString());
    Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Error is IOException);
    Assert.Equal(offsetBefore, service.Connection.LatencyOffsetMs);

    socket.Client("""{"type":"ping","data":{"t":7}}""");
    using JsonDocument pong = JsonDocument.Parse(await socket.NextAsync());
    Assert.Equal("pong", pong.RootElement.GetProperty("type").GetString());

    socket.ClientClose();
    await serving;
  }

  private static async Task<(SocketHub Hub, HueBridgeService Service)> PairedAsync(
    ThrowingSettingsStore settings,
    ILogger<SocketHub> log) {
    MonotonicClock clock = new MonotonicClock();
    BeatOptions beat = new BeatOptions();
    SyncSourceManager sources = new SyncSourceManager(
      new BeatGrid(clock, beat.Quantum, beat.StaleAfter),
      Options.Create(beat),
      settings: null,
      NullLogger<SyncSourceManager>.Instance);

    HueBridgeService service = new HueBridgeService(
      new OneBridgeClient(),
      new MemoryCredentials(),
      settings,
      Options.Create(new HueOptions()),
      new MonotonicClock(),
      NullLogger<HueBridgeService>.Instance);

    await service.DiscoverAsync(CancellationToken.None);
    await service.PairAsync(Bridge.Id, CancellationToken.None);

    SocketHub hub = new SocketHub(
      Options.Create(new WebOptions()),
      Options.Create(beat),
      sources,
      new ManualSource(clock, sources),
      audio: null,
      service,
      stream: null,
      new StageService(new MemoryStageSettingsStore()),
      updates: null,
      new FakeHostLifetime(),
      log);

    return (hub, service);
  }

  private sealed class OneBridgeClient: IHueBridgeClient {
    private static readonly HueCredentials Credentials = new HueCredentials(Bridge.Id, "application-key", "client-key");

    public Task<IReadOnlyList<HueBridge>> DiscoverAsync(TimeSpan timeout, CancellationToken cancellationToken) {
      return Task.FromResult<IReadOnlyList<HueBridge>>([Bridge]);
    }

    public Task<HueCredentials?> TryPairAsync(HueBridge bridge, CancellationToken cancellationToken) {
      return Task.FromResult<HueCredentials?>(Credentials);
    }

    public Task<HueBridge?> TryDescribeAsync(string address, CancellationToken cancellationToken) {
      return Task.FromResult<HueBridge?>(Bridge);
    }

    public Task<IReadOnlyList<HueArea>> GetAreasAsync(HueBridge bridge, HueCredentials credentials, CancellationToken cancellationToken) {
      return Task.FromResult<IReadOnlyList<HueArea>>([Booth]);
    }
  }

  private sealed class MemoryCredentials: ICredentialStore {
    private HueCredentials? stored;

    public HueCredentials? Load() => this.stored;

    public void Save(HueCredentials credentials) => this.stored = credentials;

    public void Clear() => this.stored = null;
  }

  /// <summary>Remembers like a store until told to fail, as a full or read-only disk does.</summary>
  private sealed class ThrowingSettingsStore: IHueSettingsStore {
    private HueSettings stored = HueSettings.Empty;

    public bool Fails { get; set; }

    public HueSettings Load() => this.stored;

    public void Save(HueSettings settings) {
      if(this.Fails) {
        throw new IOException("The disk is full.");
      }

      this.stored = settings;
    }
  }
}
