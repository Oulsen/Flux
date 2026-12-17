using Flux.TestSupport;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Flux.Beat.Tests;

/// <summary>
/// What the beat store does with the file it keeps. Like the audio store, a file that
/// cannot be read is a forgotten source and a write that cannot happen is a warning,
/// because the source is saved as a side effect of changing it mid-set.
/// </summary>
public sealed class JsonBeatSettingsStoreTests: IDisposable {
  private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-beat-settings-" + Guid.NewGuid().ToString("n"));
  private readonly RecordingLogger<JsonBeatSettingsStore> log = new();

  public void Dispose() {
    if(Directory.Exists(this.directory)) {
      Directory.Delete(this.directory, recursive: true);
    }
  }

  [Fact]
  public void AMissingFileLoadsAsNothingChosenAndSaysNothing() {
    Assert.Equal(BeatSettings.Empty, this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void ASavedSourceComesBackFromANewStore() {
    this.Store().Save(new BeatSettings("link"));

    Assert.Equal(new BeatSettings("link"), this.Store().Load());
  }

  [Fact]
  public void SavingNothingChosenReadsBackAsNothingChosen() {
    this.Store().Save(new BeatSettings("link"));

    this.Store().Save(BeatSettings.Empty);

    Assert.Null(this.Store().Load().Source);
  }

  [Fact]
  public void SavingCreatesTheFolderItLivesIn() {
    Assert.False(Directory.Exists(this.directory));

    this.Store().Save(new BeatSettings("manual"));

    Assert.True(File.Exists(this.FilePath));
  }

  /// <summary>The shape on disk today, written by hand so a rename of the property is caught here.</summary>
  [Fact]
  public void AFileInTheShapeTheCurrentBuildWritesLoads() {
    this.WriteFile("""{ "Source": "audio" }""");

    Assert.Equal(new BeatSettings("audio"), this.Store().Load());
  }

  [Fact]
  public void WhatIsSavedIsIndentedTextWithTheRecordsOwnPropertyName() {
    this.Store().Save(new BeatSettings("audio"));

    string written = File.ReadAllText(this.FilePath);

    Assert.Contains("\"Source\": \"audio\"", written, StringComparison.Ordinal);
    Assert.Contains('\n', written);
  }

  [Fact]
  public void AFileThatIsNotJsonLoadsAsNothingChosenAndIsReportedAsAWarning() {
    this.WriteFile("{ this is not json");

    Assert.Equal(BeatSettings.Empty, this.Store().Load());

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<System.Text.Json.JsonException>(entry.Error);
  }

  [Fact]
  public void AFileHoldingJsonNullLoadsAsNothingChosen() {
    this.WriteFile("null");

    Assert.Equal(BeatSettings.Empty, this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void AFileSomebodyElseHoldsOpenLoadsAsNothingChosenAndIsReportedAsAWarning() {
    this.WriteFile("""{ "Source": "link" }""");
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    Assert.Equal(BeatSettings.Empty, this.Store().Load());

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  [Fact]
  public void AWriteThatFailsDoesNotThrowAndIsReportedAsAWarning() {
    this.WriteFile("""{ "Source": "link" }""");
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    this.Store().Save(new BeatSettings("manual"));

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  private string FilePath => Path.Combine(this.directory, "beat-settings.json");

  private JsonBeatSettingsStore Store() {
    return new JsonBeatSettingsStore(this.directory, this.log);
  }

  private void WriteFile(string text) {
    Directory.CreateDirectory(this.directory);
    File.WriteAllText(this.FilePath, text);
  }
}
