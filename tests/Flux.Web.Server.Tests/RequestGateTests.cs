using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using Xunit;

namespace Flux.Web.Server.Tests;

/// <summary>
/// Pins the gate in front of every request: which Host and Origin are Flux's own, and who
/// needs the page key. Every documented case is spelled out so a refactor cannot quietly
/// widen or narrow it.
/// </summary>
public sealed class RequestGateTests: IDisposable {
  private const string Lan = "192.168.1.10";

  private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-gate-" + Guid.NewGuid().ToString("N"));
  private readonly PageKey key;
  private readonly RequestGate gate;

  public RequestGateTests() {
    this.key = new PageKey(this.directory, NullLogger<PageKey>.Instance);
    this.gate = new RequestGate(
      Options.Create(new WebOptions()),
      this.key,
      () => new HashSet<string> { Lan },
      NullLogger<RequestGate>.Instance);
  }

  public void Dispose() {
    if(Directory.Exists(this.directory)) {
      Directory.Delete(this.directory, recursive: true);
    }
  }

  [Theory]
  [InlineData("localhost:5050")]
  [InlineData("LOCALHOST:5050")]
  [InlineData("127.0.0.1:5050")]
  [InlineData("[::1]:5050")]
  [InlineData("192.168.1.10:5050")]
  public void ServesAHostThatNamesThisPc(string host) {
    Assert.True(this.gate.IsAllowedHost(HostString.FromUriComponent(host)));
  }

  /// <summary>
  /// A page on another site whose name has been pointed at this PC sends its own name
  /// as the Host, which is the only sign of a DNS rebinding attack.
  /// </summary>
  [Theory]
  [InlineData("evil.example:5050")]
  [InlineData("evil.example")]
  [InlineData("localhost.evil.example:5050")]
  [InlineData("192.168.1.99:5050")]
  [InlineData("127.0.0.1:6000")]
  public void RefusesAHostThatIsNotThisPc(string host) {
    Assert.False(this.gate.IsAllowedHost(HostString.FromUriComponent(host)));
  }

  [Fact]
  public async Task AnswersARebindingHostWithMisdirectedRequestAndServesNothing() {
    Outcome outcome = await this.SendAsync(host: "evil.example:5050", remote: "127.0.0.1");

    Assert.Equal(StatusCodes.Status421MisdirectedRequest, outcome.Status);
    Assert.False(outcome.Served);
  }

  [Theory]
  [InlineData("http://localhost:5050")]
  [InlineData("http://127.0.0.1:5050")]
  [InlineData("http://192.168.1.10:5050")]
  public void AllowsThePageFluxServed(string origin) {
    Assert.True(this.gate.IsAllowedOrigin(origin));
  }

  [Theory]
  [InlineData("http://localhost:5173")]
  [InlineData("http://127.0.0.1:5173")]
  [InlineData("http://[::1]:5173")]
  public void AllowsTheViteDevServerOnItsOwnPort(string origin) {
    Assert.True(this.gate.IsAllowedOrigin(origin));
  }

  /// <summary>Any program on this PC can serve a page on a port of its own.</summary>
  [Theory]
  [InlineData("http://localhost:64999")]
  [InlineData("http://127.0.0.1:8080")]
  [InlineData("http://192.168.1.10:5173")]
  [InlineData("https://localhost:5050")]
  [InlineData("https://evil.example")]
  [InlineData("http://192.168.1.99:5050")]
  [InlineData("http://localhost.evil.example:5050")]
  [InlineData("not a url")]
  [InlineData("null")]
  public void RefusesAnyOtherOrigin(string origin) {
    Assert.False(this.gate.IsAllowedOrigin(origin));
  }

  [Fact]
  public async Task RefusesAForeignOriginEvenFromThisPc() {
    Outcome outcome = await this.SendAsync(path: "/ws", remote: "127.0.0.1", origin: "http://localhost:8080");

    Assert.Equal(StatusCodes.Status403Forbidden, outcome.Status);
    Assert.False(outcome.Served);
  }

  [Fact]
  public async Task NeedsNoKeyFromThisPc() {
    Assert.True((await this.SendAsync(remote: "127.0.0.1")).Served);
    Assert.True((await this.SendAsync(path: "/ws", remote: "::1")).Served);
    Assert.True((await this.SendAsync(path: "/api/track/x", remote: "::ffff:127.0.0.1")).Served);
  }

