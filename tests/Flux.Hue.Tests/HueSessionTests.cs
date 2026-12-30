using HueApi;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using Xunit;

namespace Flux.Hue.Tests;

/// <summary>The end of a session, against a bridge that answers with what the test says.</summary>
public class HueSessionTests {
  private const string Flux = "aaaaaaaa-0000-0000-0000-000000000001";
  private const string SomebodyElse = "bbbbbbbb-0000-0000-0000-000000000002";

  private static readonly Guid Area = Guid.Parse("11111111-1111-1111-1111-111111111111");

  [Fact]
  public void EndingASessionTellsTheBridge() {
    FakeBridge bridge = new FakeBridge { Holder = Flux };

    Open(bridge).End();

    string told = Assert.Single(bridge.Commands);
    Assert.Contains("\"action\":\"stop\"", told.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
  }

  [Fact]
  public void ASessionThatAnotherApplicationTookOverIsLeftAlone() {
    FakeBridge bridge = new FakeBridge { Holder = Flux };
    HueSession session = Open(bridge);
    bridge.WaitForRead();
    bridge.Holder = SomebodyElse;

    session.End();

    Assert.Empty(bridge.Commands);
  }

  [Fact]
  public void ASessionTheBridgeHasEndedItselfIsNotEndedAgain() {
    FakeBridge bridge = new FakeBridge { Holder = Flux };
    HueSession session = Open(bridge);
    bridge.WaitForRead();
    bridge.Holder = null;

    session.End();

    Assert.Empty(bridge.Commands);
  }

  /// <summary>Without knowing which application Flux is, a stop could end somebody else's session.</summary>
  [Fact]
  public void NothingIsSentWhenTheBridgeNeverSaidWhoFluxIs() {
    FakeBridge bridge = new FakeBridge { Holder = Flux, Status = HttpStatusCode.ServiceUnavailable };
    HueSession session = Open(bridge);
    bridge.WaitForRead();
    bridge.Status = HttpStatusCode.OK;

    session.End();

    Assert.Empty(bridge.Commands);
  }

  /// <summary>The next start waits two seconds for this, so a silent bridge must take less.</summary>
  [Fact]
  public void ASilentBridgeDoesNotHoldUpTheEnd() {
    FakeBridge bridge = new FakeBridge { Holder = Flux };
    HueSession session = Open(bridge);
    bridge.WaitForRead();
    bridge.Silent = true;
    Stopwatch waited = Stopwatch.StartNew();

    session.End();

    Assert.InRange(waited.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1.9));
    Assert.Empty(bridge.Commands);
  }

  private static HueSession Open(FakeBridge bridge) {
    return new HueSession(new LocalHueApi("192.0.2.1", "key", new HttpClient(bridge)), Area, NullLogger.Instance);
  }

  private sealed class FakeBridge: HttpMessageHandler {
    private int answered;

    /// <summary>Who is streaming to the area, or null for nobody.</summary>
    public string? Holder { get; set; }

    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    public bool Silent { get; set; }

    public ConcurrentQueue<string> Commands { get; } = new();

    /// <summary>Until the session has asked who Flux is, which it does as it opens.</summary>
    public void WaitForRead() {
      Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref this.answered) > 0, TimeSpan.FromSeconds(5)));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
      if(this.Silent) {
        await Task.Delay(Timeout.Infinite, cancellationToken);
      }

      string data = string.Empty;
      if(request.Method == HttpMethod.Put) {
        this.Commands.Enqueue(await request.Content!.ReadAsStringAsync(cancellationToken));
      } else {
        string streamer = this.Holder is { } holder ? $$""","active_streamer":{"rid":"{{holder}}","rtype":"auth_v1"}""" : string.Empty;
        data = $$"""{"id":"{{Area}}","type":"entertainment_configuration","status":"{{(this.Holder is null ? "inactive" : "active")}}"{{streamer}}}""";
      }

      HttpResponseMessage answer = new HttpResponseMessage(this.Status) {
        Content = new StringContent($$"""{"errors":[],"data":[{{data}}]}""", Encoding.UTF8, "application/json"),
      };
      Interlocked.Increment(ref this.answered);

      return answer;
    }
  }
}
