using Microsoft.Extensions.Logging;

namespace Flux.Web.Server.Tests;

/// <summary>A logger that keeps what it was given, for a test that asserts a failure was reported.</summary>
internal sealed class RecordingLogger<T>: ILogger<T> {
  private readonly List<(LogLevel Level, string Message, Exception? Exception)> entries = [];

  public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Entries {
    get {
      lock(this.entries) {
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
    lock(this.entries) {
      this.entries.Add((logLevel, formatter(state, exception), exception));
    }
  }
}
