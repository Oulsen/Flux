using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using System.Collections.Concurrent;
using System.Net;

namespace Flux.Web.Server;

/// <summary>
/// Decides who is served the page, the socket and the API: the one gate in front of every
/// request, because behind it sit pairing a bridge, forgetting it, the strobe and restarting
/// to update, and Flux listens on every adapter.
///
/// Three checks, in this order, each closing a different way in:
/// <list type="number">
/// <item>The <c>Host</c> header must name this PC. A page on another site whose DNS name has
/// been pointed at a loopback or LAN address of this PC is the same-origin policy working as
/// designed, so the request arrives looking local; only the name it asked for gives it away.</item>
/// <item>An <c>Origin</c>, when the browser sends one, must be a page Flux serves or the Vite
/// dev server. The socket is not covered by the same-origin policy, so any page the DJ has
/// open can ask for it.</item>
/// <item>A request from another device must carry the page key (<see cref="PageKey"/>), as a
/// cookie. A request from this PC itself, by a loopback address or the one it arrived at,
/// does not: a person at the machine already controls it, and the desktop window has no QR
/// code to scan. This is also what refuses a native client on the LAN that sends no
/// <c>Origin</c> at all.</item>
/// </list>
/// </summary>
internal sealed class RequestGate {
  /// <summary>Where the gate leaves the key generation a request was let in under, for the socket to check.</summary>
  public const string GenerationItem = "flux-key-generation";

  /// <summary>The query parameter the QR code's address carries the key in.</summary>
  public const string QueryName = "key";

  private const int MaxRemembered = 64;

  private static readonly TimeSpan CookieLifetime = TimeSpan.FromDays(400);

  private readonly WebOptions web;
  private readonly PageKey key;
  private readonly string cookieName;
  private readonly Func<IReadOnlySet<string>> localAddresses;
  private readonly ILogger<RequestGate> log;
  private readonly ConcurrentDictionary<string, byte> reported = new(StringComparer.Ordinal);

  public RequestGate(
    IOptions<WebOptions> web,
    PageKey key,
    Func<IReadOnlySet<string>> localAddresses,
    ILogger<RequestGate> log) {
    ArgumentNullException.ThrowIfNull(web);
    ArgumentNullException.ThrowIfNull(key);
    ArgumentNullException.ThrowIfNull(localAddresses);
    ArgumentNullException.ThrowIfNull(log);

    this.web = web.Value;
    this.key = key;
    this.cookieName = $"flux-key-{this.web.Port}";
    this.localAddresses = localAddresses;
    this.log = log;
  }

  /// <summary>
  /// The cookie a phone keeps its key in. Per port because cookies are scoped by host and
  /// not by port, so the installed Flux and a build run from source on this PC would
  /// otherwise overwrite each other's key.
  /// </summary>
  public string CookieName => this.cookieName;

  public async Task InvokeAsync(HttpContext context, RequestDelegate next) {
    HttpRequest request = context.Request;

    IPAddress? arrivedAt = context.Connection.LocalIpAddress;

    if(!this.IsAllowedHost(request.Host, arrivedAt)) {
      this.Refuse("host", request.Host.ToString(), context);
      context.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
      return;
    }

    string? origin = request.Headers.Origin;
    if(!string.IsNullOrEmpty(origin) && !this.IsAllowedOrigin(origin, arrivedAt)) {
      this.Refuse("origin", origin, context);
      context.Response.StatusCode = StatusCodes.Status403Forbidden;
      return;
    }

    // Read before the key is compared: a key replaced in between then leaves this request
    // with the older number, which the socket reads as one to drop.
    context.Items[GenerationItem] = this.key.Generation;

    if(IsThisPc(context.Connection) || this.key.Matches(request.Cookies[this.cookieName])) {
      await next(context).ConfigureAwait(false);
      return;
    }

    bool isPage = !request.Path.StartsWithSegments("/ws") && !request.Path.StartsWithSegments("/api");

    if(isPage && HttpMethods.IsGet(request.Method) && this.key.Matches(request.Query[QueryName])) {
      this.GrantAndRedirect(context);
      return;
    }

    this.Refuse("key", request.Path.Value ?? "/", context);
    context.Response.StatusCode = StatusCodes.Status403Forbidden;

    if(isPage) {
      context.Response.ContentType = "text/html; charset=utf-8";
      await context.Response.WriteAsync(ForbiddenPage).ConfigureAwait(false);
    }
  }

