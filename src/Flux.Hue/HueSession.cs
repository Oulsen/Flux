using HueApi;
using HueApi.Extensions;
using HueApi.Models;
using HueApi.Models.Exceptions;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Flux.Hue;

/// <summary>
/// Flux's hold on the bridge's one entertainment session, and the end of it.
///
/// The bridge gives the room back when the stream's connection is closed, within about a second
/// in every log so far. That close is one datagram over UDP, though, and one that is lost leaves
/// the bridge to its own timeout, with its lamps waiting for frames that are not coming. The
/// command to end a session is answered.
///
/// <b>Only a session that is still Flux's own is ended.</b> The bridge takes the command from
/// any application it has paired with, so one sent blindly would switch off whoever took the
/// room over.
/// </summary>
internal sealed class HueSession {
  /// <summary>
  /// How long ending the session may take in all. Shorter than the two seconds a next start
  /// waits for the last one to close: the bridge knows Flux by one id, whichever session it
  /// is, and an end that arrived after that start would end the new session.
  /// </summary>
  private static readonly TimeSpan Longest = TimeSpan.FromSeconds(1.5);

  private readonly LocalHueApi api;
  private readonly Guid areaId;
  private readonly ILogger logger;

  /// <summary>
  /// The bridge's id for Flux, asked for as the session opens, or null when it did not say.
  /// Not waited for there: the lights should not start later for something only the end needs.
  /// </summary>
  private readonly Task<Guid?> flux;

  /// <summary>Takes hold of a session that has just been opened.</summary>
  internal HueSession(LocalHueApi api, Guid areaId, ILogger logger) {
    this.api = api;
    this.areaId = areaId;
    this.logger = logger;
    this.flux = this.HolderAsync();
  }

  /// <summary>
  /// Tells the bridge that the session is over, and waits for it to answer. Never throws: a
  /// bridge that cannot be told ends the session by itself.
  /// </summary>
  internal void End() {
    try {
      // The caller is the stream's own thread, which has nothing left to do.
      this.EndAsync().WaitAsync(Longest).GetAwaiter().GetResult();
    } catch(TimeoutException) {
      this.logger.LogInformation("The bridge did not answer in time when told that the light stream has ended.");
    }
  }

  private async Task EndAsync() {
    long started = Environment.TickCount64;

    if(await this.flux.ConfigureAwait(false) is not { } own || await this.HolderAsync().ConfigureAwait(false) != own) {
      return;
    }

    // Given up on by now, so a next start may already be on its way.
    if(Environment.TickCount64 - started >= Longest.TotalMilliseconds) {
      return;
    }

    try {
      HuePutResponse answer = await this.api.SetStreamingAsync(this.areaId, active: false).ConfigureAwait(false);
      if(answer.HasErrors) {
        this.logger.LogInformation("The bridge would not end the light stream: {Errors}", string.Join(", ", answer.Errors.Select(error => error.Description)));
      } else {
        this.logger.LogInformation("The bridge was told that the light stream has ended.");
      }
    } catch(Exception e) when(IsBridgeTrouble(e)) {
      this.logger.LogInformation(e, "The bridge could not be told that the light stream has ended.");
    }
  }

  /// <summary>Who is streaming to the area now, or null when nobody is or the bridge does not say.</summary>
  private async Task<Guid?> HolderAsync() {
    try {
      HueResponse<EntertainmentConfiguration> answer = await this.api.EntertainmentConfiguration.GetByIdAsync(this.areaId).ConfigureAwait(false);

      return answer.Data.FirstOrDefault() is { Status: EntertainmentConfigurationStatus.active } area ? area.ActiveStreamer?.Rid : null;
    } catch(Exception e) when(IsBridgeTrouble(e)) {
      this.logger.LogDebug(e, "The bridge did not say who is streaming.");

      return null;
    }
  }

  /// <summary>What a bridge that is away, starting up or no longer knows Flux's key turns into.</summary>
  private static bool IsBridgeTrouble(Exception e) {
    return e is HueException or HttpRequestException or JsonException or UnauthorizedAccessException or OperationCanceledException;
  }
}
