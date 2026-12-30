using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Flux.Hue.Tests;

/// <summary>The end of a session, against a bridge that answers with what the test says.</summary>
public class HueSessionTests {
  private const string Flux = "aaaaaaaa-0000-0000-0000-000000000001";
  private const string SomebodyElse = "bbbbbbbb-0000-0000-0000-000000000002";

  private static readonly Guid Area = Guid.Parse("11111111-1111-1111-1111-111111111111");
  private static readonly TimeSpan Within = TimeSpan.FromSeconds(5);

  [Fact]
  public void EndingASessionTellsTheBridge() {
    using FakeBridge bridge = new FakeBridge { Holder = Flux };

    End(bridge, Within);

    string told = Assert.Single(bridge.Commands);
    Assert.Contains("\"action\":\"stop\"", told.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    Assert.Equal("key", bridge.AskedWithKey);
  }

  [Theory]
  [InlineData(SomebodyElse)]
  [InlineData(null)]
  public void ASessionThatIsNoLongerFluxsIsLeftAlone(string? holder) {
    using FakeBridge bridge = new FakeBridge { Holder = holder };

    End(bridge, Within);

    Assert.Empty(bridge.Commands);
  }

  /// <summary>Without knowing which application Flux is, a stop could end somebody else's session.</summary>
  [Fact]
  public void NothingIsSentWhenTheBridgeDoesNotSayWhoFluxIs() {
    using FakeBridge bridge = new FakeBridge { Holder = Flux, KnowsFlux = false };

    End(bridge, Within);

    Assert.Empty(bridge.Commands);
  }

  /// <summary>
  /// A next start may be on its way after this, so no request may outlive it, whichever of the
  /// three the bridge was silent on.
  /// </summary>
  [Theory]
  [InlineData(0)]
  [InlineData(1)]
  [InlineData(2)]
  public void ASilentBridgeIsGivenUpInTime(int silentFrom) {
    using FakeBridge bridge = new FakeBridge { Holder = Flux, SilentFrom = silentFrom };
    Stopwatch waited = Stopwatch.StartNew();

    End(bridge, TimeSpan.FromMilliseconds(300));

    Assert.InRange(waited.Elapsed, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(3));
    Assert.Equal(silentFrom + 1, bridge.Requests);
    Assert.True(bridge.GivenUp);
    Assert.Empty(bridge.Commands);
  }

  /// <summary>An ordinary close would leave Windows to deliver a command that was given up.</summary>
  [Fact]
  public async Task GivingUpARequestResetsItsConnection() {
    CancellationToken cancelled = TestContext.Current.CancellationToken;
    using TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    using HttpClient http = new HttpClient(HueSession.Connection());
    Task<string> asking = http.GetStringAsync(new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/"), cancelled);
    using Socket bridge = await listener.AcceptSocketAsync(cancelled);
    byte[] buffer = new byte[4096];
    Assert.True(await bridge.ReceiveAsync(buffer, cancelled) > 0);

    http.Dispose();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
    SocketException closed = await Assert.ThrowsAsync<SocketException>(async () => await bridge.ReceiveAsync(buffer, cancelled));
    Assert.Equal(SocketError.ConnectionReset, closed.SocketErrorCode);
  }

  private static void End(FakeBridge bridge, TimeSpan within) {
    using HueSession session = new HueSession("192.0.2.1", new HueCredentials("bridge", "key", "client"), Area, NullLogger.Instance, bridge);

    session.End(within);
  }

  private sealed class FakeBridge: HttpMessageHandler {
    private int requests;

    /// <summary>Who is streaming to the area, or null for nobody.</summary>
    public string? Holder { get; init; }

    public bool KnowsFlux { get; init; } = true;

    /// <summary>The first request that gets no answer, counted from 0.</summary>
    public int SilentFrom { get; init; } = int.MaxValue;

    public int Requests => Volatile.Read(ref this.requests);

    /// <summary>Whether the request without an answer was ended from the other side.</summary>
    public bool GivenUp { get; private set; }

    public string? AskedWithKey { get; private set; }

    public ConcurrentQueue<string> Commands { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
      if(Interlocked.Increment(ref this.requests) > this.SilentFrom) {
        try {
          await Task.Delay(Timeout.Infinite, cancellationToken);
        } finally {
          this.GivenUp = true;
        }
      }

      HttpResponseMessage answer = new HttpResponseMessage(HttpStatusCode.OK);
      if(request.RequestUri!.AbsolutePath == "/auth/v1") {
        this.AskedWithKey = string.Join(",", request.Headers.GetValues("hue-application-key"));
        if(this.KnowsFlux) {
          answer.Headers.Add("hue-application-id", Flux);
        }

        return answer;
      }

      string data = string.Empty;
      if(request.Method == HttpMethod.Put) {
        this.Commands.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken));
      } else {
        string streamer = this.Holder is { } holder ? $$""","active_streamer":{"rid":"{{holder}}","rtype":"auth_v1"}""" : string.Empty;
        data = $$"""{"id":"{{Area}}","type":"entertainment_configuration","status":"{{(this.Holder is null ? "inactive" : "active")}}"{{streamer}}}""";
      }

      answer.Content = new StringContent($$"""{"errors":[],"data":[{{data}}]}""", Encoding.UTF8, "application/json");

      return answer;
    }
  }
}
