using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Flux.Beat;

/// <summary>What a store does when a write fails.</summary>
public enum WriteFailure {
  /// <summary>
  /// Logs and carries on. For a setting saved as a side effect of something else, where a full
  /// disk must cost the memory of a choice and not the choice.
  /// </summary>
  Log,

  /// <summary>Lets the exception reach the caller, who answers it. For a deliberate act of setup.</summary>
  Throw,
}

/// <summary>
/// One JSON file holding one settings record, written so a crash costs at most the change.
///
/// Lives in <c>Flux.Beat</c> beside <see cref="BackgroundTask"/> because that is the one project every
/// store's project already references, so the stores share this instead of each repeating it.
/// A write goes to a temporary file in the same folder and replaces the old one, so the old
/// file is intact until the new one is complete. A file that cannot be read gives the fallback and a
/// log entry, never a failed start. What a failed write does is the caller's choice
/// (<see cref="WriteFailure"/>), because the callers differ on who is waiting for the answer.
/// </summary>
/// <typeparam name="T">The record stored. It must round-trip through <see cref="JsonSerializer"/>.</typeparam>
public sealed class JsonSettingsStore<T> {
  private readonly string path;
  private readonly JsonSerializerOptions options;
  private readonly ILogger logger;
  private readonly string what;
  private readonly WriteFailure onWriteFailure;
  private readonly LogLevel failureLevel;
  private readonly Lock gate = new();

  /// <param name="path">The file.</param>
  /// <param name="options">The serializer options, the same for the read and the write.</param>
  /// <param name="logger">Where failures go.</param>
  /// <param name="what">What the file holds, as a phrase in the log: "Hue settings".</param>
  /// <param name="onWriteFailure">Whether a failed write is logged or thrown.</param>
  /// <param name="failureLevel">The level of the entries this store writes about a failure.</param>
  public JsonSettingsStore(
    string path,
    JsonSerializerOptions options,
    ILogger logger,
    string what,
    WriteFailure onWriteFailure,
    LogLevel failureLevel = LogLevel.Warning) {
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    ArgumentNullException.ThrowIfNull(options);
    ArgumentNullException.ThrowIfNull(logger);
    ArgumentException.ThrowIfNullOrWhiteSpace(what);

    this.path = path;
    this.options = options;
    this.logger = logger;
    this.what = what;
    this.onWriteFailure = onWriteFailure;
    this.failureLevel = failureLevel;
  }

  /// <summary>
  /// The stored record, or <paramref name="fallback"/> when there is none or it cannot be read.
  /// </summary>
  public T Load(T fallback) {
    lock(this.gate) {
      return this.LoadLocked(fallback);
    }
  }

  /// <summary>Stores the record, replacing anything already there.</summary>
  public void Save(T value) {
    lock(this.gate) {
      this.SaveLocked(value);
    }
  }

  /// <summary>
  /// Changes the stored record and keeps the rest, the read and the write under one hold of the
  /// gate so two changes cannot each write back a record read before the other's.
  /// </summary>
  public void Update(T fallback, Func<T, T> change) {
    ArgumentNullException.ThrowIfNull(change);

    lock(this.gate) {
      this.SaveLocked(change(this.LoadLocked(fallback)));
    }
  }

  private T LoadLocked(T fallback) {
    if(!File.Exists(this.path)) {
      return fallback;
    }

    try {
      return JsonSerializer.Deserialize<T>(File.ReadAllText(this.path), this.options) ?? fallback;
    } catch(Exception e) when(e is JsonException or IOException or UnauthorizedAccessException) {
      // A preference nobody can read is not worth failing a launch over: the cost is one forgotten
      // choice, against an application that will not start because of a file somebody hand-edited.
      this.logger.Log(this.failureLevel, e, "The {What} at {Path} could not be read. Starting with the defaults.", this.what, this.path);
      return fallback;
    }
  }

  private void SaveLocked(T value) {
    string temporary = this.path + ".tmp";

    try {
      Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
      File.WriteAllText(temporary, JsonSerializer.Serialize(value, this.options));
      File.Move(temporary, this.path, overwrite: true);
    } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
      DeleteQuietly(temporary);

      // Replacing a file another process holds open is reported as "access denied" rather than as a
      // sharing violation, so one kind of failure is what a caller catches.
      IOException failure = e as IOException ?? new IOException(e.Message, e);

      if(this.onWriteFailure == WriteFailure.Throw) {
        throw failure;
      }

      this.logger.Log(this.failureLevel, failure, "The {What} could not be remembered in {Path}.", this.what, this.path);
    }
  }

  private static void DeleteQuietly(string file) {
    try {
      File.Delete(file);
    } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
      // A leftover temporary file is overwritten by the next write: nothing to answer.
    }
  }
}
