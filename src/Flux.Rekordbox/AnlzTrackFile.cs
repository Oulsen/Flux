using System.Buffers.Binary;
using System.Text;

namespace Flux.Rekordbox;

/// <summary>
/// The name of the audio file an ANLZ file analyses, from its <c>PPTH</c> section. In
/// rekordbox 7 the section holds <c>?/</c> and the file name, not a path or a title, so
/// this is what a track is called when its title cannot be read from rekordbox - a
/// stand-in, which whoever shows it has to mark as one. The extension is taken off,
/// since what is left is usually the track's own name.
/// </summary>
internal static class AnlzTrackFile {
  private const int LengthField = 12;

  /// <summary>The name from the <c>.DAT</c> file at <paramref name="datPath"/>, or null when it has no readable <c>PPTH</c>.</summary>
  internal static string? Name(string datPath) =>
    AnlzFile.TryReadAllBytes(datPath) is { } file ? Name(file) : null;

  internal static string? Name(ReadOnlySpan<byte> file) {
    if(!AnlzFile.TryFindSection(file, "PPTH"u8, out ReadOnlySpan<byte> section, out int header) || header < LengthField + 4) {
      return null;
    }

    long length = BinaryPrimitives.ReadUInt32BigEndian(section[LengthField..]);
    if(length < 2 || header + length > section.Length) {
      return null;
    }

    string path = Encoding.BigEndianUnicode.GetString(section.Slice(header, (int)length)).TrimEnd('\0');
    string name = Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]);
    return name.Length > 0 ? name : null;
  }
}