  /// <summary>
  /// The window of a Flux bound to one LAN address opens that address, so it arrives from
  /// the address it is talking to rather than from loopback.
  /// </summary>
  [Fact]
  public async Task NeedsNoKeyFromThisPcByItsOwnAddress() {
    Outcome outcome = await this.SendAsync(host: "192.168.1.10:5050", remote: Lan, local: Lan);

    Assert.True(outcome.Served);
  }

  [Fact]
  public async Task NeedsNoKeyFromThisPcWhenTheAddressIsMappedToIpv6() {
    Outcome outcome = await this.SendAsync(host: "192.168.1.10:5050", remote: "::ffff:192.168.1.10", local: Lan);

    Assert.True(outcome.Served);
  }

  /// <summary>The address a request arrived at cannot be a name somebody else pointed here.</summary>
  [Fact]
  public async Task ServesAHostThatIsTheAddressTheRequestArrivedAtWhenTheAdapterListMissesIt() {
    Outcome outcome = await this.SendAsync(host: "10.0.0.7:5050", remote: "10.0.0.9", local: "10.0.0.7", cookie: this.key.Current);

    Assert.True(outcome.Served);
  }

  [Fact]
  public async Task RefusesAHostThatIsNotTheAddressTheRequestArrivedAt() {
    Outcome outcome = await this.SendAsync(host: "10.0.0.8:5050", remote: "10.0.0.9", local: "10.0.0.7", cookie: this.key.Current);

    Assert.Equal(StatusCodes.Status421MisdirectedRequest, outcome.Status);
  }

  [Fact]
  public async Task RecordsTheKeyGenerationAnotherDeviceWasLetInUnder() {
    this.key.Rotate();

    Outcome outcome = await this.SendAsync(path: "/ws", remote: "192.168.1.50", cookie: this.key.Current);

    Assert.Equal(this.key.Generation, outcome.Generation);
  }

  [Fact]
  public async Task KeepsEachEditionsCookieApartByPort() {
    RequestGate other = new RequestGate(
      Options.Create(new WebOptions { Port = 5051 }),
      this.key,
      () => new HashSet<string> { Lan },
      NullLogger<RequestGate>.Instance);

    Assert.Equal("flux-key-5050", this.gate.CookieName);
    Assert.Equal("flux-key-5051", other.CookieName);
  }

  [Theory]
  [InlineData("/")]
  [InlineData("/assets/app.js")]
  [InlineData("/ws")]
  [InlineData("/api/track/abc")]
  public async Task RefusesAnotherDeviceWithoutTheKey(string path) {
    Outcome outcome = await this.SendAsync(path: path, remote: "192.168.1.50");

    Assert.Equal(StatusCodes.Status403Forbidden, outcome.Status);
    Assert.False(outcome.Served);
  }

  [Fact]
  public async Task TellsAnotherDeviceToScanTheCodeWhereItAskedForThePage() {
    Outcome page = await this.SendAsync(remote: "192.168.1.50");
    Outcome socket = await this.SendAsync(path: "/ws", remote: "192.168.1.50");

    Assert.Contains("QR code", page.Body, StringComparison.Ordinal);
    Assert.Equal(string.Empty, socket.Body);
  }

  /// <summary>
  /// The browser sends no Origin for a native client, so without the key that is the way
  /// round every other check.
  /// </summary>
  [Fact]
  public async Task RefusesAnotherDeviceThatSendsNoOrigin() {
    Outcome outcome = await this.SendAsync(path: "/ws", remote: "192.168.1.50", origin: null);

    Assert.Equal(StatusCodes.Status403Forbidden, outcome.Status);
  }

  [Theory]
  [InlineData("/")]
  [InlineData("/ws")]
  [InlineData("/api/track/abc")]
  public async Task ServesAnotherDeviceThatHoldsTheCookie(string path) {
    Outcome outcome = await this.SendAsync(path: path, remote: "192.168.1.50", cookie: this.key.Current);

    Assert.True(outcome.Served);
  }

  [Fact]
  public async Task RefusesAnotherDeviceHoldingTheWrongCookie() {
    Outcome outcome = await this.SendAsync(path: "/ws", remote: "192.168.1.50", cookie: "not-the-key");

    Assert.Equal(StatusCodes.Status403Forbidden, outcome.Status);
    Assert.False(outcome.Served);
  }

