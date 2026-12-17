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

  internal static void Master(FakeProcessMemory memory, byte master) {
    memory.PutPointer(ModuleBase + 0x5F19B48, 0x1998_4000_0000);
    memory.PutPointer(0x1998_4000_0000 + 0x20, 0x1998_5000_0000);
    memory.PutPointer(0x1998_5000_0000, 0x1998_6000_0000);
    memory.PutPointer(0x1998_6000_0000 + 0x280, 0x1998_7000_0000);
    memory.Put(0x1998_7000_0000 + 0x124, [master]);
  }
}
