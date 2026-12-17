using Xunit;
using static Flux.Rekordbox.Tests.AnlzFixture;

namespace Flux.Rekordbox.Tests;

/// <summary>
/// Every phrase rekordbox can write, read back as the label it shows: the whole table of
/// kind numbers and flag bytes for each of the three moods, the combinations the table
/// does not have included. A number outside it makes the whole tag unreadable, so an
/// unknown entry shows here as no label at all.
/// </summary>
public class AnlzPhraseLabelTests {
  /// <summary>The mid mood: the kind number alone decides, and verses are numbered one to six.</summary>
  [Theory]
  [InlineData(0, null)]
  [InlineData(1, "Intro")]
  [InlineData(2, "Verse 1")]
  [InlineData(3, "Verse 2")]
  [InlineData(4, "Verse 3")]
  [InlineData(5, "Verse 4")]
  [InlineData(6, "Verse 5")]
  [InlineData(7, "Verse 6")]
  [InlineData(8, "Bridge")]
  [InlineData(9, "Chorus")]
  [InlineData(10, "Outro")]
  [InlineData(11, null)]
  [InlineData(12, null)]
  public void LabelsEveryKindOfTheMidMood(int kind, string? label) {
    Assert.Equal(label, LabelOf(PhraseMood.Mid, kind));
  }

  /// <summary>The low mood: three numbers each for the first and the second verse.</summary>
  [Theory]
  [InlineData(0, null)]
  [InlineData(1, "Intro")]
  [InlineData(2, "Verse 1")]
  [InlineData(3, "Verse 1")]
  [InlineData(4, "Verse 1")]
  [InlineData(5, "Verse 2")]
  [InlineData(6, "Verse 2")]
  [InlineData(7, "Verse 2")]
  [InlineData(8, "Bridge")]
  [InlineData(9, "Chorus")]
  [InlineData(10, "Outro")]
  [InlineData(11, null)]
  [InlineData(12, null)]
  public void LabelsEveryKindOfTheLowMood(int kind, string? label) {
    Assert.Equal(label, LabelOf(PhraseMood.Low, kind));
  }

  /// <summary>
  /// The high mood, a row per kind number and a column per flag combination in the order
  /// 000, 001, 010, 011, 100, 101, 110, 111 of the three flag bytes. Intros, choruses and
  /// outros are numbered by the first flag, and an up by the other two.
  /// </summary>
  [Theory]
  [InlineData(0, "-,-,-,-,-,-,-,-")]
  [InlineData(1, "Intro 2,Intro 2,Intro 2,Intro 2,Intro 1,Intro 1,Intro 1,Intro 1")]
  [InlineData(2, "Up 1,Up 2,Up 3,-,Up 1,Up 2,Up 3,-")]
  [InlineData(3, "Down,Down,Down,Down,Down,Down,Down,Down")]
  [InlineData(4, "-,-,-,-,-,-,-,-")]
  [InlineData(5, "Chorus 2,Chorus 2,Chorus 2,Chorus 2,Chorus 1,Chorus 1,Chorus 1,Chorus 1")]
  [InlineData(6, "Outro 2,Outro 2,Outro 2,Outro 2,Outro 1,Outro 1,Outro 1,Outro 1")]
  [InlineData(7, "-,-,-,-,-,-,-,-")]
  [InlineData(8, "-,-,-,-,-,-,-,-")]
  public void LabelsEveryKindOfTheHighMoodUnderEveryFlagCombination(int kind, string expected) {
    string[] labels = [.. Enumerable.Range(0, 8).Select(flags => LabelOf(PhraseMood.High, kind, (byte)((flags >> 2) & 1), (byte)((flags >> 1) & 1), (byte)(flags & 1)) ?? "-")];

    Assert.Equal(expected.Split(','), labels);
  }

  [Theory]
  [InlineData(2, 0, 0)]
  [InlineData(0, 2, 0)]
  [InlineData(0, 0, 2)]
  public void RefusesAFlagOtherThanZeroOrOneInTheHighMood(int k1, int k2, int k3) {
    Assert.Null(LabelOf(PhraseMood.High, kind: 1, (byte)k1, (byte)k2, (byte)k3));
    Assert.Null(LabelOf(PhraseMood.High, kind: 3, (byte)k1, (byte)k2, (byte)k3));
  }

  /// <summary>What the page and the readout show: a number is appended when rekordbox shows one.</summary>
  [Fact]
  public void WritesAPhraseAsItsKindAndItsNumberWhenItHasOne() {
    Assert.Equal("Intro", RekordboxFollower.Label(new AnlzPhrase(1, Beat.PhraseKind.Intro, 0, null)));
    Assert.Equal("Intro 2", RekordboxFollower.Label(new AnlzPhrase(1, Beat.PhraseKind.Intro, 2, null)));
    Assert.Equal("Verse 6", RekordboxFollower.Label(new AnlzPhrase(1, Beat.PhraseKind.Verse, 6, null)));
    Assert.Equal("Bridge", RekordboxFollower.Label(new AnlzPhrase(1, Beat.PhraseKind.Bridge, 0, null)));
    Assert.Equal("Up 3", RekordboxFollower.Label(new AnlzPhrase(1, Beat.PhraseKind.Up, 3, null)));
    Assert.Equal("Down", RekordboxFollower.Label(new AnlzPhrase(1, Beat.PhraseKind.Down, 0, null)));
    Assert.Equal("Chorus 1", RekordboxFollower.Label(new AnlzPhrase(1, Beat.PhraseKind.Chorus, 1, null)));
    Assert.Equal("Outro 2", RekordboxFollower.Label(new AnlzPhrase(1, Beat.PhraseKind.Outro, 2, null)));
  }

  /// <summary>
  /// The label of a one-phrase tag in the given mood, or null when the tag is refused.
  /// Read from a plain tag and from a masked one, which must agree.
  /// </summary>
  private static string? LabelOf(PhraseMood mood, int kind, byte k1 = 0, byte k2 = 0, byte k3 = 0) {
    RawPhrase raw = new RawPhrase(1, kind, k1, k2, k3);
    AnlzPhraseList? plain = AnlzPhrases.Read(Phrases((int)mood, 10, raw));
    AnlzPhraseList? masked = AnlzPhrases.Read(MaskedPhrases((int)mood, 10, raw));

    Assert.Equal(plain?.Phrases, masked?.Phrases);

    return plain is null ? null : RekordboxFollower.Label(plain.Phrases[0]);
  }
}
