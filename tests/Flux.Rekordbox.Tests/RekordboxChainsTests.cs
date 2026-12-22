using System.Text;
using Xunit;

namespace Flux.Rekordbox.Tests;

public class RekordboxChainsTests {
  private const long ModuleBase = 0x7FF7_B00B_0000;

  [Fact]
  public void KnowsRekordbox7219AndNothingOlder() {
    // 7.2.19 is where the table starts: the first version whose chains were found and
    // survived a restart. Everything else has to be added, one version at a time.
    Assert.Equal(new Version(7, 2, 19), RekordboxChains.KnownVersions[0]);
    Assert.True(RekordboxChains.TryGet(new Version(7, 2, 19, 0), out RekordboxChains chains));
    Assert.Equal(4, chains.Decks);
  }

  [Theory]
  [InlineData(7, 2, 20, 0)]
  [InlineData(7, 3, 0, 0)]
  [InlineData(7, 2, 18, 0)]
  [InlineData(7, 2, 2, 0)]
  [InlineData(7, 2, 19, 1)]
  public void ReadsNothingFromAVersionItHasNoEntryFor(int major, int minor, int build, int revision) {
    // Newer included. A chain from 7.2.19 walked in 7.2.20 need not break; it can
    // read a believable number from the wrong structure, which is worse than silence.
    Assert.False(RekordboxChains.TryGet(new Version(major, minor, build, revision), out _));
  }

  [Fact]
  public void ReadsEveryDeckAndTheMasterFromTheLayoutFoundIn7219() {
    RekordboxChains chains = Known();
    var memory = new FakeProcessMemory();
    Rekordbox7219.Deck(memory, 0, bpm: 87f, position: 7_276, path: "C:/USBANLZ/a/ANLZ0000.DAT");
    Rekordbox7219.Deck(memory, 1, bpm: 87f, position: 1_146, path: "C:/USBANLZ/b/ANLZ0000.DAT");
    Rekordbox7219.Deck(memory, 2, bpm: 174f, position: 6_791, path: "C:/USBANLZ/c/ANLZ0000.DAT");
    Rekordbox7219.Deck(memory, 3, bpm: 172f, position: 2_249, path: "C:/USBANLZ/d/ANLZ0000.DAT");
    Rekordbox7219.Master(memory, 3);

    RekordboxReading reading = chains.Read(memory, ModuleBase);

    Assert.Equal(new float?[] { 87f, 87f, 174f, 172f }, reading.Decks.Select(d => d.Bpm));
    Assert.Equal(new long?[] { 7_276, 1_146, 6_791, 2_249 }, reading.Decks.Select(d => d.SamplePosition));
    Assert.Equal("C:/USBANLZ/d/ANLZ0000.DAT", reading.Decks[3].AnlzPath);
    Assert.Equal(3, reading.MasterDeck);
  }

  [Fact]
  public void LeavesADeckItCannotReadEmptyRatherThanFailingTheRest() {
    RekordboxChains chains = Known();
    var memory = new FakeProcessMemory();
    Rekordbox7219.Deck(memory, 0, bpm: 174f, position: 1, path: "C:/USBANLZ/a/ANLZ0000.DAT");
    Rekordbox7219.Master(memory, 0);

    RekordboxReading reading = chains.Read(memory, ModuleBase);

    Assert.Equal(174f, reading.Decks[0].Bpm);
    Assert.Null(reading.Decks[1].Bpm);
    Assert.Null(reading.Decks[1].AnlzPath);
    Assert.Equal(0, reading.MasterDeck);
  }

  [Fact]
  public void ReadsTheNamesOfADecksTrackWhereTheEntryHasChainsForThem() {
    var memory = new FakeProcessMemory();
    Rekordbox7219.Deck(memory, 2, bpm: 174f, position: 1, path: "C:/USBANLZ/c/ANLZ0000.DAT");
    Rekordbox7219.Names(memory, 2, "Invented Title"u8.ToArray(), "Nobody \u00e9t Al"u8.ToArray(), "8A"u8.ToArray());

    Assert.Equal(new TrackNames("Invented Title", "Nobody \u00e9t Al", "8A"), Named().ReadNames(memory, ModuleBase, 2));
  }

  [Fact]
  public void KnowsNoNamesInAnEntryWithoutChainsForThem() {
    var memory = new FakeProcessMemory();
    Rekordbox7219.Deck(memory, 0, bpm: 174f, position: 1, path: "C:/USBANLZ/a/ANLZ0000.DAT");
    Rekordbox7219.Names(memory, 0, "Invented Title"u8.ToArray(), "Nobody"u8.ToArray(), "8A"u8.ToArray());
    Assert.True(RekordboxChains.TryGet(Load(Entry("7.2.19")), new Version(7, 2, 19, 0), out RekordboxChains plain));

    Assert.Equal(default, plain.ReadNames(memory, ModuleBase, 0));
  }

