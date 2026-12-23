using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Flux.Audio;

/// <summary>
/// A recording <see cref="WaveFile"/> wrote, read a piece at a time.
///
/// Streamed rather than loaded, because a recorded set runs for hours at about eleven
/// megabytes a minute. Deliberately narrow: mono 32-bit float, the only thing
/// <see cref="AudioRecorder"/> produces.
/// </summary>
internal sealed class WaveRecording: IDisposable {
  private const ushort IeeeFloat = 3;
  private const int FormatBytes = 16;

  private readonly FileStream stream;
  private readonly long dataStart;

  private WaveRecording(FileStream stream, int sampleRate, long dataStart, long length) {
    this.stream = stream;
    this.SampleRate = sampleRate;
    this.dataStart = dataStart;
    this.Length = length;
  }

  public int SampleRate { get; }

  /// <summary>The recording's length in samples.</summary>
  public long Length { get; }

  /// <exception cref="InvalidDataException">The file is not a recording Flux wrote.</exception>
  public static WaveRecording Open(string path) {
    FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);

    try {
      return Parse(stream, path);
    } catch {
      stream.Dispose();
      throw;
    }
  }

  /// <summary>Reads from a sample position, and returns how many samples that filled: fewer only at the end.</summary>
  public int Read(long position, Span<float> destination) {
    int count = (int)Math.Clamp(this.Length - position, 0, destination.Length);
    if(count == 0) {
      return 0;
    }

    long offset = this.dataStart + (position * sizeof(float));
    if(this.stream.Position != offset) {
      this.stream.Position = offset;
    }

    this.stream.ReadExactly(MemoryMarshal.AsBytes(destination[..count]));

    return count;
  }

  public void Dispose() {
    this.stream.Dispose();
  }

  // Chunks are walked rather than assumed at fixed offsets: a file that has been through any
  // other tool may well have gained a LIST chunk, and reading the samples from a fixed offset
  // would then return metadata as audio.
  private static WaveRecording Parse(FileStream stream, string path) {
    Span<byte> header = stackalloc byte[12];
    if(stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length
      || !header[..4].SequenceEqual("RIFF"u8)
      || !header[8..].SequenceEqual("WAVE"u8)) {
      throw new InvalidDataException($"{path} is not a WAVE file.");
    }

    int rate = 0;
    long position = header.Length;
    Span<byte> chunk = stackalloc byte[8];

    while(position + chunk.Length <= stream.Length) {
      stream.Position = position;
      stream.ReadExactly(chunk);

      uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
      long body = position + chunk.Length;

      if(chunk[..4].SequenceEqual("fmt "u8)) {
        rate = ReadFormat(stream, size, path);
      } else if(chunk[..4].SequenceEqual("data"u8)) {
        if(rate <= 0) {
          throw new InvalidDataException($"{path} holds samples before it says what rate they are at.");
        }

        // Trusting the file's length over a larger size field, and over one clamped at the
        // format's four gigabytes: the samples are there.
        long available = stream.Length - body;
        long bytes = size == uint.MaxValue ? available : Math.Min(size, available);

        return new WaveRecording(stream, rate, body, bytes / sizeof(float));
      }

      // Chunks are padded to an even length, and the pad byte is not in the size.
      position = body + size + (size & 1);
    }

    throw new InvalidDataException($"{path} has no data chunk.");
  }

  private static int ReadFormat(FileStream stream, uint size, string path) {
    Span<byte> format = stackalloc byte[FormatBytes];

    // Checked so a truncated file fails the way every other malformation does, as a statement
    // about the file.
    if(size < FormatBytes || stream.ReadAtLeast(format, FormatBytes, throwOnEndOfStream: false) < FormatBytes) {
      throw new InvalidDataException($"{path} has a truncated fmt chunk.");
    }

    ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
    ushort channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
    ushort bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);

    if(tag != IeeeFloat || channels != 1 || bits != 32) {
      throw new InvalidDataException(
        $"{path} is {bits}-bit format {tag} on {channels} channel(s). "
          + "Only the mono 32-bit float recordings Flux writes can be replayed.");
    }

    return (int)BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
  }
}
