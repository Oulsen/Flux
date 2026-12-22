using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Flux.Hue;

/// <summary>
/// Notices that the bridge has dropped the stream, and opens it again.
///
/// The bridge has to be asked. Frames go out over UDP, so a send succeeds whether or not
/// anything is listening, and the stream thread measures a perfect fifty frames a second
/// into a session that ended a minute ago.
///
/// A room that another application is streaming to is never taken back. The bridge reports
/// an id for whoever holds the session, which tells Flux from somebody else.
/// </summary>
public sealed partial class HueStreamService {
  /// <summary>
  /// The waits around a dropped stream. All of them Flux's own, reasoned and not measured.
  /// </summary>
  /// <param name="Every">Between two looks at a healthy stream.</param>
  /// <param name="Again">
  /// Before asking again after an answer that needs a second opinion. An application taking
  /// the room over stops the old session before it starts its own, and one look in between
  /// would read that as a drop.
  /// </param>
  /// <param name="Answer">How long the bridge gets for one answer.</param>
  /// <param name="FirstRetry">Before the first attempt to reopen. Doubles with every attempt after it.</param>
  /// <param name="LongestRetry">Where that doubling stops, so a bridge that was off for an hour is found within half a minute.</param>
  /// <param name="Settled">How long a session has to last before the next drop starts counting from nothing.</param>
  internal sealed record RecoveryTimes(
    TimeSpan Every,
    TimeSpan Again,
    TimeSpan Answer,
    TimeSpan FirstRetry,
    TimeSpan LongestRetry,
    TimeSpan Settled) {
    public static RecoveryTimes Default { get; } = new RecoveryTimes(
      Every: TimeSpan.FromSeconds(3),
      Again: TimeSpan.FromSeconds(1),
      Answer: TimeSpan.FromSeconds(2),
      FirstRetry: TimeSpan.FromSeconds(1),
      LongestRetry: TimeSpan.FromSeconds(30),
      Settled: TimeSpan.FromSeconds(30));
  }

  /// <summary>How many looks in a row go unanswered before the page is told. One is an ordinary lost request.</summary>
  private const int UnansweredBeforeSaying = 2;

  private const string Dropped = "The lights lost their stream from Flux. Opening it again.";
  private const string Silent = "The bridge is not answering, so the lights may have stopped. Flux keeps trying.";

  /// <summary>Set by tests, which cannot wait for seconds.</summary>
  internal RecoveryTimes Times { get; set; } = RecoveryTimes.Default;

