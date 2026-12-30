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
| `HeardKicks` | The pulse of a kick heard while no beat grid is running. |
| `RoomMovement` | The chases and sweeps across the room in a full part. |
| `StrobeFlash` | When the strobe is white, and what white is. |
| `Sparkles` | What a hi-hat looks like in the room. |
| `SnareBeats` | Which beats the snare is expected on. |
| `SnareAccents` | Which lights have the snare, and what they do on the beats between. |
| `PassageLevel` | How bright a passage is against the rest of the track, and how many lights play it. |
| `BreakFollow` | What the room does once the kick has gone: the follow, the wave, the lift smoothing. |
| `ColorChanges` | Which beats change the colour. |
| `SectionColors` | The colour changes that go by what is heard, where there are no phrases. |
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

**Without phrases the sections heard do the same work**, through `SectionColors`:

| Heard | Colour |
|---|---|
| A breakdown starts | A new one on the next downbeat, unless the last is less than two bars old. Then it holds, for sixteen bars at most |
| The kick is back after at least four seconds | A new one on the next beat, unless the last is less than four beats old |
| Anything else | Every n bars, counted from the last change |

The return does not wait for the downbeat, on purpose. It is heard up to a second or two
into the first bar and the room opens at that moment, so a colour on the next downbeat would
come after what it belongs to. With the audio source nobody has said where the bar starts
either, unless it was tapped in. A breakdown is known some seconds late in any case, so
there the bar is worth waiting for.

The four seconds keep the detector's second thoughts out: around a real return it often goes
back and forth for a few seconds, and a fill reads as a breakdown of a second or two. A kick
that was back before in the same breakdown needs one second, for a roll and a short stop
ahead of the drop. The four beats are for the beat detector, which moves the bar to a drop it
hears: that takes a colour as any anchor does, a moment before the kick counts as back. Over
eight recordings the new colour came 0.2 seconds on average after the kick was heard to be
back, and within half a second of it at all 38 returns; the bar count alone had one there by
coincidence at 2. The number of changes went down slightly, from 10.9 to 10.0 a minute in a mix at 175 BPM.

A new part without a breakdown before it is not heard, and is left to the bar count.
`FollowPhrases` switches this off along with the phrases: both are the colour following the
track, and off means the bar count and nothing else.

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

**Level is only half of it.** A held bass as loud as the kick passes the level test, so the
low end also has to move like a kick. The first measure is how far the sub band, 40 to
100 Hz, swings within six tenths of a second: none under 10 decibels, whole from 16. On
masters whose bass fills every gap between kicks the sub band hardly swings while the kick
plays on, and about a third of the beats in the full parts of a recorded mix pulsed under
half. So the kick band's own attack counts too: the largest rise within a tenth of a
second over the same six tenths, none under 4 decibels up the band scale and whole from 6.
The larger of the two is taken. In the full parts of that mix the weak beats went from
about a third to one in seven, the recorded breaks that keep their bass pulsed as before,
and the live takes hardly changed. Flux's own, measured on one mix and a few takes, and
judged in the room on two passages of that mix and one break that keeps its bass.

Any sharp rise between 50 and 200 Hz counts, so a break with a plucked or slapped bass, a
tom, or a low piano or synth stab would pulse, with no thump under it. Asking for the sub
band to rise too did not separate them on the recordings: hits inside breaks mostly lift
the sub band further than kicks over a held bass do.

## The beat's accents

Every beat taking the room from its resting level to the top, twice a second for the
length of a track, reads as a machine keeping time: replaying the 2026-09-08 session
showed nine tenths of a full pulse on nearly every beat. Music is heard as strong and weak
beats, so the downbeat keeps the whole pulse, the middle of the bar gets 0.6 and the rest
0.35. The same reasoning moves the pulse through the room: with four to the bar, beat two
reaches the inner third of the lights, three the middle, four the outer, so over a bar the
pulse travels from the middle to the edges and the next downbeat gathers it again. Both
are Flux's own and reasoned rather than listened to.

## Movement across the room

The pulse's travel over the bar and the break wave both go by a light's distance from the
centre and repeat every bar, so after a minute the eye stops seeing them. `RoomMovement` adds
chases and sweeps that go by where the lights stand, and changes between them.

**What moves.** The downbeat still reaches every light. On the beats after it, the lights the
movement is on keep their cut of the pulse and the others keep part of theirs, with a faint
glow where the movement is, so the place can be followed after the pulse has faded. The
pulse's timing, height and fade are untouched, and so are the colours. No light goes under the
resting level.

- **Chase:** the beats after the downbeat jump from one group of lights to the next. With
  four to the bar that is three groups; with fewer places than that, the chase goes through
  them again.
