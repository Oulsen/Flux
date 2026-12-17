using Microsoft.Extensions.Logging;

namespace Flux.TestSupport;

/// <summary>
/// A logger that keeps what it was told, for tests that assert a failure was reported
/// and at what level - the level is part of how loudly a store admits to losing a
/// preference.
///
/// Linked into the test projects that need it rather than moved into a project of its
/// own, for the reason the shared fake clock gives.
/// </summary>
internal sealed class RecordingLogger<T>: ILogger<T> {
  private readonly object gate = new();
  private readonly List<LogEntry> entries = [];

  /// <summary>Everything logged so far, oldest first.</summary>
  internal IReadOnlyList<LogEntry> Entries {
    get {
      lock(this.gate) {
        return [.. this.entries];
      }
    }
  }

  public IDisposable? BeginScope<TState>(TState state) where TState : notnull {
    return null;
  }

  public bool IsEnabled(LogLevel logLevel) {
    return true;
  }

  public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
    ArgumentNullException.ThrowIfNull(formatter);

    lock(this.gate) {
      this.entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
    }
  }
}

/// <summary>One thing a <see cref="RecordingLogger{T}"/> was told.</summary>
internal readonly record struct LogEntry(LogLevel Level, string Message, Exception? Error);
