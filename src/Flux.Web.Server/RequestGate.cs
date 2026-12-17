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
/// cookie. A request from this PC itself, by its loopback address, does not: a person at the
/// machine already controls it, and the desktop window has no QR code to scan. This is also
/// what refuses a native client on the LAN that sends no <c>Origin</c> at all.</item>
/// </list>
/// </summary>
internal sealed class RequestGate {
  /// <summary>The cookie a phone keeps its key in.</summary>
  public const string CookieName = "flux-key";

  /// <summary>The query parameter the QR code's address carries the key in.</summary>
  public const string QueryName = "key";

  private const int MaxRemembered = 64;

  private static readonly TimeSpan CookieLifetime = TimeSpan.FromDays(400);

  private readonly WebOptions web;
  private readonly PageKey key;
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
    this.localAddresses = localAddresses;
    this.log = log;
  }

  public async Task InvokeAsync(HttpContext context, RequestDelegate next) {
    HttpRequest request = context.Request;

    if(!this.IsAllowedHost(request.Host)) {
      this.Refuse("host", request.Host.ToString(), context);
      context.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
      return;
    }

    string? origin = request.Headers.Origin;
    if(!string.IsNullOrEmpty(origin) && !this.IsAllowedOrigin(origin)) {
      this.Refuse("origin", origin, context);
      context.Response.StatusCode = StatusCodes.Status403Forbidden;
      return;
    }

    if(IsLoopback(context.Connection.RemoteIpAddress) || this.key.Matches(request.Cookies[CookieName])) {
      await next(context).ConfigureAwait(false);
      return;
    }

    bool isPage = !request.Path.StartsWithSegments("/ws") && !request.Path.StartsWithSegments("/api");

    if(isPage && HttpMethods.IsGet(request.Method) && this.key.Matches(request.Query[QueryName])) {
      GrantAndRedirect(context);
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
  /// own addresses and name, on Flux's port. The Vite dev server's port is accepted for
  /// loopback names only, because its proxy passes the page's own Host on.
  /// </summary>
  internal bool IsAllowedHost(HostString host) {
    string name = Bare(host.Host);
    int port = host.Port ?? 80;

    if(name.Length == 0) {
      return false;
    }

    if(IsLoopbackName(name)) {
      return port == this.web.Port || port == this.web.DevServerPort;
    }

    return port == this.web.Port && this.IsOwnName(name);
  }

  /// <summary>Whether a page that sent this <c>Origin</c> is one Flux serves.</summary>
  internal bool IsAllowedOrigin(string origin) {
    if(!Uri.TryCreate(origin, UriKind.Absolute, out Uri? parsed) || parsed.Scheme != Uri.UriSchemeHttp) {
      return false;
    }

    return this.IsAllowedHost(new HostString(parsed.Host, parsed.Port));
  }

  /// <summary>Whether a connection comes from this PC itself, as either spelling of its loopback.</summary>
  internal static bool IsLoopback(IPAddress? address) {
    if(address is null) {
      return false;
    }

    return IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
  }

  private static bool IsLoopbackName(string name) {
    return string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase)
      || (IPAddress.TryParse(name, out IPAddress? address) && IPAddress.IsLoopback(address));
  }

  /// <summary>An IPv6 literal arrives in brackets, which no address comparison wants.</summary>
  private static string Bare(string host) {
    return host.Trim('[', ']');
  }

  private bool IsOwnName(string name) {
    return this.localAddresses().Contains(name)
      || string.Equals(name, this.web.BindAddress, StringComparison.Ordinal)
      || string.Equals(name, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
      || string.Equals(name, Environment.MachineName + ".local", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>
  /// Turns a correct <c>?key=</c> into the cookie and takes it out of the address, so a
  /// bookmark, the history and a screenshot of the address bar never carry the key.
  /// </summary>
  private static void GrantAndRedirect(HttpContext context) {
    HttpRequest request = context.Request;

    context.Response.Cookies.Append(
      CookieName,
      request.Query[QueryName].ToString(),
      new CookieOptions {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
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
