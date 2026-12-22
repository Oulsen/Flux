using System.Runtime.InteropServices;

namespace Flux.Audio;

/// <summary>
/// What Windows can answer about an audio device that will not work right now.
///
/// More than <see cref="COMException"/>, because .NET turns some of Windows' error codes into
/// exceptions of their own. "Access denied", from the microphone privacy setting, arrives as an
/// <see cref="UnauthorizedAccessException"/>, and one that gets past the capture loop ends audio
/// until Flux is started again.
/// </summary>
internal static class AudioDeviceErrors {
  public static bool Covers(Exception error) {
    return error is COMException
      or InvalidOperationException
      or ArgumentException
      or NotSupportedException
      or NotImplementedException
      or UnauthorizedAccessException
      or IOException
      or InvalidCastException;
  }
}
