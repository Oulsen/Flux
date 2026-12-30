using Flux.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Flux.Hue.Tests;

public sealed class JsonHueSettingsStoreTests: IDisposable {
  private static readonly Guid Area = Guid.Parse("11111111-1111-1111-1111-111111111111");

  private readonly string _directory = Path.Combine(Path.GetTempPath(), "flux-hue-settings-" + Guid.NewGuid().ToString("n"));

  public void Dispose() {
    if(Directory.Exists(_directory)) {
      Directory.Delete(_directory, recursive: true);
    }
  }

  [Fact]
  public void StartsWithNothingChosen() {
    Assert.Equal(HueSettings.Empty, Store().Load());
  }

  [Fact]
  public void RemembersTheChosenAreaAcrossInstances() {
    Store().Save(new HueSettings(Area));

    Assert.Equal(Area, Store().Load().EntertainmentAreaId);
  }

  [Fact]
  public void ReadsAsChosenNothingAfterTheChoiceIsCleared() {
    Store().Save(new HueSettings(Area));

    Store().Save(HueSettings.Empty);

    Assert.Null(Store().Load().EntertainmentAreaId);
  }

  [Fact]
  public void SurvivesAFileSomebodyEditedByHand() {
    // This one is plain text on purpose, so it will be opened and edited. One
    // forgotten preference is the right price for that; refusing to start is not.
    Directory.CreateDirectory(_directory);
    File.WriteAllText(Path.Combine(_directory, "hue-settings.json"), "{ this is not json");

    Assert.Equal(HueSettings.Empty, Store().Load());
  }

