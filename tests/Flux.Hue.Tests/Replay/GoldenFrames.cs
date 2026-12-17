using System.Runtime.CompilerServices;
using Xunit;

namespace Flux.Hue.Tests.Replay;

/// <summary>
/// Frames the engine is held to, kept as text files beside the tests.
///
/// A golden file is the engine's answer to a scenario the day it was recorded, and the
/// check is exact on every digit it holds. It is for proving that a change which should
/// not alter what the room does did not: when the frames differ, the test fails and says
/// where, and it never rewrites the file itself. When a change is meant to alter the
/// look, set <c>FLUX_UPDATE_GOLDEN=1</c> and run the golden tests: they then write the
/// files into the source tree instead of comparing, so the new frames appear in the diff
/// of the change that caused them and get reviewed there.
/// </summary>
internal static class GoldenFrames {
  /// <summary>Set to 1 to write the files instead of comparing against them.</summary>
  internal const string UpdateVariable = "FLUX_UPDATE_GOLDEN";

  private const string Folder = "Golden";

  /// <summary>Where the golden files live in the source tree, which the compiler knows from where this file is.</summary>
  private static string SourceFolder([CallerFilePath] string here = "") {
    return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", Folder));
  }

  /// <summary>Compares <paramref name="frames"/> with the file called <paramref name="name"/>, or writes it when asked to.</summary>
  /// <param name="name">The file's name without its extension.</param>
  /// <param name="header">One line saying what the columns are, stored as the file's first line.</param>
  /// <param name="frames">What the engine answered, one line a frame.</param>
  internal static void Check(string name, string header, IReadOnlyList<string> frames) {
    string[] actual = [$"# {header}", .. frames];

    if(Environment.GetEnvironmentVariable(UpdateVariable) == "1") {
      string directory = SourceFolder();
      Directory.CreateDirectory(directory);
      File.WriteAllLines(Path.Combine(directory, name + ".txt"), actual);

      return;
    }

    string path = Path.Combine(AppContext.BaseDirectory, Folder, name + ".txt");
    if(!File.Exists(path)) {
      Assert.Fail($"The golden frames for '{name}' are missing. Run the golden tests once with {UpdateVariable}=1 to record them, and read the result before committing it.");
    }

    string[] expected = File.ReadAllLines(path);
    int common = Math.Min(expected.Length, actual.Length);
    int different = 0;
    int first = -1;

    for(int line = 0; line < common; line++) {
      if(expected[line] != actual[line]) {
        different++;
        if(first < 0) {
          first = line;
        }
      }
    }

    if(different == 0 && expected.Length == actual.Length) {
      return;
    }

    string where = first >= 0
      ? $" The first difference is on line {first + 1}:{Environment.NewLine}  expected {expected[first]}{Environment.NewLine}  actual   {actual[first]}"
      : "";

    Assert.Fail($"'{name}' differs from its golden frames: {different} line(s) differ and the engine produced {actual.Length} line(s) against {expected.Length} recorded.{where}");
  }
}
