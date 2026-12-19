using Flux.Beat;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Flux.App;

/// <summary>
/// Where the window was, so it opens there again.
///
/// The bounds are the restored ones, in screen pixels, even when the window was
/// maximized or fullscreen: un-maximizing should give back the size somebody chose,
/// not the size of the screen. <see cref="Maximized"/> rides on top.
/// </summary>
internal sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized) {
  /// <summary>
  /// The smallest size worth restoring, and how much of the title bar has to be on a
  /// screen to count. The failure they guard against is a window restored onto a
  /// monitor that has since been unplugged, off every screen and out of reach.
  /// </summary>
  private const int MinWidth = 320;

  /// <inheritdoc cref="MinWidth"/>
  private const int MinHeight = 240;

  /// <inheritdoc cref="MinWidth"/>
  private const int TitleBarHeight = 40;

  /// <inheritdoc cref="MinWidth"/>
  private const int GripWidth = 120;

  /// <inheritdoc cref="MinWidth"/>
  private const int GripHeight = 20;

  /// <summary>The bounds as a rectangle.</summary>
  internal Rectangle Bounds => new Rectangle(this.X, this.Y, this.Width, this.Height);

  /// <summary>
  /// Whether this can be restored onto these screens: a sane size, and enough of the
  /// title bar on one of them that the window can be grabbed and dragged by hand.
  /// </summary>
  internal bool IsUsableOn(IEnumerable<Rectangle> workingAreas) {
    ArgumentNullException.ThrowIfNull(workingAreas);

    if(this.Width < MinWidth || this.Height < MinHeight) {
      return false;
    }

    Rectangle titleBar = new Rectangle(this.X, this.Y, this.Width, TitleBarHeight);

    return workingAreas.Any(area => {
      Rectangle visible = Rectangle.Intersect(area, titleBar);
      return visible.Width >= GripWidth && visible.Height >= GripHeight;
    });
  }
}

/// <summary>
/// The placement's file, beside the log rather than beside the settings: which
/// monitor the window was on is a fact about this machine and nobody's preference.
///
/// Failures are swallowed both ways, as the other stores do. A placement that cannot
/// be read opens the window centred, and one that cannot be written is forgotten -
/// neither is worth a message to anybody, so both are reported at debug level.
/// </summary>
internal sealed class WindowPlacementStore {
  private readonly JsonSettingsStore<WindowPlacement?> file;

  internal WindowPlacementStore(string directory, ILogger log) {
    ArgumentException.ThrowIfNullOrWhiteSpace(directory);

    this.file = new JsonSettingsStore<WindowPlacement?>(
      Path.Combine(directory, "window.json"), new JsonSerializerOptions(), log, "window placement", WriteFailure.Log, LogLevel.Debug);
  }

  internal WindowPlacement? Load() {
    return this.file.Load(null);
  }

  internal void Save(WindowPlacement placement) {
    this.file.Save(placement);
  }
}
