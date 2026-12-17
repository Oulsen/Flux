using Flux.Audio;
using Flux.TestSupport;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Flux.Web.Server.Tests;

/// <summary>
/// What the stage store does with the file it keeps. Unlike the other stores a file that
/// parses but holds values outside their ranges is refused as well, because a file is the
/// one route into <see cref="StageSettings"/> that no client message was validated on.
/// </summary>
public sealed class JsonStageSettingsStoreTests: IDisposable {
  private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-stage-settings-" + Guid.NewGuid().ToString("n"));
  private readonly RecordingLogger<JsonStageSettingsStore> log = new();

  public void Dispose() {
    if(Directory.Exists(this.directory)) {
      Directory.Delete(this.directory, recursive: true);
    }
  }

  [Fact]
  public void AMissingFileLoadsAsTheDefaultLookAndSaysNothing() {
    Assert.Equal(StageSettings.Default, this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void ASavedLookComesBackFromANewStore() {
    StageSettings look = new StageSettings(StageLayout.Mirrored, StageShape.ThinBars, StageColor.HueWave, SpectrumBands.Default, TrailMs: 400, HueSpeed: 55);

    this.Store().Save(look);

    Assert.Equal(look, this.Store().Load());
  }

  [Fact]
  public void SavingCreatesTheFolderItLivesIn() {
    Assert.False(Directory.Exists(this.directory));

    this.Store().Save(StageSettings.Default);

    Assert.True(File.Exists(this.FilePath));
  }

  /// <summary>
  /// The shape on disk today: properties under the record's own names and the enums as
  /// camel-cased words, written by hand so a change to either is caught here.
  /// </summary>
  [Fact]
  public void AFileInTheShapeTheCurrentBuildWritesLoads() {
    this.WriteFile($$"""{ "Layout": "mirrored", "Shape": "thinBars", "Color": "hueCycle", "Bands": {{SpectrumBands.Default}}, "TrailMs": 250, "HueSpeed": 60 }""");

    Assert.Equal(
      new StageSettings(StageLayout.Mirrored, StageShape.ThinBars, StageColor.HueCycle, SpectrumBands.Default, TrailMs: 250, HueSpeed: 60),
      this.Store().Load());
  }

  [Fact]
  public void WhatIsSavedNamesTheEnumsInCamelCase() {
    this.Store().Save(new StageSettings(StageLayout.Mirrored, StageShape.ChonkerBars, StageColor.RandomBeat, SpectrumBands.Default));

    string written = File.ReadAllText(this.FilePath);

    Assert.Contains("\"Layout\": \"mirrored\"", written, StringComparison.Ordinal);
    Assert.Contains("\"Shape\": \"chonkerBars\"", written, StringComparison.Ordinal);
    Assert.Contains("\"Color\": \"randomBeat\"", written, StringComparison.Ordinal);
  }

  [Fact]
  public void AFileFromBeforeTheTrailAndTheHueSpeedExistedLoadsWithTheirDefaults() {
    this.WriteFile($$"""{ "Layout": "upward", "Shape": "bars", "Color": "static", "Bands": {{SpectrumBands.Default}} }""");

    StageSettings loaded = this.Store().Load();

    Assert.Equal(StageColor.Static, loaded.Color);
    Assert.Equal(0, loaded.TrailMs);
    Assert.Equal(StageSettings.DefaultHueSpeed, loaded.HueSpeed);
  }

  /// <summary>Refused without a word: a file that parses is not a failure, only a value nobody may have.</summary>
  [Fact]
  public void AFileWithAValueOutOfRangeLoadsAsTheDefaultLookAndSaysNothing() {
    this.WriteFile($$"""{ "Layout": "upward", "Shape": "bars", "Color": "static", "Bands": {{SpectrumBands.Default}}, "TrailMs": 99999 }""");

    Assert.Equal(StageSettings.Default, this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void AFileThatNamesAShapeThatDoesNotExistLoadsAsTheDefaultLookAndIsReportedAsAWarning() {
    this.WriteFile($$"""{ "Layout": "upward", "Shape": "triangles", "Color": "static", "Bands": {{SpectrumBands.Default}} }""");

    Assert.Equal(StageSettings.Default, this.Store().Load());

    Assert.Equal(LogLevel.Warning, Assert.Single(this.log.Entries).Level);
  }

  [Fact]
  public void AFileThatIsNotJsonLoadsAsTheDefaultLookAndIsReportedAsAWarning() {
    this.WriteFile("{ this is not json");

    Assert.Equal(StageSettings.Default, this.Store().Load());

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<System.Text.Json.JsonException>(entry.Error);
  }

  [Fact]
  public void AFileHoldingJsonNullLoadsAsTheDefaultLook() {
    this.WriteFile("null");

    Assert.Equal(StageSettings.Default, this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void AFileSomebodyElseHoldsOpenLoadsAsTheDefaultLookAndIsReportedAsAWarning() {
    this.Store().Save(new StageSettings(StageLayout.Mirrored, StageShape.Pixel, StageColor.HueWave, SpectrumBands.Default));
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    Assert.Equal(StageSettings.Default, this.Store().Load());

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  /// <summary>Saved on every slider drag, so a throw here would drop the page: it is reported instead.</summary>
  [Fact]
  public void AWriteThatFailsDoesNotThrowAndIsReportedAsAWarning() {
    this.Store().Save(StageSettings.Default);
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    this.Store().Save(new StageSettings(StageLayout.Mirrored, StageShape.Pixel, StageColor.HueWave, SpectrumBands.Default));

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  private string FilePath => Path.Combine(this.directory, "stage-settings.json");

  private JsonStageSettingsStore Store() {
    return new JsonStageSettingsStore(this.directory, this.log);
  }

  private void WriteFile(string text) {
    Directory.CreateDirectory(this.directory);
    File.WriteAllText(this.FilePath, text);
  }
}