- **Sweep:** a soft spot glides from one side to the other, at the first place on beat two and
  at the last on the last beat.

Either goes in either direction along a line through the room: left to right, back to front,
floor to ceiling, or one of the two diagonals of the floor plan. A light's place on a line is
its order along it, with lights within 0.15 of each other sharing one, on a room about 2 wide.
The order rather than the coordinate, because the coordinates are where somebody dragged a
bulb in the Hue app, and by order every step has a light to land on. A line the room reaches
less than 0.3 along is left out, as is one that orders the lights as another does. A room with
no line left, a single lamp among them, has no movement and pulses as it would without this.

**How busy it is** is the `Movement` setting, and calm is the default: seen in a room for the
first time, in a mix at 175 BPM, the changing was right and everything together was too busy.
The downbeat, breakdowns and drops are the same in all three, and so is the kick in the lights
that do not have the snare.

| | Off | Calm | Lively |
|---|---|---|---|
| Movements | none, the pulse travels from the centre | sweep | chase and sweep |
| What the other lights keep of their cut | - | 0.6 | 0.2 |
| Glow, of a full pulse | - | 0.15 | 0.25 |
| Bars to cross the room from 140 BPM | - | 2 | chase 2, sweep 1 |
| Hi-hat sparkles | every hat | at most two a second, one beside a snare | every hat |
| The snare's lights on the snare, of a full pulse | - | 0.85 | 1 |
| What they keep of the beats between | - | 0.5 | 0.2 |

Under 140 BPM every movement crosses the room in one bar. At 175 a beat lasts a third of a
second, and a chase that jumps on each of them is too fast to follow.

Off is not the calmest of the three, because it sparkles on every hat. Measured offline on
five lights, in a full part of the mix at 175 BPM and in a track at 122, one light flicking up
by itself, in times a second:

| | Off | Calm | Lively |
|---|---|---|---|
| Mix at 175 BPM | 4.3 | 1.7 | 4.2 |
| Track at 122 BPM | 3.3 | 1.9 | 3.4 |

**When it changes.** On a downbeat, to another one than is playing: with the colour change, on
coming back into a full part, and after eight bars at the latest, but never within two bars of
the last change. The pick follows the engine's seed, like the sparkle's.

**Where it plays.** In a full part, as strongly as the track is in one, taking over from the
pulse's travel over the bar. Breakdowns, buildups, heard kicks without a grid and the strobe
are as they are without it. With no audio every beat pulses whole, so it plays
throughout, unless rekordbox's phrases say "Down" or "Up". With two beats or fewer to the bar
there is nothing to move through.

**The stage** draws the engine's own frames, so it shows the brightness each light is given.
It lays the lights out by their distance from the centre and not by where they stand, so with
a real room a movement's direction cannot be read from it. The stand-in lights stand in a row
in the order the stage draws them, so there it can.

Every number here is Flux's own and reasoned. In the room, chases and sweeps at one bar in fast
music with every sparkle were too busy, and calm and lively as they are now were found fine.

## The snare's lights

Everything above is driven by the kick, so a track with a hard backbeat looked like one
without. An accent on top of the kick in every light would only be more light, and the room
was found too busy once already. So the snare gets lights that give something up for it: in a
full part one light in three keeps less of the beats between and takes a whole pulse on the
snare's, which reads as a second voice. The downbeat still reaches every light.

**The snare is expected and not answered.** A hit is known a few hundredths of a second after
it sounded, late next to lights that land on the grid, and a stab or a voice in the same band
looks the same. A backbeat, though, stays on every other beat for minutes. `SnareBeats` holds
the loudness of the last sixteen beats at 1.5 to 4 kHz, in the first fifth of each, and
compares the even ones with the odd. From 3 decibels apart the louder side is the snare's, until
they are within 1.5. With less than that, or a snare on every beat, nothing changes in the
room. It keeps its own count of the beats, since moving the downbeat does not move the snare,
and starts again on another grid, a tempo that jumps by more than a tenth, or another source.

Measured on six recordings: a steady answer in 70% of the full parts of a mix at 175 BPM and in
81 to 94% of those of four tracks at 122 to 125, and the beat it named was the louder one 89%
and 91 to 98% of the time. A track at 174 BPM has an answer a quarter of the time. Rendering
the lights a quarter of a second early makes no difference. `docs/audio-constants.md` has the
band.

**Who has it.** Lights are ranked from left to right and every third one has the turn, so they
are spread over the room, and every four bars it goes to the next. A snare on every other beat
is at most twice a bar, so a roll or a fill can never make the room flicker. Under three lights
there is none of it: with two, half the room would skip the kick.

