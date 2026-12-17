using Flux.TestSupport;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Flux.Audio.Tests;

/// <summary>
/// What the audio store does with the file it keeps, including the failures: a file
/// nobody can read is a forgotten preference and not a failed launch, and a write that
/// cannot happen is a warning and not an exception, because this is saved as a side
/// effect of picking a device mid-set.
/// </summary>
public sealed class JsonAudioSettingsStoreTests: IDisposable {
  private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-audio-settings-" + Guid.NewGuid().ToString("n"));
  private readonly RecordingLogger<JsonAudioSettingsStore> log = new();

  public void Dispose() {
    if(Directory.Exists(this.directory)) {
      Directory.Delete(this.directory, recursive: true);
    }
  }

  [Fact]
  public void AMissingFileLoadsAsNothingChosenAndSaysNothing() {
    Assert.Equal(AudioSettings.Empty, this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void ASavedChoiceComesBackFromANewStore() {
    this.Store().Save(new AudioSettings("{0.0.0.00000000}.{device}", Sensitivity: 7));

    Assert.Equal(new AudioSettings("{0.0.0.00000000}.{device}", Sensitivity: 7), this.Store().Load());
  }

  [Fact]
  public void SavingCreatesTheFolderItLivesIn() {
    Assert.False(Directory.Exists(this.directory));

    this.Store().Save(new AudioSettings("device"));

    Assert.True(File.Exists(this.FilePath));
  }

  [Fact]
  public void UpdateChangesTheStoredRecordAndKeepsTheRest() {
    JsonAudioSettingsStore store = this.Store();
    store.Save(new AudioSettings("device", Sensitivity: 3));

    store.Update(current => current with { Sensitivity = 9 });

    Assert.Equal(new AudioSettings("device", Sensitivity: 9), this.Store().Load());
  }

  /// <summary>
  /// The shape on disk today, written by hand so that a rename of a property or a change
  /// to the serializer's options is caught here and not by somebody's forgotten device.
  /// </summary>
  [Fact]
  public void AFileInTheShapeTheCurrentBuildWritesLoads() {
    this.WriteFile("""{ "DeviceId": "abc", "Sensitivity": 4 }""");

    Assert.Equal(new AudioSettings("abc", Sensitivity: 4), this.Store().Load());
  }

  [Fact]
  public void AFileFromBeforeSensitivityExistedLoadsWithoutOne() {
    this.WriteFile("""{ "DeviceId": "abc" }""");

    Assert.Equal(new AudioSettings("abc", Sensitivity: null), this.Store().Load());
  }

  [Fact]
  public void WhatIsSavedIsIndentedTextWithTheRecordsOwnPropertyNames() {
    this.Store().Save(new AudioSettings("abc", Sensitivity: 4));

    string written = File.ReadAllText(this.FilePath);

    Assert.Contains("\"DeviceId\": \"abc\"", written, StringComparison.Ordinal);
    Assert.Contains("\"Sensitivity\": 4", written, StringComparison.Ordinal);
    Assert.Contains('\n', written);
  }

  [Fact]
  public void AFileThatIsNotJsonLoadsAsNothingChosenAndIsReportedAsAWarning() {
    this.WriteFile("{ this is not json");

    Assert.Equal(AudioSettings.Empty, this.Store().Load());

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<System.Text.Json.JsonException>(entry.Error);
  }

  [Fact]
  public void AFileHoldingJsonNullLoadsAsNothingChosen() {
    this.WriteFile("null");

    Assert.Equal(AudioSettings.Empty, this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void AFileSomebodyElseHoldsOpenLoadsAsNothingChosenAndIsReportedAsAWarning() {
    this.WriteFile("""{ "DeviceId": "abc" }""");
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    Assert.Equal(AudioSettings.Empty, this.Store().Load());

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  /// <summary>
  /// The difference from the Hue store, which lets the same failure throw: this one is
  /// saved from a device pick mid-set, where an exception would read as a refusal.
  /// </summary>
  [Fact]
  public void AWriteThatFailsDoesNotThrowAndIsReportedAsAWarning() {
    this.WriteFile("""{ "DeviceId": "abc" }""");
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    this.Store().Save(new AudioSettings("other"));

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  private string FilePath => Path.Combine(this.directory, "audio-settings.json");

  private JsonAudioSettingsStore Store() {
    return new JsonAudioSettingsStore(this.directory, this.log);
  }

  private void WriteFile(string text) {
    Directory.CreateDirectory(this.directory);
    File.WriteAllText(this.FilePath, text);
  }
}