  [Fact]
  public void WritesSomethingAPersonCanRead() {
    // The counterpart to the credential store's test: this file must be readable,
    // because it holds a choice its owner made rather than a secret.
    Store().Save(new HueSettings(Area));

    string written = File.ReadAllText(Path.Combine(_directory, "hue-settings.json"));

    Assert.Contains(Area.ToString(), written, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>
  /// A palette by name and not by number, which is a durability property rather than a
  /// cosmetic one: stored as <c>1</c> it means "whichever palette sits at index one",
  /// so inserting one into the middle of the enum would repaint a choice somebody had
  /// already made, with no compile error and no runtime error to show for it.
  /// </summary>
  [Fact]
  public void WritesAPaletteByNameSoReorderingTheEnumCannotRepaintIt() {
    Store().Save(HueSettings.Empty with { Light = LightSettings.Default with { Palette = LightPalette.Forest } });

    string written = File.ReadAllText(Path.Combine(_directory, "hue-settings.json"));

    Assert.Contains("\"Forest\"", written, StringComparison.Ordinal);
    Assert.Equal(LightPalette.Forest, Store().Load().Light?.Palette);
  }

  /// <summary>
  /// The migration this change needs, which is none: a file written before palettes
  /// were named still loads, because the converter reads numbers as well as names.
  /// Without this, the first launch after the change would silently forget a palette.
  /// </summary>
  [Fact]
  public void StillReadsAPaletteWrittenAsANumberByAnEarlierBuild() {
    Directory.CreateDirectory(_directory);
    File.WriteAllText(
      Path.Combine(_directory, "hue-settings.json"),
      """{ "Light": { "Palette": 5, "ColorChangeBars": 2, "PulseMs": 300, "Brightness": 70, "PulseDepth": 40 } }""");

    LightSettings? light = Store().Load().Light;

    // Five is Ocean's position, and reading it as anything else is the bug this guards.
    Assert.Equal(LightPalette.Ocean, light?.Palette);
    Assert.Equal(70, light?.Brightness);
  }

  /// <summary>
  /// The two settings that did not exist when a file was written come back as their
  /// defaults rather than as zero, which is the difference between a room that looks
  /// the same after an upgrade and one that comes up black.
  /// </summary>
  [Fact]
  public void AFileFromBeforeBrightnessExistedComesBackAtFullBrightnessRatherThanOff() {
    Directory.CreateDirectory(_directory);
    File.WriteAllText(
      Path.Combine(_directory, "hue-settings.json"),
      """{ "Light": { "Palette": "Warm", "ColorChangeBars": 2, "PulseMs": 300 } }""");

    LightSettings? light = Store().Load().Light;

    Assert.Equal(100, light?.Brightness);
    Assert.Equal(85, light?.PulseDepth);
    Assert.True(light?.IsValid());
  }

  /// <summary>
  /// Following phrases is on by default, and a bool that did not exist when the file was
  /// written would read as false - switching it off for everybody who upgrades.
  /// </summary>
  [Fact]
  public void AFileFromBeforePhrasesExistedComesBackFollowingThem() {
    Directory.CreateDirectory(_directory);
    File.WriteAllText(
      Path.Combine(_directory, "hue-settings.json"),
      """{ "Light": { "Palette": "Warm", "ColorChangeBars": 2, "PulseMs": 300, "Strobe": false, "StrobeCycle": 50 } }""");

    Assert.True(Store().Load().Light?.FollowPhrases);
  }

  [Fact]
  public void AMissingFileLoadsAsNothingChosenAndSaysNothing() {
    RecordingLogger<JsonHueSettingsStore> log = new RecordingLogger<JsonHueSettingsStore>();

    Assert.Equal(HueSettings.Empty, Store(log).Load());
    Assert.Empty(log.Entries);
  }

  [Fact]
  public void EverythingTheRecordHoldsComesBackFromANewStore() {
    HueSettings settings = new HueSettings(
      Area,
      LatencyOffsetMs: -80,
      LastBridgeAddress: "192.168.1.40",
      Light: new LightSettings(LightPalette.Neon, ColorChangeBars: 8, PulseMs: 300, Brightness: 70, PulseDepth: 40, ColorCount: 2, ColorLayout: LightColorLayout.Alternating, Strobe: true, StrobeCycle: 30, FollowPhrases: false, Movement: LightMovement.Lively));

    Store().Save(settings);

    Assert.Equal(settings, Store().Load());
  }

  [Fact]
  public void SavingCreatesTheFolderItLivesIn() {
    Assert.False(Directory.Exists(_directory));

    Store().Save(new HueSettings(Area));

    Assert.True(File.Exists(Path.Combine(_directory, "hue-settings.json")));
  }

  [Fact]
  public void AFileInTheShapeTheCurrentBuildWritesLoads() {
    Directory.CreateDirectory(_directory);
    File.WriteAllText(
      Path.Combine(_directory, "hue-settings.json"),
      """
      {
        "EntertainmentAreaId": "11111111-1111-1111-1111-111111111111",
        "LatencyOffsetMs": 120,
        "LastBridgeAddress": "10.0.0.7",
        "Light": { "Palette": "Sunset", "ColorChangeBars": 4, "PulseMs": 240, "Brightness": 100, "PulseDepth": 85, "ColorCount": 3, "ColorLayout": "Random", "Strobe": false, "StrobeCycle": 50, "FollowPhrases": true, "Movement": "Lively" }
      }
      """);

    HueSettings loaded = Store().Load();

    Assert.Equal(Area, loaded.EntertainmentAreaId);
    Assert.Equal(120, loaded.LatencyOffsetMs);
    Assert.Equal("10.0.0.7", loaded.LastBridgeAddress);
    Assert.Equal(new LightSettings(LightPalette.Sunset, 4, 240, ColorCount: 3, ColorLayout: LightColorLayout.Random, Movement: LightMovement.Lively), loaded.Light);
  }

  [Fact]
  public void AFileFromBeforeTheMovementSettingLoadsAsCalm() {
    Directory.CreateDirectory(_directory);
    File.WriteAllText(
      Path.Combine(_directory, "hue-settings.json"),
      """{ "Light": { "Palette": "Sunset", "ColorChangeBars": 8, "PulseMs": 240, "FollowPhrases": true } }""");

    Assert.Equal(new LightSettings(LightPalette.Sunset, 8, 240, Movement: LightMovement.Calm), Store().Load().Light);
  }

  [Fact]
  public void AFileThatIsNotJsonLoadsAsNothingChosenAndIsReportedAsAWarning() {
    RecordingLogger<JsonHueSettingsStore> log = new RecordingLogger<JsonHueSettingsStore>();
    Directory.CreateDirectory(_directory);
    File.WriteAllText(Path.Combine(_directory, "hue-settings.json"), "{ this is not json");

    Assert.Equal(HueSettings.Empty, Store(log).Load());

    LogEntry entry = Assert.Single(log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<System.Text.Json.JsonException>(entry.Error);
  }

  [Fact]
  public void AFileHoldingJsonNullLoadsAsNothingChosen() {
    Directory.CreateDirectory(_directory);
    File.WriteAllText(Path.Combine(_directory, "hue-settings.json"), "null");

    Assert.Equal(HueSettings.Empty, Store().Load());
  }

  [Fact]
  public void AFileSomebodyElseHoldsOpenLoadsAsNothingChosenAndIsReportedAsAWarning() {
    RecordingLogger<JsonHueSettingsStore> log = new RecordingLogger<JsonHueSettingsStore>();
    Store().Save(new HueSettings(Area));
    using FileStream held = new FileStream(Path.Combine(_directory, "hue-settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    Assert.Equal(HueSettings.Empty, Store(log).Load());

    LogEntry entry = Assert.Single(log.Entries);
    Assert.Equal(LogLevel.Warning, entry.Level);
    Assert.IsAssignableFrom<IOException>(entry.Error);
  }

  /// <summary>
  /// The difference from the audio, beat and stage stores, which swallow the same failure.
  /// This one is saved from a deliberate act of setup, so the caller is told.
  /// </summary>
  [Fact]
  public void AWriteThatFailsThrowsToTheCaller() {
    Store().Save(new HueSettings(Area));
    using FileStream held = new FileStream(Path.Combine(_directory, "hue-settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    Assert.Throws<IOException>(() => Store().Save(new HueSettings(null)));
  }

  private JsonHueSettingsStore Store(ILogger<JsonHueSettingsStore>? log = null) {
    return new JsonHueSettingsStore(_directory, log ?? NullLogger<JsonHueSettingsStore>.Instance);
  }
}
