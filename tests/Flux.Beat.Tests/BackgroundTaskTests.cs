using Microsoft.Extensions.Logging;
using Xunit;

namespace Flux.Beat.Tests;

public sealed class BackgroundTaskTests {
  [Fact]
  public async Task LogsAFailureWithWhatTheTaskWasDoing() {
    ListLogger log = new ListLogger();
    TaskCompletionSource work = new TaskCompletionSource();

    work.Task.FireAndForget(log, "checking for an update");
    work.SetException(new InvalidOperationException("no network"));
    await log.Logged.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    (LogLevel level, string message, Exception? exception) = Assert.Single(log.Entries);
    Assert.Equal(LogLevel.Error, level);
    Assert.Contains("checking for an update", message, StringComparison.Ordinal);
    Assert.IsType<InvalidOperationException>(exception);
  }

  /// <summary>A stopping host cancels its work, which is not a failure to report.</summary>
  [Fact]
  public async Task SaysNothingAboutACancellation() {
    ListLogger log = new ListLogger();
    using CancellationTokenSource cancelled = new CancellationTokenSource();
    Task work = Task.Delay(Timeout.Infinite, cancelled.Token);

    work.FireAndForget(log, "waiting");
    await cancelled.CancelAsync();
    await Task.Delay(100, TestContext.Current.CancellationToken);

    Assert.Empty(log.Entries);
  }

  private sealed class ListLogger: ILogger {
    private readonly List<(LogLevel, string, Exception?)> entries = [];

    public TaskCompletionSource Logged { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<(LogLevel, string, Exception?)> Entries {
      get {
        lock(this.entries) {
          return [.. this.entries];
        }
      }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
      lock(this.entries) {
        this.entries.Add((logLevel, formatter(state, exception), exception));
      }

      this.Logged.TrySetResult();
    }
  }
}
