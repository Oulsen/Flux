using Flux.TestSupport;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Flux.App.Tests;

/// <summary>
/// What the window's own store does with the file it keeps. Its failures are the quietest
/// of any store: a place that cannot be remembered is reported at debug level and the
/// window opens where it opens, because nothing about the music depends on it.
/// </summary>
public sealed class WindowPlacementStoreTests: IDisposable {
  private readonly string directory = Path.Combine(Path.GetTempPath(), "flux-window-placement-" + Guid.NewGuid().ToString("n"));
  private readonly RecordingLogger<WindowPlacementStore> log = new();

  public void Dispose() {
    if(Directory.Exists(this.directory)) {
      Directory.Delete(this.directory, recursive: true);
    }
  }

  [Fact]
  public void AMissingFileLoadsAsNoPlaceAndSaysNothing() {
    Assert.Null(this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void ASavedPlaceComesBackFromANewStore() {
    WindowPlacement saved = new WindowPlacement(-5, 30, 1400, 900, Maximized: true);

    this.Store().Save(saved);

    Assert.Equal(saved, this.Store().Load());
  }

  [Fact]
  public void SavingCreatesTheFolderItLivesIn() {
    Assert.False(Directory.Exists(this.directory));

    this.Store().Save(new WindowPlacement(1, 2, 800, 600, Maximized: false));

    Assert.True(File.Exists(this.FilePath));
  }

  /// <summary>The shape on disk today, written by hand so a rename of a property is caught here.</summary>
  [Fact]
  public void AFileInTheShapeTheCurrentBuildWritesLoads() {
    this.WriteFile("""{ "X": 10, "Y": 20, "Width": 1300, "Height": 820, "Maximized": true }""");

    Assert.Equal(new WindowPlacement(10, 20, 1300, 820, Maximized: true), this.Store().Load());
  }

  /// <summary>
  /// A property the file lacks reads as zero rather than as a refusal. The result is a
  /// place that <see cref="WindowPlacement.IsUsableOn"/> then declines, which is where
  /// this store's output is judged.
  /// </summary>
  [Fact]
  public void AFileMissingPropertiesLoadsThemAsZeroAndIsNotUsable() {
    this.WriteFile("""{ "X": 10 }""");

    WindowPlacement? loaded = this.Store().Load();

    Assert.Equal(new WindowPlacement(10, 0, 0, 0, Maximized: false), loaded);
    Assert.False(loaded!.IsUsableOn([new System.Drawing.Rectangle(0, 0, 1920, 1040)]));
  }

  [Fact]
  public void AFileThatIsNotJsonLoadsAsNoPlaceAndIsReportedAtDebugLevel() {
    this.WriteFile("{ this is not json");

    Assert.Null(this.Store().Load());

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Debug, entry.Level);
    Assert.IsAssignableFrom<System.Text.Json.JsonException>(entry.Error);
  }

  [Fact]
  public void AFileHoldingJsonNullLoadsAsNoPlace() {
    this.WriteFile("null");

    Assert.Null(this.Store().Load());
    Assert.Empty(this.log.Entries);
  }

  [Fact]
  public void AFileSomebodyElseHoldsOpenLoadsAsNoPlaceAndIsReportedAtDebugLevel() {
    this.WriteFile("""{ "X": 10, "Y": 20, "Width": 1300, "Height": 820, "Maximized": true }""");
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    Assert.Null(this.Store().Load());

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Debug, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  [Fact]
  public void AWriteThatFailsDoesNotThrowAndIsReportedAtDebugLevel() {
    this.WriteFile("""{ "X": 10, "Y": 20, "Width": 1300, "Height": 820, "Maximized": true }""");
    using FileStream held = new FileStream(this.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    this.Store().Save(new WindowPlacement(1, 2, 800, 600, Maximized: false));

    LogEntry entry = Assert.Single(this.log.Entries);
    Assert.Equal(LogLevel.Debug, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  private string FilePath => Path.Combine(this.directory, "window.json");

  private WindowPlacementStore Store() {
    return new WindowPlacementStore(this.directory, this.log);
  }

  private void WriteFile(string text) {
    Directory.CreateDirectory(this.directory);
    File.WriteAllText(this.FilePath, text);
  }
}