  [Theory]
  [InlineData(new byte[] { })]
  [InlineData(new byte[] { 0x20, 0x20 })]
  [InlineData(new byte[] { 0x41, 0x0A, 0x42 })]
  [InlineData(new byte[] { 0x41, 0xC3, 0x28 })]
  public void TakesNothingThatIsNotTextForAName(byte[] garbage) {
    var memory = new FakeProcessMemory();
    Rekordbox7219.Deck(memory, 0, bpm: 174f, position: 1, path: "C:/USBANLZ/a/ANLZ0000.DAT");
    Rekordbox7219.Names(memory, 0, garbage, garbage, garbage);

    Assert.Equal(default, Named().ReadNames(memory, ModuleBase, 0));
  }

  [Fact]
  public void TakesNoNameLongerThanItsBound() {
    var memory = new FakeProcessMemory();
    Rekordbox7219.Deck(memory, 0, bpm: 174f, position: 1, path: "C:/USBANLZ/a/ANLZ0000.DAT");
    byte[] tooLong = Encoding.UTF8.GetBytes(new string('a', 513));
    Rekordbox7219.Names(memory, 0, tooLong, tooLong[..512], "seventeen letters"u8.ToArray());

    TrackNames names = Named().ReadNames(memory, ModuleBase, 0);

    Assert.Null(names.Title);
    Assert.Equal(512, names.Artist!.Length);
    Assert.Null(names.Key);
  }

  [Fact]
  public void RefusesAnOptionalChainThatIsIncomplete() {
    string json = Entry("7.2.19").Replace("\"masterDeck\"", "\"title\":{\"chain\":\"1 2 3\",\"deckStride\":8},\"masterDeck\"", StringComparison.Ordinal);

    InvalidDataException error = Assert.Throws<InvalidDataException>(() => Load(json));
    Assert.Contains("title.deckHop", error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void RefusesAMasterDeckTheVersionDoesNotHave() {
    RekordboxChains chains = Known();
    var memory = new FakeProcessMemory();
    Rekordbox7219.Master(memory, 7);

    Assert.Null(chains.Read(memory, ModuleBase).MasterDeck);
  }

  [Theory]
  [InlineData("""{"versions":[]}""", "no versions")]
  [InlineData("""{"versions":[{"version":"7.2","decks":4}]}""", "three-part")]
  [InlineData("""{"versions":[{"version":"7.2.19.0","decks":4}]}""", "three-part")]
  [InlineData("""{"versions":[{"version":"7.2.19","decks":5}]}""", "decks")]
  [InlineData("""{"versions":[{"version":"7.2.19"}]}""", "decks")]
  public void RefusesATableEntryThatIsNotComplete(string json, string named) {
    InvalidDataException error = Assert.Throws<InvalidDataException>(() => Load(json));
    Assert.Contains(named, error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void RefusesADeckChainWithoutItsHop() {
    // Defaulting the hop to 0 would move the module offset for every deck after the
    // first: each of them would read from another static and look fine.
    string json = Entry("7.2.19").Replace(""","deckHop": 1""", "", StringComparison.Ordinal);

    InvalidDataException error = Assert.Throws<InvalidDataException>(() => Load(json));
    Assert.Contains("deckHop", error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void RefusesAMisspeltField() {
    string json = Entry("7.2.19").Replace("deckStride", "deckStrde", StringComparison.Ordinal);

    Assert.Throws<InvalidDataException>(() => Load(json));
  }

  [Fact]
  public void RefusesTheSameVersionTwice() {
    string twice = Entry("7.2.19").Replace("]}", "," + Entry("7.2.19")[13..], StringComparison.Ordinal);

    InvalidDataException error = Assert.Throws<InvalidDataException>(() => Load(twice));
    Assert.Contains("twice", error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void RefusesAChainThatIsNotHex() {
    string json = Entry("7.2.19").Replace("61A82C0", "61A82CZ", StringComparison.Ordinal);

    InvalidDataException error = Assert.Throws<InvalidDataException>(() => Load(json));
    Assert.Contains("masterDeck", error.Message, StringComparison.Ordinal);
  }

  private static RekordboxChains Known() {
    Assert.True(RekordboxChains.TryGet(new Version(7, 2, 19, 0), out RekordboxChains chains));
    return chains;
  }

  private static RekordboxChains Named() {
    Assert.True(RekordboxChains.TryGet(new Version(7, 2, 19, 0), out RekordboxChains chains));
    return chains;
  }

  private static IReadOnlyDictionary<Version, RekordboxChains> Load(string json) =>
    RekordboxChains.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)));

  private static string Entry(string version) =>
    $$$"""{"versions":[{"version":"{{{version}}}","decks":4,"bpm":{"chain":"5E09790 0 2C0 1A0","deckHop": 1,"deckStride":8},"samplePosition":{"chain":"5E09790 0 2C0 130","deckHop": 1,"deckStride":8},"anlzPath":{"chain":"5F53DA8 8 3F0 0","deckHop": 1,"deckStride":8},"masterDeck":{"chain":"61A82C0 3A0 378 254"}}]}""";
}
