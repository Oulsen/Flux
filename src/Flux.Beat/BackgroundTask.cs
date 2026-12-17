using Microsoft.Extensions.Logging;

namespace Flux.Beat;

/// <summary>
/// Starting work nobody will await, without losing its failure.
///
/// A discarded task that faults is never observed, so nothing is logged and the page waits
/// for an answer that is not coming. Every place that starts one on purpose says so here
/// and gets the failure in the log, with what it was doing.
/// </summary>
public static class BackgroundTask {
  /// <summary>
  /// Lets <paramref name="task"/> run on its own and logs it if it faults. A cancellation
  /// is not a failure: it is how a stopping host ends its work.
  /// </summary>
  /// <param name="task">The work already started.</param>
  /// <param name="log">Where a failure goes.</param>
  /// <param name="doing">What the task was for, as a phrase after "while": "checking for an update".</param>
  public static void FireAndForget(this Task task, ILogger log, string doing) {
    ArgumentNullException.ThrowIfNull(task);
    ArgumentNullException.ThrowIfNull(log);
    ArgumentException.ThrowIfNullOrWhiteSpace(doing);

    _ = task.ContinueWith(
      finished => {
        if(finished.IsFaulted) {
          log.LogError(finished.Exception!.GetBaseException(), "A background task failed while {Doing}.", doing);
        }
      },
      CancellationToken.None,
      TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.NotOnCanceled,
      TaskScheduler.Default);
  }
}