  /// <summary>The attempts to get a dropped stream back, or null when there are none. Guarded by the gate.</summary>
  [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Each recovery is disposed by its own loop, which the service's disposal cancels.")]
  private Recovery? recovery;

  /// <summary>Looks at a running stream from the bridge's side until it ends.</summary>
  private async Task WatchAsync(Session session, CancellationToken token) {
    int unanswered = 0;
    bool suspected = false;
    TimeSpan wait = this.Times.Again;

    try {
      while(true) {
        await Task.Delay(wait, token).ConfigureAwait(false);
        HueAreaReading reading = await this.bridge.ReadAreaAsync(session.AreaId, this.Times.Answer, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        if(!reading.Answered) {
          // Silence is not a drop: the session may well be alive behind a bad link, and
          // opening a second one would end it.
          suspected = false;
          wait = this.Times.Again;

          if(++unanswered == UnansweredBeforeSaying) {
            this.logger.LogWarning("The bridge is not answering while the light stream runs.");
            this.bridge.Note(Silent);
          }

          continue;
        }

        if(unanswered >= UnansweredBeforeSaying) {
          this.logger.LogInformation("The bridge answers again.");
          this.bridge.Note(null);
        }

        unanswered = 0;
        wait = this.Times.Every;

        if(reading.Area is not { } area) {
          this.GiveUp(session, Gone);
          return;
        }

        if(area.Streaming) {
          suspected = false;

          if(session.Streamer is null) {
            session.Streamer = area.Streamer;
          } else if(area.Streamer is { } holder && holder != session.Streamer) {
            this.GiveUp(session, Busy(area));
            return;
          }

          continue;
        }

        if(!suspected) {
          suspected = true;
          wait = this.Times.Again;
          continue;
        }

        if(this.TryRelease(session, reopen: true, out Recovery? reopening) && reopening is not null) {
          this.logger.LogWarning("The bridge has ended the light stream. Opening it again.");
          await this.RecoverAsync(reopening).ConfigureAwait(false);
        }

        return;
      }
    } catch(OperationCanceledException) {
      // The stream was stopped, or ended by itself.
      await this.UnsayAsync(Silent).ConfigureAwait(false);
    }
  }

  /// <summary>
  /// Takes back one of the messages above, unless something else has been said since.
  ///
  /// Yields first, because a stop cancels under the gate and may run what follows on its
  /// own thread. The bridge takes its lock before the gate when it announces a change, so
  /// speaking to it with the gate held is a deadlock waiting for a busy moment.
  /// </summary>
  private async Task UnsayAsync(string said) {
    await Task.Yield();

    if(this.bridge.Connection.Message == said) {
      this.bridge.Note(null);
    }
  }

  /// <summary>Ends a session that is not coming back, and says why.</summary>
  private void GiveUp(Session session, string why) {
    if(!this.TryRelease(session, reopen: false, out _)) {
      return;
    }

    this.logger.LogWarning("The light stream has ended: {Message}", why);
    this.bridge.Note(why);
    this.Changed?.Invoke();
  }

  /// <summary>
  /// Takes the service back from a session and leaves its pump to close it.
  /// </summary>
  /// <returns>False when somebody stopped the stream first, which leaves nothing to do.</returns>
  private bool TryRelease(Session session, bool reopen, out Recovery? reopening) {
    lock(this.gate) {
      reopening = null;

      if(!ReferenceEquals(this.current, session)) {
        return false;
      }

      if(reopen) {
        reopening = this.BeginRecovery(session);
      }

      // Under the lock, because the pump disposes this once it has been through it.
      session.Cancellation.Cancel();
      this.current = null;
      this.running = false;

      return true;
    }
  }

  /// <summary>Called with the gate held, so there is no moment at which a dropped stream reads as a stopped one.</summary>
  private Recovery BeginRecovery(Session session) {
    bool settled = Stopwatch.GetElapsedTime(session.StartedAt) >= this.Times.Settled;

    return this.recovery = new Recovery(session.AreaId, session.Streamer) { Attempts = settled ? 0 : session.Attempts };
  }

  /// <summary>Tries until the stream is open, the room is somebody else's, or somebody presses stop.</summary>
  private async Task RecoverAsync(Recovery reopening) {
    CancellationToken token = reopening.Cancellation.Token;

    this.bridge.Note(Dropped);
    this.Changed?.Invoke();

    try {
      do {
        await Task.Delay(this.RetryDelay(reopening.Attempts), token).ConfigureAwait(false);
        reopening.Attempts++;
      } while(await this.TryReopenAsync(reopening, token).ConfigureAwait(false));
    } catch(OperationCanceledException) {
      // Stopped, or another room was chosen.
      await this.UnsayAsync(Dropped).ConfigureAwait(false);
    } finally {
      bool ended;

      lock(this.gate) {
        ended = ReferenceEquals(this.recovery, reopening);

        if(ended) {
          this.recovery = null;
        }

        reopening.Dispose();
      }

      if(ended) {
        this.Changed?.Invoke();
      }
    }
  }

  private TimeSpan RetryDelay(int attempts) {
    double doubled = this.Times.FirstRetry.TotalMilliseconds * Math.Pow(2, attempts);

    return TimeSpan.FromMilliseconds(Math.Min(doubled, this.Times.LongestRetry.TotalMilliseconds));
  }

  /// <summary>One attempt.</summary>
  /// <returns>Whether another one is worth making.</returns>
  private async Task<bool> TryReopenAsync(Recovery reopening, CancellationToken token) {
    HueAreaReading reading = await this.bridge.ReadAreaAsync(reopening.AreaId, this.Times.Answer, token).ConfigureAwait(false);
    token.ThrowIfCancellationRequested();

    if(!reading.Answered) {
      return true;
    }

    if(reading.Area is not { } area) {
      this.logger.LogWarning("{Message}", Gone);
      this.bridge.Note(Gone);
      return false;
    }

    if(area.Streaming) {
      if(area.Streamer is { } holder && holder == reopening.Streamer) {
        // Flux itself: an attempt that was given up on got through after all, and nobody
        // sends to it. The bridge lets go of a session that stays quiet.
        return true;
      }

      string busy = Busy(area);
      this.logger.LogWarning("{Message}", busy);
      this.bridge.Note(busy);
      return false;
    }

    HueBridge located;
    HueCredentials keys;
    Session session;

    lock(this.gate) {
      if(!ReferenceEquals(this.recovery, reopening)
        || this.bridge.Connection.Bridge is not { } bridgeNow
        || this.credentials.Load() is not { } keysNow) {
        return false;
      }

      located = bridgeNow;
      keys = keysNow;
      session = this.Claim(new Session(reopening.AreaId) { Streamer = reopening.Streamer, Attempts = reopening.Attempts });
    }

    return !await this.OpenSessionAsync(located, keys, session, isFree: null, token).ConfigureAwait(false);
  }

  /// <summary>The attempts to get one dropped stream back, and the way to call them off.</summary>
  private sealed class Recovery(Guid areaId, Guid? streamer): IDisposable {
    public Guid AreaId { get; } = areaId;

    /// <summary>The bridge's id for Flux, or null when the stream dropped before it was learned.</summary>
    public Guid? Streamer { get; } = streamer;

    public int Attempts { get; set; }

    public CancellationTokenSource Cancellation { get; } = new CancellationTokenSource();

    public void Dispose() {
      this.Cancellation.Dispose();
    }
  }
}
