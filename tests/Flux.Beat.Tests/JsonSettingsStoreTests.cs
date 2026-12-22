using Flux.TestSupport;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Xunit;

namespace Flux.Beat.Tests;

/// <summary>
/// What every settings file shares: the old file survives a failed write, an unreadable file
/// gives the fallback and a warning, and the caller picks whether a failed write is thrown.
/// </summary>
public sealed class JsonSettingsStoreTests: IDisposable {
  private sealed record Sample(string Name);

  private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-settings-store-" + Guid.NewGuid().ToString("n"));
  private readonly RecordingLogger<JsonSettingsStoreTests> log = new();

  public void Dispose() {
    if(Directory.Exists(this.directory)) {
      Directory.Delete(this.directory, recursive: true);
    }
  }

  [Fact]
  public void ASavedRecordComesBackAndNoTemporaryFileIsLeft() {
    JsonSettingsStore<Sample> store = this.Store(WriteFailure.Log);

    store.Save(new Sample("kept"));

    Assert.Equal(new Sample("kept"), this.Store(WriteFailure.Log).Load(new Sample("fallback")));
    Assert.Equal([this.FilePath], Directory.GetFiles(this.directory));
  }

  [Fact]
  public void AFailedWriteLeavesTheOldFileIntactAndRemovesTheTemporaryOne() {
    this.Store(WriteFailure.Log).Save(new Sample("old"));
    string before = File.ReadAllText(this.FilePath);
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    this.Store(WriteFailure.Log).Save(new Sample("new"));
    held.Dispose();

    Assert.Equal(before, File.ReadAllText(this.FilePath));
    Assert.Equal([this.FilePath], Directory.GetFiles(this.directory));
    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
  }

  [Fact]
  public void AFailedWriteIsThrownWhenTheCallerAsksForThat() {
    this.Store(WriteFailure.Throw).Save(new Sample("old"));
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    Assert.ThrowsAny<IOException>(() => this.Store(WriteFailure.Throw).Save(new Sample("new")));
  }

  [Fact]
  public void ACorruptFileLoadsTheFallbackAndWarns() {
    Directory.CreateDirectory(this.directory);
    File.WriteAllText(this.FilePath, "{ not json");

    Assert.Equal(new Sample("fallback"), this.Store(WriteFailure.Log).Load(new Sample("fallback")));

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<JsonException>(entry.Error);
  }

  [Fact]
  public void AMissingFileLoadsTheFallbackAndSaysNothing() {
    Assert.Equal(new Sample("fallback"), this.Store(WriteFailure.Log).Load(new Sample("fallback")));
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void UpdateChangesTheStoredRecord() {
    JsonSettingsStore<Sample> store = this.Store(WriteFailure.Log);
    store.Save(new Sample("a"));

    store.Update(new Sample("fallback"), current => current with { Name = current.Name + "b" });

    Assert.Equal(new Sample("ab"), store.Load(new Sample("fallback")));
  }

  private string FilePath => Path.Combine(this.directory, "sample.json");

  private JsonSettingsStore<Sample> Store(WriteFailure onWriteFailure) {
    return new JsonSettingsStore<Sample>(this.FilePath, new JsonSerializerOptions(), this.log, "sample settings", onWriteFailure);
  }
}
