using Xunit;

namespace Flux.Audio.Tests;

public sealed class WaveRecordingTests {
  [Fact]
  public void ReadsAPieceFromAnywhereAndStopsAtTheEnd() {
    using TempRecording file = new TempRecording(100);
    using WaveRecording recording = WaveRecording.Open(file.Path);
    float[] piece = new float[10];

    Assert.Equal(TempRecording.Rate, recording.SampleRate);
    Assert.Equal(100, recording.Length);
    Assert.Equal(10, recording.Read(50, piece));
    Assert.Equal(50, piece[0]);
    Assert.Equal(5, recording.Read(95, piece));
    Assert.Equal(99, piece[4]);
    Assert.Equal(0, recording.Read(100, piece));
  }
}
