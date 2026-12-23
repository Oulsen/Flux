using Flux.Audio;
using Flux.Web.Server.Protocol;
using Microsoft.Extensions.Hosting;

namespace Flux.Web.Server;

/// <summary>
/// Tells every browser where a replayed recording is.
///
/// Looked at on a timer, since a position moves on its own, and sent only when it has
/// changed: a paused replay says nothing. Starts nothing in a build with no audio, and
/// sends nothing while no recording is loaded.
/// </summary>
public sealed class ReplayBroadcaster: IHostedService, IDisposable {
  private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

  private readonly SocketHub hub;
  private readonly IAudioReplay? replay;

  private CancellationTokenSource? stopping;
  private Task? sampling;
  private ReplayStatus? sent;

  public ReplayBroadcaster(SocketHub hub, IAudioReplay? replay) {
    this.hub = hub ?? throw new ArgumentNullException(nameof(hub));
    this.replay = replay;
  }

  public Task StartAsync(CancellationToken cancellationToken) {
    if(this.replay is null) {
      return Task.CompletedTask;
    }

    this.stopping = new CancellationTokenSource();
    this.sampling = this.SampleAsync(this.stopping.Token);

    return Task.CompletedTask;
  }

  public async Task StopAsync(CancellationToken cancellationToken) {
    if(this.stopping is not null) {
      await this.stopping.CancelAsync().ConfigureAwait(false);
    }

    if(this.sampling is not null) {
      await this.sampling.ConfigureAwait(false);
    }
  }

  public void Dispose() {
    this.stopping?.Dispose();
  }

  /// <summary>Sends the position if it has moved. Internal so a test can drive it without the timer.</summary>
  /// <returns>False when there was nothing new to send.</returns>
  internal bool TryBroadcast() {
    if(this.replay?.Status is not ReplayStatus now || now == this.sent || !this.hub.HasClients) {
      return false;
    }

    this.sent = now;
    this.hub.Broadcast(Frames.Replay(now));

    return true;
  }

  private async Task SampleAsync(CancellationToken token) {
    using PeriodicTimer timer = new PeriodicTimer(Interval);

    try {
      while(await timer.WaitForNextTickAsync(token).ConfigureAwait(false)) {
        this.TryBroadcast();
      }
    } catch(OperationCanceledException) {
      // Shutdown.
    }
  }
}
