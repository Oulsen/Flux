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
  /// <param name="LetGo">
  /// How long a busy room may still be Flux's own old session, when the stream ended before
  /// Flux had learned its id. The bridge drops a quiet session after about ten seconds.
  /// </param>
  /// <param name="Settled">How long a session has to last before the next drop starts counting from nothing.</param>
  /// <param name="Search">
  /// How long the bridge stays quiet before it is looked for at another address. Doubles with
  /// every search after it, because one asks the whole network.
  /// </param>
  /// <param name="LongestSearch">Where that doubling stops: the discovery service, the last place asked, answers about once in this long.</param>
  internal sealed record RecoveryTimes(
    TimeSpan Every,
    TimeSpan Again,
    TimeSpan Answer,
    TimeSpan FirstRetry,
    TimeSpan LongestRetry,
    TimeSpan LetGo,
    TimeSpan Settled,
    TimeSpan Search,
    TimeSpan LongestSearch) {
    public static RecoveryTimes Default { get; } = new RecoveryTimes(
      Every: TimeSpan.FromSeconds(3),
      Again: TimeSpan.FromSeconds(1),
      Answer: TimeSpan.FromSeconds(2),
      FirstRetry: TimeSpan.FromSeconds(1),
      LongestRetry: TimeSpan.FromSeconds(30),
      LetGo: TimeSpan.FromSeconds(15),
      Settled: TimeSpan.FromSeconds(30),
      Search: TimeSpan.FromSeconds(15),
      LongestSearch: TimeSpan.FromMinutes(15));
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
    Silence silence = new Silence(this.Times);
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

          await this.SearchWhenDueAsync(silence, token).ConfigureAwait(false);
          continue;
        }

        if(unanswered >= UnansweredBeforeSaying) {
          this.logger.LogInformation("The bridge answers again.");
          await this.UnsayAsync(Silent).ConfigureAwait(false);
        }

        silence.End();
        unanswered = 0;
        wait = this.Times.Every;

        if(this.bridge.Connection.State == HueConnectionState.Failed) {
          this.bridge.NoteWorking();
        }

        if(reading.Area is { Streaming: true } area) {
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

        if(reading.Area is null) {
          this.GiveUp(session, Gone);
          return;
        }

        if(IsSomebodyElse(reading.Elsewhere, session.Streamer)) {
          this.GiveUp(session, TakenBy(reading.Elsewhere!));
          return;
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
  /// Looks for the bridge at another address once it has been quiet for long enough. A bridge
  /// that was moved to another cable or restarted may come back with a new one, and asking the
  /// old one for ever would never find it.
  /// </summary>
  private async Task SearchWhenDueAsync(Silence silence, CancellationToken token) {
    if(silence.IsTimeToSearch()) {
      await this.bridge.FindMovedBridgeAsync(token).ConfigureAwait(false);
    }
  }

  private static bool IsSomebodyElse(HueArea? elsewhere, Guid? flux) {
    return elsewhere is not null && (elsewhere.Streamer is null || elsewhere.Streamer != flux);
  }

  private static string TakenBy(HueArea elsewhere) {
    return $"Another application has started streaming to '{elsewhere.Name.Trim()}', and the bridge serves one stream at a time. Stop that first, then start light sync again.";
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

    return this.recovery = new Recovery(session.AreaId, session.Streamer, new Silence(this.Times)) { Attempts = settled ? 0 : session.Attempts };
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
      } while(await this.AttemptAsync(reopening, token).ConfigureAwait(false));
    } catch(OperationCanceledException) when(token.IsCancellationRequested) {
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

  /// <summary>
  /// One attempt, whatever it throws. The page says that Flux is opening the stream again,
  /// so the only ways out are the ones that change what it says.
  /// </summary>
  private async Task<bool> AttemptAsync(Recovery reopening, CancellationToken token) {
    try {
      return await this.TryReopenAsync(reopening, token).ConfigureAwait(false);
    } catch(Exception e) when(e is not OperationCanceledException || !token.IsCancellationRequested) {
      this.logger.LogWarning(e, "An attempt to reopen the light stream failed.");
      return true;
    }
  }

  /// <summary>One attempt.</summary>
  /// <returns>Whether another one is worth making.</returns>
  private async Task<bool> TryReopenAsync(Recovery reopening, CancellationToken token) {
    HueAreaReading reading = await this.bridge.ReadAreaAsync(reopening.AreaId, this.Times.Answer, token).ConfigureAwait(false);
    token.ThrowIfCancellationRequested();

    if(!reading.Answered) {
      await this.SearchWhenDueAsync(reopening.Silence, token).ConfigureAwait(false);
      return true;
    }

    reopening.Silence.End();

    if(reading.Area is not { } area) {
      if(!reopening.Missing) {
        // Worth a second opinion, like a drop: this ends the attempts.
        reopening.Missing = true;
        return true;
      }

      return this.Abandon(Gone);
    }

    reopening.Missing = false;

    if(area.Streaming) {
      // Flux itself, or possibly so: a session nobody sends to any more, left by a network
      // that went away or by an attempt that got through after it was given up on. The
      // bridge lets go of one that stays quiet.
      bool ours = reopening.Streamer is { } flux
        ? area.Streamer == flux
        : Stopwatch.GetElapsedTime(reopening.StartedAt) < this.Times.LetGo;

      return ours || this.Abandon(Busy(area));
    }

    if(IsSomebodyElse(reading.Elsewhere, reopening.Streamer)) {
      return this.Abandon(TakenBy(reading.Elsewhere!));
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

  /// <summary>Says why there will be no further attempt.</summary>
  /// <returns>Always false, which is <see cref="TryReopenAsync"/>'s answer for it.</returns>
  private bool Abandon(string why) {
    this.logger.LogWarning("The light stream is not being reopened: {Message}", why);
    this.bridge.Note(why);

    return false;
  }

  /// <summary>How long the bridge has been quiet, and when to look for it elsewhere. Used by one loop at a time.</summary>
  private sealed class Silence(RecoveryTimes times) {
    private long? since;
    private TimeSpan wait = times.Search;

    /// <summary>Called for every question that went unanswered.</summary>
    public bool IsTimeToSearch() {
      if(this.since is not { } start) {
        this.since = Stopwatch.GetTimestamp();
        return false;
      }

      if(Stopwatch.GetElapsedTime(start) < this.wait) {
        return false;
      }

      this.since = Stopwatch.GetTimestamp();
      this.wait = this.wait * 2 < times.LongestSearch ? this.wait * 2 : times.LongestSearch;
      return true;
    }

    public void End() {
      this.since = null;
      this.wait = times.Search;
    }
  }

  /// <summary>The attempts to get one dropped stream back, and the way to call them off.</summary>
  private sealed class Recovery(Guid areaId, Guid? streamer, Silence silence): IDisposable {
    public Guid AreaId { get; } = areaId;

    /// <summary>The bridge's id for Flux, or null when the stream dropped before it was learned.</summary>
    public Guid? Streamer { get; } = streamer;

    public Silence Silence { get; } = silence;

    public int Attempts { get; set; }

    /// <summary>Whether the last answer left the area out.</summary>
    public bool Missing { get; set; }

    public long StartedAt { get; } = Stopwatch.GetTimestamp();

    public CancellationTokenSource Cancellation { get; } = new CancellationTokenSource();

    public void Dispose() {
      this.Cancellation.Dispose();
    }
  }
}