**The hats make room.** A calm room sparkles at most once a second while the snare has its
lights, and no room sparkles while a breakdown holds it back: under nine tenths of the ceiling,
so near the top of a buildup the hats are back. In a calm room of five, over five recorded
passages, one light rising by itself went from 0.5 to 1.3 times a second down to 0.4 to 0.9.

All of it is Flux's own. What is not measured above is reasoned, and was seen in a room once and
found fine.

## Without a beat grid

A pulse begins on a beat the grid delivers, and on the audio source there is no grid until
the tempo is found: a few seconds in most recordings, and up to half a minute. The same gap
follows a jump and a tempo that is lost. `HeardKicks` fills it with the kicks themselves.

**The grid always wins.** It knows a beat before it sounds, where a heard kick is late by the
capture and the analysis, and it knows the bar. So a kick is answered only once the next beat
is a quarter late, which is when the scheduler gives it up too. A heard kick reaches every
light at 0.6 of a full pulse, near what the beats of a bar get on average, since nothing says
which beat it is. It keeps a pulse of its own, so one that is still fading when the first beat
lands fades on under it rather than being cut off.

**What counts as a kick** is a rise within a tenth of a second, of 5 decibels in the kick band
or 14 in the sub band, near this track's own kick level. Measured offline with the analyzer's
transform, in hits a minute:

| Passage | Kick band alone | Sub band alone | Either |
|---|---|---|---|
| Full part of a mix at 175 BPM, bass between the kicks | 82 | 10 | 86 |
| Drop of a take at 174 BPM | 4 | 101 | 101 |
| Breakdown of the mix | 2 | 0 | 2 |
| Breakdown of the take | 9 | 8 | 9 |

Two hits are at least 0.28 s apart, unless the second is clearly the stronger: 2 decibels, from
0.15 s after the first. From about 107 BPM an eighth note is shorter than 0.28 s, so a bass note
on the off-beat would otherwise swallow the kick after it. In a made-up house track at 128 BPM
with a loud bass, 24 of 38 kicks were answered without this and all of them with it, and no
count in the table changes.

Lowering the two to 4 and 10 more than doubled the hits in the second breakdown and let bass
notes in the full parts count. Any other sharp low hit counts as well, as it does for the kick
presence above. That costs little here: it lasts until there is a tempo.

With silence, or no audio, and no beat yet, the lights stay full, which says that the stream
is open. With music playing they start from their resting level instead. Music that stops before
there was a beat leaves them there for four seconds, since a track can have a gap in it, and
then they come back to full over a second.

## Quiet and loud

The gates decide whether a beat counts and the section look holds a breakdown back, but the
passages between those two looked alike. In recordings run through the engine at a pulse depth
of 80, a passage 6 to 12 decibels under the track's loudest, with no kick, was at 0.38 of full on
average against 0.42 for one that was as loud as the track, and every light took part in both.

`PassageLevel` measures the loudest of the three bands in decibels under the loudest the track
has been, and does two things with it, whole within 1 decibel and as far as they go from 9:

- **Brightness.** The room is scaled to 0.65 at the quietest, both ends of its range. Lowering
  only the ceiling would leave a shallow pulse nothing to show itself in. With the pulse off or
  its depth at 0 this is left out, since somebody asked for a steady colour.
- **How many lights play.** From all of them down to a third, two at least. The others hold a glow
  of 0.12 of a full pulse, or 0.35 of what they would follow where that is more, so the wave
  through a break still passes the whole room. The ones that play are spread evenly over the
  row from left to right, and others take over with a new colour on a downbeat, every four bars
  at most: with a colour on every beat they would otherwise run round the room.

| Decibels under the loudest, no kick, mix at 175 BPM | Average before | Average now |
|---|---|---|
| 0 to 2 | 0.43 | 0.42 |
| 4 to 6 | 0.40 | 0.38 |
| 6 to 9 | 0.39 | 0.35 |
| 9 to 12 | 0.38 | 0.27 |
| 12 and more | 0.30 | 0.21 |

Five house takes moved the same way. Full parts are as they were, 0.51 and 0.50 on average, and
a kick is hardly ever in a passage more than 4 decibels under.

**Up at once, down slowly.** The level takes a louder moment immediately, and the room and every
light ease to it together with a time constant of a twentieth of a second, so the first beat back
is seen in all of them before its peak is over. A hit on one of rekordbox's phrases is known
ahead and opens the room at that moment. Down it goes 3 decibels a second. A time constant was
tried first and sagged between the kicks of a track that has little else, because it falls
faster the deeper the gap is.

