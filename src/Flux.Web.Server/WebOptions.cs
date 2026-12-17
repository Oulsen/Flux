using System.Net;

namespace Flux.Web.Server;

/// <summary>
/// Configuration for the web layer: where it listens, how often it talks, and
/// how much it is willing to queue for a client that has stopped keeping up.
/// </summary>
public sealed class WebOptions {
  public const string SectionName = "Web";

  /// <summary>
  /// The address Kestrel binds. The wildcard is the point rather than a
  /// convenience: the phone remote is a requirement, and a loopback-only bind
  /// serves the desktop and nothing else.
  ///
  /// It also means Flux is reachable by anything on the same network. What keeps
  /// that from being control of the room is <see cref="RequestGate"/>: a device
  /// other than this PC needs the page key. The port must still never be forwarded.
  /// </summary>
  public string BindAddress { get; set; } = "0.0.0.0";

  /// <summary>
  /// The HTTP port, short enough to type by hand.
  ///
  /// Not 5040, which was the first choice and is wrong: Windows' Connected
  /// Devices Platform service listens there on a stock Windows 11, so Flux would
  /// have failed to start out of the box on the machine it is built for.
  /// </summary>
  public int Port { get; set; } = 5050;

  /// <summary>
  /// The port of the Vite dev server, the one other origin whose pages may open the
  /// socket from this PC.
  ///
  /// A named port rather than "any loopback port", because any program on this PC can
  /// serve a page on a port of its own, and a page is exactly what the origin check
  /// exists to tell apart. Only <c>npm run dev</c> needs it, so a released Flux has no
  /// reason to move it.
  /// </summary>
  public int DevServerPort { get; set; } = 5173;

  /// <summary>
  /// How often the full state snapshot goes out, in hertz.
  ///
  /// This is the readout rate, not the beat rate: beats are their own message,
  /// sent at the instant they land, precisely because 20 Hz cannot place one
  /// closer than 50 ms. Raising this makes the BPM digits smoother and nothing
  /// else.
  /// </summary>
  public int StateHz { get; set; } = 20;

  /// <summary>
  /// How often a subscribed client is sent a spectrum frame, in hertz.
  ///
  /// Deliberately below the analyzer's own frame rate. The visualiser is sampled
  /// from the analyzer's latest frame rather than fed by it, so downsampling
  /// costs nothing, and the alternative - matching the two - would put a
  /// browser's ability to keep up in charge of how often audio is analysed.
  /// </summary>
  public int SpectrumHz { get; set; } = 30;

  /// <summary>
  /// How often a subscribed client is sent the device list, in hertz.
  ///
  /// Low because the list itself changes rarely; what moves at this rate is the
  /// level meters beside it, and ten a second is already smoother than a meter
  /// needs to look honest.
  /// </summary>
  public int DevicesHz { get; set; } = 10;

  /// <summary>
  /// How many messages may queue for one client before the oldest are dropped.
  ///
  /// A little over a second of state at the default rate. The queue exists so a
  /// phone on bad Wi-Fi degrades on its own connection instead of anywhere else;
  /// see "Backpressure" in <c>docs/protocol.md</c> for why dropping the oldest
  /// is the right end to drop from.
  /// </summary>
  public int ClientQueueCapacity { get; set; } = 32;

  /// <summary>
  /// The address this machine opens its own page on, which is what the desktop
  /// window loads.
  ///
  /// The IPv4 loopback rather than <c>localhost</c>, because the wildcard bind is
  /// IPv4 and Windows resolves <c>localhost</c> to <c>::1</c> first: the window would
  /// try the address nothing listens on, wait, and only then fall back. A specific
  /// bind address is the one address that works, loopback or not.
  /// </summary>
  public Uri LocalPageUri() {
    IPAddress bound = IPAddress.Parse(this.BindAddress);

    IPAddress local = bound.Equals(IPAddress.Any) ? IPAddress.Loopback : bound;

    return new UriBuilder(Uri.UriSchemeHttp, local.ToString(), this.Port, "/").Uri;
  }
}
