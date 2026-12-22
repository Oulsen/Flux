# rekordbox analysis files

rekordbox writes what it learns about a track into three analysis (ANLZ) files that
share a name and differ by extension: `ANLZ0000.DAT`, `.EXT` and `.2EX`. A deck's
`anlzPath` chain (see `docs/rekordbox-chains.md`) names the `.DAT`; the others sit
beside it. Flux reads two tags from them: the beatgrid, for where each beat falls in
its bar, and the phrases, for the light engine.

The layout comes from Deep Symmetry's published notes on the format
(djl-analysis.deepsymmetry.org, "Analysis Files"). rkbx_link and rekordcrate are not a
source for it. The notes give byte offsets in hexadecimal; this file gives them in
decimal. Where a library's worth of real files adds something the notes do not say,
that is marked below. Those points are what the reader was tuned to, and they are
the part to recheck when a rekordbox update changes the files.

## The envelope

Everything is big-endian. A file opens with `PMAI`, the header length (28 in every file
seen) and the file length, then a run of sections. Each section opens with a
four-character tag, its header length and its total length. `AnlzFile` finds a section
by walking these, and gives up rather than reads on when a section claims more bytes
than the file has.

| Tag | File | Flux reads it as |
|---|---|---|
| `PPTH` | `.DAT` | `AnlzTrackFile` |
| `PQTZ` | `.DAT` | `AnlzBeatGrid` |
| `PSSI` | `.EXT` | `AnlzPhrases` |
| `PWV5` | `.EXT` | `AnlzColorWaveformReader` |
| `PWV7` | `.2EX` | `AnlzWaveformReader` |

`PSSI` is in the `.EXT`, not the `.2EX`, which holds the 3-band waveforms (`PWV6`,
`PWV7`).

## File name: `PPTH`

Header 16 bytes, the length of the path in bytes at byte 12, then the path as
NUL-terminated UTF-16. In rekordbox 7 it is `?/` followed by the audio file's name, so it
names the file and nothing else. Flux shows that name, without the extension, when it
has no title for a track.

## Beatgrid: `PQTZ`

Header 24 bytes: tag, lengths, two unknown words, then the beat count at byte 20. Each
beat is 8 bytes:

| Bytes | Field |
|---|---|
| 0-1 | beat in bar, 1 to 4 |
| 2-3 | tempo, hundredths of a BPM |
| 4-7 | time at normal speed, milliseconds, **signed** |

Found in the library, not in the notes:

- **The time is signed.** Six tracks have a first beat of `FF FF FF FF`: -1 ms, a beat
  a millisecond before the audio starts. Read unsigned, that beat falls 49.7 days into
  the track.
- **Times can stand still at the end.** Two tracks have grids that run past the end
  of the audio, and their last few beats all sit on the final millisecond. The reader
  keeps them. It refuses only time that runs backwards.
- **Not every track starts on beat 1.** 1,039 of 5,456 grids open on beat 2, 3 or 4.
  This is the fact the rekordbox source exists for, because no other source Flux has
  says where a bar starts.
- An empty grid (73 tracks) is a track rekordbox has not analysed, and reads as no
  grid.

## Phrases: `PSSI`

Header 32 bytes. Entry size at byte 12 (always 24), entry count at 16, mood at 18, the
beat the last phrase ends on at 26. Each phrase is 24 bytes: index at 0 (counting from
1), start beat at 2, kind at 4, flag bytes at 7, 9 and 19, a fill flag at 21 and the
fill's first beat at 22.

The start beat indexes the beatgrid from 1. That is checked, not assumed: counted
from 1, 92% of 88,000 phrases start on beat 1 of a bar. Counted from 0, 2% do.

Labels depend on the mood:

| Kind | Low (3) | Mid (2) | High (1) |
|---|---|---|---|
| 1 | Intro | Intro | Intro 1 / 2 |
| 2 | Verse 1 | Verse 1 | Up 1 / 2 / 3 |
| 3 | Verse 1 | Verse 2 | Down |
| 4 | Verse 1 | Verse 3 | |
| 5 | Verse 2 | Verse 4 | Chorus 1 / 2 |
| 6 | Verse 2 | Verse 5 | Outro 1 / 2 |
| 7 | Verse 2 | Verse 6 | |
| 8 | Bridge | Bridge | |
| 9 | Chorus | Chorus | |
| 10 | Outro | Outro | |

Under the high mood, the number of an intro, chorus or outro is 1 when the flag at
byte 7 is 1 and 2 when it is 0. An up is Up 3 when the flag at byte 9 is 1, Up 2 when
the flag at byte 19 is 1, and Up 1 when both are 0. A kind or flag combination
outside this table makes the tag unreadable rather than guessed at. Across the library
none turned up, so one that does means a rekordbox that has changed what the numbers
mean. Up phrases also carry up to three extra beat numbers at bytes 12-17. Their
meaning is not established, and Flux does not read them.

