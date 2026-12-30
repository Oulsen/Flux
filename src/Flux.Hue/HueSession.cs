using HueApi;
using HueApi.Extensions;
using HueApi.Models;
using HueApi.Models.Exceptions;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Flux.Hue;

/// <summary>
/// The end of Flux's hold on the bridge's one entertainment session.
///
/// The bridge gives the room back when the stream's connection is closed, within about a second
/// in every log so far. That close is one datagram over UDP, though, and one that is lost leaves
/// the bridge to its own timeout, with its lamps waiting for frames that are not coming. The
/// command to end a session is answered.
///
/// <b>Only a session that is Flux's own is ended.</b> The bridge takes the command from any
/// application it has paired with, so one sent blindly would switch off whoever took the room
/// over. It is asked who Flux is, rather than taking whoever streams at the start for Flux.
/// </summary>
internal sealed class HueSession: IDisposable {
  private readonly HttpClient http;
  private readonly LocalHueApi api;
  private readonly HueCredentials credentials;
  private readonly Uri identity;
  private readonly Guid areaId;
  private readonly ILogger logger;

  /// <param name="address">The bridge's address.</param>
  /// <param name="credentials">What Flux was paired with.</param>
  /// <param name="areaId">The area streamed to.</param>
  /// <param name="logger">Hears how the end went.</param>
  /// <param name="handler">What carries the requests instead of <see cref="Connection"/>, disposed with the session.</param>
  [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The client disposes its handler, and the session its client.")]
  internal HueSession(string address, HueCredentials credentials, Guid areaId, ILogger logger, HttpMessageHandler? handler = null) {
    this.http = new HttpClient(handler ?? Connection());
    this.api = new LocalHueApi(address, credentials.ApplicationKey, this.http);
    this.credentials = credentials;
    this.identity = new Uri($"https://{address}/auth/v1");
    this.areaId = areaId;
    this.logger = logger;
  }

  /// <summary>
  /// A connection to a bridge that is gone the moment it is given up.
  ///
  /// An ordinary close leaves Windows to deliver what was already written, retransmissions and
  /// all, and a command that arrives after the next session has opened ends that one: the
  /// bridge knows Flux by one id, whichever session it is. See <see cref="AbruptStream"/>.
  /// </summary>
  internal static HttpMessageHandler Connection() {
    return new SocketsHttpHandler {
      // The bridge signs its own certificate.
      SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
      ConnectCallback = async (context, cancellationToken) => {
        Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try {
          await socket.ConnectAsync(context.DnsEndPoint, cancellationToken).ConfigureAwait(false);

          return new AbruptStream(socket);
        } catch {
          socket.Dispose();
          throw;
        }
      },
    };
  }

  /// <summary>
  /// Tells the bridge that the session is over, and waits for it to answer. Never throws: a
  /// bridge that cannot be told ends the session by itself. Nothing is on its way to the
  /// bridge any more when this returns. Asked once: running out of time closes the connection.
  /// </summary>
  /// <param name="within">How long it may take in all.</param>
  internal void End(TimeSpan within) {
    using CancellationTokenSource deadline = new CancellationTokenSource(within);

    // The library takes no token. Disposed rather than only cancelled, which ends the request it
    // is in and also refuses the next one.
    using CancellationTokenRegistration abort = deadline.Token.Register(this.http.Dispose);

    // The caller is the stream's own thread, which has nothing left to do.
    this.EndAsync(deadline.Token).GetAwaiter().GetResult();
  }

  public void Dispose() {
    this.http.Dispose();
  }

  private async Task EndAsync(CancellationToken cancellationToken) {
    try {
      if(await this.FluxAsync(cancellationToken).ConfigureAwait(false) is not { } flux) {
        this.logger.LogInformation("The bridge did not say which application Flux is, so it is not told that the light stream has ended.");
        return;
      }

      if(await this.HolderAsync().ConfigureAwait(false) != flux) {
        return;
      }

      HuePutResponse answer = await this.api.SetStreamingAsync(this.areaId, active: false).ConfigureAwait(false);
      if(answer.HasErrors) {
        this.logger.LogInformation("The bridge would not end the light stream: {Errors}", string.Join(", ", answer.Errors.Select(error => error.Description)));
      } else {
        this.logger.LogInformation("The bridge was told that the light stream has ended.");
      }
    } catch(Exception e) when(e is OperationCanceledException or ObjectDisposedException) {
      this.logger.LogInformation("The bridge did not answer in time when told that the light stream has ended.");
    } catch(Exception e) when(e is HueException or HttpRequestException or JsonException or UnauthorizedAccessException) {
      // A bridge that is away, is starting up or no longer knows Flux's key.
      this.logger.LogInformation(e, "The bridge could not be told that the light stream has ended.");
    }
  }

  /// <summary>The bridge's id for Flux, or null when it does not say.</summary>
  private async Task<Guid?> FluxAsync(CancellationToken cancellationToken) {
    using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, this.identity);
    request.Headers.Add("hue-application-key", this.credentials.ApplicationKey);
    using HttpResponseMessage answer = await this.http.SendAsync(request, cancellationToken).ConfigureAwait(false);

    return answer.StatusCode == HttpStatusCode.OK
      && answer.Headers.TryGetValues("hue-application-id", out IEnumerable<string>? ids)
      && Guid.TryParse(ids.FirstOrDefault(), out Guid flux) ? flux : null;
  }

  /// <summary>Who is streaming to the area now, or null when nobody is.</summary>
  private async Task<Guid?> HolderAsync() {
    HueResponse<EntertainmentConfiguration> answer = await this.api.EntertainmentConfiguration.GetByIdAsync(this.areaId).ConfigureAwait(false);

    return answer.Data.FirstOrDefault() is { Status: EntertainmentConfigurationStatus.active } area ? area.ActiveStreamer?.Rid : null;
  }

  /// <summary>
  /// Resets its connection when it closes, which throws away what has not arrived. A plain
  /// stream says goodbye first, and that waits its turn behind the data.
  /// </summary>
  private sealed class AbruptStream(Socket socket): NetworkStream(socket, ownsSocket: true) {
    protected override void Dispose(bool disposing) {
      if(disposing) {
        this.Socket.Close(timeout: 0);
      }

      base.Dispose(disposing);
    }
  }
}
