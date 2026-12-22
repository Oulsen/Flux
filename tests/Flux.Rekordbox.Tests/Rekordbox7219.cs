using System.Text;

namespace Flux.Rekordbox.Tests;

/// <summary>Memory laid out the way rekordbox 7.2.19 lays it out, per <c>chains.json</c>.</summary>
internal static class Rekordbox7219 {
  /// <summary>Where the module sits in the memory the helpers lay out.</summary>
  internal const long ModuleBase = 0x7FF7_B00B_0000;

  private const long DeckArray = 0x1998_DE6A_A810;
  private const long AnlzArray = 0x1998_0010_0000;

  internal static void Deck(FakeProcessMemory memory, int deck, float bpm, long position, string path) {
    long deckObject = 0x1998_2000_0000 + (deck * 0x10000);
    long sub = deckObject + 0x8000;
    long anlzObject = 0x1998_3000_0000 + (deck * 0x10000);
    long text = anlzObject + 0x8000;

    memory.PutPointer(ModuleBase + 0x5E09790, DeckArray);
    memory.PutPointer(DeckArray + (deck * 8), deckObject);
    memory.PutPointer(deckObject + 0x2C0, sub);
    memory.PutSingle(sub + 0x1A0, bpm);
    memory.PutInt64(sub + 0x130, position);

    memory.PutPointer(ModuleBase + 0x5F53DA8, AnlzArray);
    memory.PutPointer(AnlzArray + 8 + (deck * 8), anlzObject);
    memory.PutPointer(anlzObject + 0x3F0, text);
    byte[] page = new byte[0x1000];
    Encoding.UTF8.GetBytes(path).CopyTo(page, 0);
    memory.Put(text, page);
  }

  /// <summary>
  /// The entry for 7.2.19 without chains for the names, as a version has it whose names
  /// nobody has found yet.
  /// </summary>
  internal static IReadOnlyDictionary<Version, RekordboxChains> TableWithoutNames() {
    const string json = """
      {"versions":[{"version":"7.2.19","decks":4,
        "bpm":{"chain":"5E09790 0 2C0 1A0","deckHop":1,"deckStride":8},
        "samplePosition":{"chain":"5E09790 0 2C0 130","deckHop":1,"deckStride":8},
        "anlzPath":{"chain":"5F53DA8 8 3F0 0","deckHop":1,"deckStride":8},
        "masterDeck":{"chain":"5F19B48 20 0 280 124"}}]}
      """;
    return RekordboxChains.Load(new MemoryStream(Encoding.UTF8.GetBytes(json)));
  }

  /// <summary>The names of the track on a deck, as raw bytes.</summary>
  internal static void Names(FakeProcessMemory memory, int deck, byte[]? title, byte[]? artist, byte[]? key) {
    long anlzObject = 0x1998_3000_0000 + (deck * 0x10000);
    byte[]?[] names = [title, artist, key];
    int[] fields = [0x20, 0xD0, 0x210];
    for(int i = 0; i < names.Length; i++) {
      if(names[i] is { } name) {
        long text = 0x1998_8000_0000 + (deck * 0x10000) + (i * 0x2000);
        byte[] page = new byte[0x1000];
        name.CopyTo(page, 0);
        memory.PutPointer(anlzObject + fields[i], text);
        memory.Put(text, page);
      }
    }
  }

  internal static void Master(FakeProcessMemory memory, byte master) {
    memory.PutPointer(ModuleBase + 0x5F19B48, 0x1998_4000_0000);
    memory.PutPointer(0x1998_4000_0000 + 0x20, 0x1998_5000_0000);
    memory.PutPointer(0x1998_5000_0000, 0x1998_6000_0000);
    memory.PutPointer(0x1998_6000_0000 + 0x280, 0x1998_7000_0000);
    memory.Put(0x1998_7000_0000 + 0x124, [master]);
  }
}