**It goes by the track.** The reference takes over a louder level once it has held for four
seconds, and then the least it was in that time; until the first one has, the room is whole.
Taking the loudest moment there was let one bang make everything after it quiet for over a
minute. It falls a tenth of a decibel a second, as the kick's does, so a break stays quiet for
its length and a quieter track after a loud one has the whole room back within about a minute.
The cost is at the start: with nothing louder heard yet, a quiet intro gets the whole room. A
stop inside a track holds the level, and after four seconds without music, or with another
source, the track is forgotten.

All of it is Flux's own, reasoned from those recordings, and was seen in a room once and found good,
at limits of 3 and 12 decibels under the loudest moment. The ones here give the same brightness
to within 0.04.

## Hearing sections

`SectionDetector` says from the audio whether a track is in a breakdown, how far it has built
up and when its kick is back; `SectionLook` turns that, or rekordbox's phrases, into what the
room does. The detector is apart from `BandDynamics` because that class forgets its loudest
all the time, which is right for sizing a pulse and wrong for judging a breakdown: a long one
would become the new normal.

**What the room does.**

| Part | What changes | Number | A step softer / harder |
|---|---|---|---|
| Breakdown | The ceiling eases down over about four seconds. The resting level stays, and the break follow and wave move under it | ceiling 55% | 70% / 45% |
| Buildup | Ceiling comes back and a lift grows under a wave that goes from once a bar to twice and then every beat, changing speed only where a bar starts. That wave runs from the centre out whichever way the travelling pulse goes, so it never jumps at a colour change. It fades in about a second if the buildup stops | strength 0.85 | 0.6 / 1.0 |
| Kick returns | The room is let go in a tenth of a second | - | - |
| Full part | Beats after the first, a light's own band and the lights the travelling pulse does not reach move toward the downbeat. The downbeat stays the strongest | half way | a third / two thirds |

Nothing is flashed on a drop heard from the audio. It is known one to two seconds late, so a
flash would land inside the first bar. Letting the room go on the first beats of the kick
needs no drop.

**With phrases** the parts are known ahead: "Down" is held back, an "Up", or several in a
row, leading into a "Chorus" builds so that it ends on the chorus, and that downbeat lifts the
whole room. An "Up" after a "Down" that leads anywhere else is left to the audio. They
win over the audio wherever a track's map has a "Down" or an "Up", which only rekordbox's
high mood has. Verses and bridges say nothing about loudness, so a map without the two is left
to the audio. `FollowPhrases` is about colours and does not turn this off. None of the phrase
behaviour has been tried against a real rekordbox library.

**Why the low end's level and not the kick's shape.** The punch measure above asks whether
the sub band swings like a kick. On masters whose bass fills every gap between kicks it
does not swing in full passages either. Whether the sub band is at the level it was playing
at held across both, and as a difference in raw decibels it gave nearly the same answers
with the same audio 10 and 20 dB softer.

**The kick staying away is the second way in.** A breakdown that keeps its bass never loses
its low end, so the kick presence above, under half for six seconds, makes a breakdown too,
and two seconds of kick ends it.

**Why the low end returning is not the kick returning.** Listening to the mix showed that a
buildup brings bass stabs and held bass back at full level. The hat band tells them apart,
being still thin, so the room is let go only with the top back too, or once the kick has
played unbroken for seven seconds. The hat band also catches a breakdown that begins by
taking the top away while some bass plays on.

**What drives a build.** The top, the highs and hat bands together, climbing from its
quietest in the breakdown. A riser or a roll does that, and so does a breakdown that only
fills out, so trust it little. Where the top stays flat, a long breakdown creeps to about a
third by time alone.

**When what was learned is dropped.** Another source, or the same one restarted, and twenty
seconds of silence start the detector over, and `BandDynamics` forgets its loudest kick at the
same moments: against a louder track's kick a quieter one reads as having none. A breakdown
that ends without the low end coming back, on the kick alone or after ninety seconds, takes the
level then playing as the track's own, so later fills are not judged against the louder one.

**How the numbers were judged.** A recorded DJ mix of an hour and a handful of shorter takes
were run through the analyzer offline. Section boundaries were marked by a separate analysis
that sees the whole recording, checked against the band curves, and corrected where a
listener heard otherwise. Only a handful were heard; the rest are unconfirmed. What the room
does with them was judged with the lights on, over a breakdown and buildup in the mix, a full
part of it and a break that keeps its bass.

**What it cannot do.** It is late by construction: a breakdown is known some four seconds in,
and the room takes a few more to come down. A kick that returns under a much thinner top than
the passage before the breakdown is believed only after some fourteen seconds. A full part
whose kick is flattened into its bass for six seconds reads as a breakdown, and nothing is
judged in the first eight seconds of a source.
