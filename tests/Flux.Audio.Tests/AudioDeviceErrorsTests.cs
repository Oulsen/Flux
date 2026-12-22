using System.Runtime.InteropServices;
using Xunit;

namespace Flux.Audio.Tests;

/// <summary>
/// Each code goes through .NET's own translation, which is the part that surprises: the same
/// call fails with a different exception type for each of them.
/// </summary>
public sealed class AudioDeviceErrorsTests {
  [Theory]
  [InlineData(unchecked((int)0x80070005), "access denied, by the microphone privacy setting")]
  [InlineData(unchecked((int)0x80070002), "the device's driver is gone")]
  [InlineData(unchecked((int)0x80004002), "the device lacks an interface")]
  [InlineData(unchecked((int)0x80004001), "the driver does not implement the call")]
  [InlineData(unchecked((int)0x8889000A), "another application holds the device")]
  public void CoversWhatWindowsAnswersAboutADevice(int code, string meaning) {
    Exception error = Marshal.GetExceptionForHR(code, new IntPtr(-1))!;

    Assert.True(AudioDeviceErrors.Covers(error), $"{error.GetType().Name}: {meaning}");
  }

  [Fact]
  public void DoesNotHideAMistakeInFlux() {
    Assert.False(AudioDeviceErrors.Covers(new NullReferenceException()));
  }
}
