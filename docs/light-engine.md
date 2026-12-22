# Light engine

The longer arguments behind the light engine in `src/Flux.Hue`. The code carries each
number's origin (carried across from the scene, or Flux's own and reasoned about); this
file holds the reasoning that is too long for a comment. `CLAUDE.md` says which numbers
are which and why that matters.

## How the engine is divided

`LightEngine` owns the frame: the beat queue, the order things are decided in and the two
locks (`gate` for what the beat handlers write, `renderGate` for the whole of a render).
The looks are parts it calls, each declaring its own constants:

| Part | What it decides |
|---|---|
| `HuePicker` | The palette draw, the slide toward a new hue, the colour groups. The scene's numbers: separation, attempts, transition rate. |
| `BeatPulse` and `Envelope` | The pulse's height and shape, its gates, which lights it reaches, the shimmer between beats. |
| `StrobeFlash` | When the strobe is white, and what white is. |
| `Sparkles` | What a hi-hat looks like in the room. |
| `BreakFollow` | What the room does once the kick has gone: the follow, the wave, the lift smoothing. |
| `ColorChanges` | Which beats change the colour. |
| `BeatTiming` | Where the last beat landed, for the strobe and the wave. |
| `BandDynamics` | Turns the band levels into the comparable measures every part reads. |

Parts are mutated on the frame path only, under `renderGate`, and allocate nothing per
frame.

## Which beats change the colour

The scene's rule in the scene's unit: the downbeat of every n-th bar, with zero bars
meaning every beat. What differs is how the position is worked out. The bar number is
the grid's, counted from the anchor. An anchor means "this is bar one" and it has to mean
that for everything the bar count drives: an engine that kept an anchor of its own and
inferred a new one whenever a downbeat arrived out of phase caught a press one beat off
the old phase and missed the commoner one, a press on a downbeat that was already one but
sat in the second, third or fourth bar of the cycle.

Within a phrase the count runs from the phrase start, and the start itself always changes
the colour. The anchor says where bar one is, which puts the changes on downbeats, but not
which downbeat the count should run from: rekordbox sets it at the downbeat nearest the
playhead on every load, master change and jump, which is rarely one where a phrase
begins, so every change would land a bar or three off the track's structure until the
next anchor. Restarting at the phrase keeps the rhythm somebody chose in bars and puts it
back on the music. The count is taken in time from the phrase's own moment, because the
phrase is rekordbox's while the beats may be Link's, and in whole beats and bars, which a
timeline a few milliseconds from rekordbox's cannot move. A phrase starting off the
downbeat - about one in twelve does - still takes its colour on its first beat, and the
bar it starts in counts as its bar zero. Counting downbeats rather than rounding beats to
bars is what keeps that regular: rounded, a start two beats before a downbeat sat halfway
between bars, and rounding halves to even counted 0, 2, 2, 4, 4 and changed the colour
twice in a row.

## The two gates and the dimmer

`Envelope.Loudness` (is anything playing) and `Envelope.Strength` (was the kick there on
this beat) both answer one question - should this beat count - from two directions.
Multiplying them charges the pulse twice for one doubt: each was defensible alone and
together they were a chain of dimmers, so sixty frames off the live socket on 2026-09-11
never reached half the brightness the settings allowed on a room whose ceiling was a full
hundred per cent. The smaller of the two keeps both behaviours whole.

`Envelope.Size` is a dimmer applied after the gates: how much a beat that counts is
worth. It is meant to bite in ordinary playing, on beat two of four or under a quieter
passage, where a smaller pulse is the point rather than a side effect.

Loudness is applied continuously rather than captured at the beat. Capturing it makes a
loud beat stay loud through its whole decay and is the more musical of the two, but a
track that stops mid-pulse would then finish the pulse at the volume of the track that
has stopped. The two differ only in the couple of hundred milliseconds after a beat, and
are worth revisiting by ear.

## The strength ratchet

The kick's strength is read when a beat is consumed and then only ever raised while the
pulse is alive. The frame that consumes a beat runs ahead of the audio - the latency
offset shifts it early on purpose, and capture adds its own lag - so the kick the beat
announces has usually not reached the analyzer yet, and a strength read at that one
moment is a reading of the gap before the kick. That gated ordinary beats to a fraction of
their height, differently on every beat, which no slider could correct. Letting the hit
count when it lands fixes that without touching the breakdown behaviour: in a break no
hit ever arrives, so there is nothing to ratchet. The bound is the pulse's own remaining
life, because the decay already prices lateness.

## What sizes a beat's pulse

Two measures failed before the kick presence in decibels (`BandDynamics`). The first
asked how far the kick stood out from its own last second, which reads a fifth in a drop,
where the bassline fills the band and the kicks barely stand out. The patch for that let
the room's running-hot energy vouch for the beat, which then pulsed a vocal and strings
build at full on every beat, because a build is running hot by definition. What separates
the passages is simpler than either: whether the kick band is at the level this
track's kick plays at. As a fraction of the band's energy that cannot tell a bassline
twenty decibels under the kick from a kick, so it is measured in decibels, where the drops
of both recordings sit two to six under their loudest kick, a break stretch fourteen to
twenty, and the 2026-09-30 build twenty-two to twenty-five. The light kick under that
build sits twenty-five under and gets no pulse: that passage is carried by the shimmer.
The numbers are Flux's own, reasoned from those two recordings, and the first pair to
move if a break still pulses or a drop's kick reads short.

## The beat's accents

Every beat taking the room from its resting level to the top, twice a second for the
length of a track, reads as a machine keeping time: replaying the 2026-09-08 session
showed nine tenths of a full pulse on nearly every beat. Music is heard as strong and weak
beats, so the downbeat keeps the whole pulse, the middle of the bar gets 0.6 and the rest
0.35. The same reasoning moves the pulse through the room: with four to the bar, beat two
reaches the inner third of the lights, three the middle, four the outer, so over a bar the
pulse travels from the middle to the edges and the next downbeat gathers it again. Both
are Flux's own and reasoned rather than listened to.