**The mask.** The notes say rekordbox 6 and later XOR everything from byte 18 onwards
with a 19-byte pattern, each byte of it raised by the entry count. rekordbox's own
library copies are **not** masked: all 5,424 phrase tags in it read plain. The mask is
on what rekordbox exports to USB, which is where a track loaded from a stick has its
analysis. The reader takes both, and decides which it has from the content: a real
tag's phrases are numbered 1, 2, 3, and the mask cannot leave that standing. The
unmasking has been checked only against the notes, not against a real export. The
first USB stick at the desk is the check still owed.

Start beats are as rekordbox wrote them, and they do not always fit the grid. The
reader does not repair that; whether a phrase fits its grid is for the sync source to
decide, and it decides by comparing the phrases' end beat (header byte 26) with the
number of beats in the grid. Across the 5,433 tracks in the library with both on
2026-09-27:

| Phrase end against grid length | Tracks |
|---|---|
| Within one beat past the grid's end, covering 0.85 of it or more | 5,401 |
| About twice the grid's length (1.9 to 2.0) | 11 |
| About half of it or less (0.4 to 0.5) | 21 |

Nothing falls between those. The first group fits: the end can be one past the grid
because it is the beat after the last phrase's final one, and the tail rekordbox leaves
unphrased is at most about 15 per cent of a track. The second is a grid set to half
tempo after the phrases were found, the third the same at double tempo, and in both
every phrase start names the wrong beat. The rekordbox source keeps a track's phrases
when their end is no more than one beat past the grid and at least two thirds of the
way through it, which sits in the empty ground on both sides.

## Colour detail waveform: `PWV5`

What rekordbox draws in its RGB waveform view. Header 24 bytes: entry size at byte 12,
entry count at 16, then a word at 20. Each entry is one big-endian 16-bit word: red in
bits 15-13, green in 12-10, blue in 9-7, height in 6-2, per the notes.

Found in the library, not in the notes:

- **The word at 20 is `00 96 03 05`** in all 5,489 tags: 150 entries a second, as for
  `PWV7`, and a second half that is not explained. The reader refuses any other rate.
- **Bits 1-0 are always 0**, across 12 million entries in 400 tracks surveyed, and every
  field reaches its full range: 0 to 7 for each colour, 0 to 31 for the height. A field
  in the wrong place would leave some range unused or set a low bit, so this is the
  check on the layout. The reader refuses a word with either low bit set.
- **The entry size is always 2**, and the count times 2 fills the tag exactly.
- 19 tracks have an `.EXT` with no `PWV5`, and the page draws their 3-band waveform.

## 3-band detail waveform: `PWV7`

Header 24 bytes: entry size at byte 12, entry count at 16, and at 20 a word the notes
call unknown and say "may always" be `00 96 00 00`. Each entry is three heights, one
byte each, mid, high and low in that order per the notes.

Found in the library, not in the notes:

- **The file is the `.2EX`.** The notes put `PWV7` in the `.EXT` in one place; every
  library file has it in the `.2EX`, beside `PWV6` and `PWVC`, and none in the `.EXT`.
- **The unknown word is the rate.** All 5,480 tags have `00 96 00 00`, and `0x96` is
  150: the entries per second the notes give elsewhere. The reader refuses any other
  value rather than drawing a track at the wrong speed.
- **Heights run 0 to 127** in every band, never higher, so the top bit is unused. The
  reader refuses a height above 127.
- **The entry size is always 3**, and the count times 3 always fills the tag exactly.

Which byte is which band is the notes' word, not a measurement. The check still owed
is the one the page makes possible: the strip drawn beside rekordbox's own waveform
for the same track, where a swapped pair of bands shows as treble where the kicks are.

## A track's length

None of the sections Flux reads states it. The detail waveforms run the whole track at
150 columns a second, so the column count gives it, and that is what the page's time left
is counted from. Compared with the audio itself on 2026-12-22 for two tracks, an MP3
and a FLAC: 201.460 s against 201.456 s, and 217.007 s against 217.006 s. The time left
worked out this way also matched the deck's own on rekordbox's screen, with the tempo
moved as well: both count at the track's normal speed. The beatgrid is
no substitute, since it can stop short of the end or run past it.

## How it was checked

Every analysis file in a rekordbox 7.2.19 library (5,529 tracks) was read with a
throwaway script, then with the reader itself. `AnlzLibraryTests` repeats the second
pass on any machine that has a rekordbox library: every non-empty grid and every
phrase tag has to read, and phrases have to start on beat 1 far more often than
chance. It skips in CI, because the files are somebody's music. The byte-built
fixtures in `AnlzFixture` cover each rule above on their own. Two more passes read the
waveforms the same way: every `PWV5` in an `.EXT` and every `PWV7` in a `.2EX` has to
read, and a `PWV7`'s length at 150 entries a second has to reach the track's last beat.