  [Fact]
  public async Task TurnsTheKeyInTheAddressIntoACookieAndRedirectsWithoutIt() {
    Outcome outcome = await this.SendAsync(remote: "192.168.1.50", query: $"?key={this.key.Current}&room=2");

    Assert.Equal(StatusCodes.Status302Found, outcome.Status);
    Assert.False(outcome.Served);
    Assert.Equal("/?room=2", outcome.Location);

    string cookie = outcome.SetCookie;
    Assert.StartsWith($"flux-key-5050={this.key.Current}", cookie, StringComparison.Ordinal);
    Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("max-age=", cookie, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>Scanned again by a phone that has the cookie already.</summary>
  [Fact]
  public async Task TakesTheKeyOutOfTheAddressOfAPhoneThatIsLetInAlready() {
    Outcome outcome = await this.SendAsync(remote: "192.168.1.50", query: $"?key={this.key.Current}", cookie: this.key.Current);

    Assert.Equal(StatusCodes.Status302Found, outcome.Status);
    Assert.Equal("/", outcome.Location);
    Assert.NotEqual(string.Empty, outcome.SetCookie);
  }

  [Theory]
  [InlineData("LIVINGROOM-DJ-L:5050")]
  [InlineData("livingroom-dj-laptop:5050")]
  [InlineData("livingroom-dj-laptop.local:5050")]
  public void ServesAPcByBothItsNames(string host) {
    RequestGate named = new RequestGate(
      Options.Create(new WebOptions()),
      this.key,
      () => new HashSet<string> { Lan },
      NullLogger<RequestGate>.Instance,
      ["LIVINGROOM-DJ-L", "livingroom-dj-laptop"]);

    Assert.True(named.IsAllowedHost(HostString.FromUriComponent(host)));
    Assert.False(named.IsAllowedHost(HostString.FromUriComponent("livingroom-dj:5050")));
  }

  [Fact]
  public async Task RedirectsToThePlainAddressWhenTheKeyWasTheOnlyParameter() {
    Outcome outcome = await this.SendAsync(remote: "192.168.1.50", query: $"?key={this.key.Current}");

    Assert.Equal("/", outcome.Location);
  }

  [Fact]
  public async Task RefusesAWrongKeyInTheAddress() {
    Outcome outcome = await this.SendAsync(remote: "192.168.1.50", query: "?key=guess");

    Assert.Equal(StatusCodes.Status403Forbidden, outcome.Status);
    Assert.Equal(string.Empty, outcome.SetCookie);
  }

  /// <summary>The address carries the key for the page, not for the socket or the API.</summary>
  [Theory]
  [InlineData("/ws")]
  [InlineData("/api/track/abc")]
  public async Task IgnoresTheKeyInTheAddressOutsideThePage(string path) {
    Outcome outcome = await this.SendAsync(path: path, remote: "192.168.1.50", query: $"?key={this.key.Current}");

    Assert.Equal(StatusCodes.Status403Forbidden, outcome.Status);
  }

  [Fact]
  public async Task StopsHonouringACookieOnceTheKeyIsReplaced() {
    string old = this.key.Current;
    this.key.Rotate();

    Outcome outcome = await this.SendAsync(path: "/ws", remote: "192.168.1.50", cookie: old);

    Assert.Equal(StatusCodes.Status403Forbidden, outcome.Status);
  }

  private async Task<Outcome> SendAsync(
    string host = "localhost:5050",
    string remote = "127.0.0.1",
    string? local = null,
    string path = "/",
    string? origin = null,
    string? cookie = null,
    string query = "") {
    DefaultHttpContext context = new DefaultHttpContext();
    context.Request.Method = HttpMethods.Get;
    context.Request.Host = HostString.FromUriComponent(host);
    context.Request.Path = path;
    context.Request.QueryString = new QueryString(query);
    context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
    context.Connection.LocalIpAddress = local is null ? null : IPAddress.Parse(local);
    context.Response.Body = new MemoryStream();

    if(origin is not null) {
      context.Request.Headers.Origin = origin;
    }

    if(cookie is not null) {
      context.Request.Headers.Cookie = $"flux-key-5050={cookie}";
    }

    bool served = false;
    await this.gate.InvokeAsync(context, _ => {
      served = true;
      return Task.CompletedTask;
    });

    context.Response.Body.Position = 0;
    string body = await new StreamReader(context.Response.Body).ReadToEndAsync();

    return new Outcome(
      served,
      context.Response.StatusCode,
      body,
      context.Response.Headers.Location.ToString(),
      context.Response.Headers.SetCookie.ToString(),
      context.Items[RequestGate.GenerationItem] as int?);
  }

  private sealed record Outcome(bool Served, int Status, string Body, string Location, string SetCookie, int? Generation = null);
}
