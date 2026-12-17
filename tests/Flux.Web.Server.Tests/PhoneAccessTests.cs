using Flux.Beat;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Xunit;

namespace Flux.Web.Server.Tests;

/// <summary>
/// What the socket does with the page key: the address it hands the QR code, and the
/// "forget phones" message that ends every other device's access.
/// </summary>
public sealed class PhoneAccessTests: IDisposable {
  private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-phones-" + Guid.NewGuid().ToString("N"));
  private readonly PageKey key;
  private readonly PhoneAddress phone;
  private readonly SocketHub hub;

  public PhoneAccessTests() {
    this.key = new PageKey(this.directory, NullLogger<PageKey>.Instance);

    // A specific bind address is the whole answer for PhoneAddress, so this needs no adapter.
    WebOptions web = new WebOptions { BindAddress = "192.168.1.10" };
    this.phone = new PhoneAddress(Options.Create(web), Options.Create(new LinkOptions()), NullLogger<PhoneAddress>.Instance);

    MonotonicClock clock = new MonotonicClock();
    BeatOptions beat = new BeatOptions();
    SyncSourceManager sources = new SyncSourceManager(
      new BeatGrid(clock, beat.Quantum, beat.StaleAfter),
      Options.Create(beat),
      settings: null,
      NullLogger<SyncSourceManager>.Instance);

    this.hub = new SocketHub(
      Options.Create(web),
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
      this.phone,
      sensitivity: null,
      this.key);
  }

  public void Dispose() {
    this.phone.Dispose();

    if(Directory.Exists(this.directory)) {
      Directory.Delete(this.directory, recursive: true);
    }
  }

  [Fact]
  public async Task GreetsWithAPhoneAddressThatCarriesTheKey() {
    FakeWebSocket socket = new FakeWebSocket();
    Task serving = this.hub.ServeAsync(socket, CancellationToken.None, thisPc: true);

    using JsonDocument hello = JsonDocument.Parse(await socket.NextAsync());

    Assert.Equal(
      $"http://192.168.1.10:5050/?key={this.key.Current}",
      hello.RootElement.GetProperty("data").GetProperty("phoneUrl").GetString());

    socket.ClientClose();
    await serving;
  }

  [Fact]
  public async Task ForgettingPhonesReplacesTheKeyAndDisconnectsEveryOtherDevice() {
    FakeWebSocket local = new FakeWebSocket();
    FakeWebSocket remote = new FakeWebSocket();
    Task servingLocal = this.hub.ServeAsync(local, CancellationToken.None, thisPc: true);
    Task servingRemote = this.hub.ServeAsync(remote, CancellationToken.None, thisPc: false);
    string old = this.key.Current;
    await SkipOpeningAsync(local);
    await SkipOpeningAsync(remote);

    local.Client("""{"type":"forgetPhones","data":{}}""");

    using JsonDocument frame = JsonDocument.Parse(await local.NextAsync());
    Assert.Equal("phone", frame.RootElement.GetProperty("type").GetString());
    Assert.Equal(
      $"http://192.168.1.10:5050/?key={this.key.Current}",
      frame.RootElement.GetProperty("data").GetProperty("phoneUrl").GetString());
    Assert.NotEqual(old, this.key.Current);

    await servingRemote.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    Assert.False(servingLocal.IsCompleted);

    local.Client("""{"type":"ping","data":{"t":1}}""");
    using JsonDocument pong = JsonDocument.Parse(await local.NextAsync());
    Assert.Equal("pong", pong.RootElement.GetProperty("type").GetString());

    local.ClientClose();
    await servingLocal;
  }

  /// <summary>
  /// A connection that was let in under the old key but had not yet reached the list when
  /// the key was replaced is not among the ones that were closed.
  /// </summary>
  [Fact]
  public async Task DisconnectsAConnectionLetInUnderAKeyThatHasSinceBeenReplaced() {
    int generation = this.key.Generation;
    this.key.Rotate();

    FakeWebSocket late = new FakeWebSocket();
    Task serving = this.hub.ServeAsync(late, CancellationToken.None, thisPc: false, keyGeneration: generation);

    await serving.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
  }

  [Fact]
  public async Task KeepsAConnectionLetInUnderTheCurrentKey() {
    FakeWebSocket current = new FakeWebSocket();
    Task serving = this.hub.ServeAsync(current, CancellationToken.None, thisPc: false, keyGeneration: this.key.Generation);
    await SkipOpeningAsync(current);

    Assert.False(serving.IsCompleted);

    current.ClientClose();
    await serving;
  }

  [Fact]
  public async Task TheNewKeyIsStoredSoItSurvivesARestart() {
    FakeWebSocket local = new FakeWebSocket();
    Task serving = this.hub.ServeAsync(local, CancellationToken.None, thisPc: true);
    await SkipOpeningAsync(local);

    local.Client("""{"type":"forgetPhones","data":{}}""");
    await local.NextAsync();

    Assert.Equal(this.key.Current, new PageKey(this.directory, NullLogger<PageKey>.Instance).Current);

    local.ClientClose();
    await serving;
  }

  private static async Task SkipOpeningAsync(FakeWebSocket socket) {
    // hello, then the stage's look: the only frames a build with no bridge, audio or updater opens with.
    await socket.NextAsync();
    await socket.NextAsync();
  }
}