  /// <summary>
  /// Whether a request may name this PC by this host and port: loopback, this machine's
  /// own addresses and name, or the address the request arrived at, on Flux's port. The
  /// Vite dev server's port is accepted for loopback names only, because its proxy passes
  /// the page's own Host on.
  /// </summary>
  internal bool IsAllowedHost(HostString host, IPAddress? arrivedAt = null) {
    string name = Bare(host.Host);
    int port = host.Port ?? 80;

    if(name.Length == 0) {
      return false;
    }

    if(IsLoopbackName(name)) {
      return port == this.web.Port || port == this.web.DevServerPort;
    }

    return port == this.web.Port && this.IsOwnName(name, arrivedAt);
  }

  /// <summary>Whether a page that sent this <c>Origin</c> is one Flux serves.</summary>
  internal bool IsAllowedOrigin(string origin, IPAddress? arrivedAt = null) {
    if(!Uri.TryCreate(origin, UriKind.Absolute, out Uri? parsed) || parsed.Scheme != Uri.UriSchemeHttp) {
      return false;
    }

    return this.IsAllowedHost(new HostString(parsed.Host, parsed.Port), arrivedAt);
  }

  /// <summary>
  /// Whether a connection comes from this PC itself: from a loopback address, or from the
  /// very address it arrived at. The second is the desktop window of a Flux bound to one
  /// LAN address, which opens that address and so never shows up as loopback.
  /// </summary>
  internal static bool IsThisPc(ConnectionInfo connection) {
    IPAddress? remote = Plain(connection.RemoteIpAddress);

    return remote is not null && (IPAddress.IsLoopback(remote) || remote.Equals(Plain(connection.LocalIpAddress)));
  }

  private static IPAddress? Plain(IPAddress? address) {
    return address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
  }

  private static bool IsLoopbackName(string name) {
    return string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase)
      || (IPAddress.TryParse(name, out IPAddress? address) && IPAddress.IsLoopback(address));
  }

  /// <summary>An IPv6 literal arrives in brackets, which no address comparison wants.</summary>
  private static string Bare(string host) {
    return host.Trim('[', ']');
  }

  private bool IsOwnName(string name, IPAddress? arrivedAt) {
    // The address the connection arrived at is this PC's by construction, whatever the
    // adapter list says at the moment: a name pointed here by somebody else is never it.
    return (Plain(arrivedAt) is { } own && string.Equals(name, own.ToString(), StringComparison.Ordinal))
      || this.localAddresses().Contains(name)
      || string.Equals(name, this.web.BindAddress, StringComparison.Ordinal)
      || string.Equals(name, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
      || string.Equals(name, Environment.MachineName + ".local", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>
  /// Turns a correct <c>?key=</c> into the cookie and takes it out of the address, so a
  /// bookmark, the history and a screenshot of the address bar never carry the key.
  /// </summary>
  private void GrantAndRedirect(HttpContext context) {
    HttpRequest request = context.Request;

    // Lax rather than Strict: a QR app opens the address from another site, and Strict
    // cookies are withheld along that whole redirect chain, so the 302 here would land
    // on the 403 page. Lax is safe because nothing changes over a GET: every change goes
    // over the socket, which the Origin check guards.
    context.Response.Cookies.Append(
      this.cookieName,
      request.Query[QueryName].ToString(),
      new CookieOptions {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        MaxAge = CookieLifetime,
        IsEssential = true,
      });

    IEnumerable<KeyValuePair<string, StringValues>> rest = QueryHelpers
      .ParseQuery(request.QueryString.Value)
      .Where(pair => !string.Equals(pair.Key, QueryName, StringComparison.Ordinal));

    QueryString query = QueryString.Create(rest.SelectMany(pair => pair.Value.Select(value => KeyValuePair.Create(pair.Key, value))));

    context.Response.Redirect((request.PathBase.Add(request.Path).Value ?? "/") + query);
  }

  /// <summary>
  /// Says a request was refused, once per distinct cause rather than per request: a phone
  /// whose key was forgotten reconnects every few seconds, and a scan of the LAN is a
  /// request per probe. Later ones are still there at debug.
  /// </summary>
  private void Refuse(string reason, string detail, HttpContext context) {
    string what = $"{reason}: {detail}";
    if(what.Length > 120) {
      what = what[..120];
    }

    if(this.reported.Count >= MaxRemembered) {
      this.reported.Clear();
    }

    string from = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    if(this.reported.TryAdd(what, 0)) {
      this.log.LogInformation("Refused a request from {Remote} ({What}).", from, what);
    } else {
      this.log.LogDebug("Refused a request from {Remote} ({What}).", from, what);
    }
  }

  private const string ForbiddenPage = """
    <!doctype html>
    <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
    <title>Flux</title></head>
    <body style="font-family: sans-serif; margin: 2rem; max-width: 30rem">
    <h1>This device is not set up for Flux yet</h1>
    <p>Scan the QR code in the Flux window on the computer to open the page on this device.</p>
    </body></html>
    """;
}
