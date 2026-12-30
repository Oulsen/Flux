# Audio constants

Every number audio beat detection runs on, where it came from, and what it means.

Flux's audio beat detector is a reimplementation of the beat detection in a
SignalRGB visualizer scene that had been watched against real music, night after
night, for a long time. The scene began as an edit of "Pump up the beats", one of
the audio effects SignalRGB ships, and was tuned from there. That history is the
reason its numbers are worth copying exactly: they are not derived from theory,
they are what turned out to work. The
code is not copied - its structure is a visualizer's main loop with a detector
woven through it - but the constants are, and they live in
`src/Flux.Audio/AudioConstants.cs`. What counts as a beat is the scene's. How a tempo and
the place of the beat follow from those beats is Flux's own, see [The tempo](#the-tempo).

This document is the audit trail for that transcription. It exists because the
constants are meaningless without their scale: every threshold below is a number
about a 0 to 255 spectrum on a particular decibel range, so reproducing the scale
is a precondition for the thresholds meaning anything at all. Three things are
recorded here, in this order, because each depends on the one before it: the
scale, the frequency bands, and then the thresholds.

Where the scene's comments and the scene's arithmetic disagree, **as coded wins**,
and both are written down. The version that ran is the version that was tuned.

## The scale

The scene reads a 200-element array of bytes from its host, one value per
frequency band, and a companion audio level in decibels. Everything else is
derived from those bytes, so the byte scale is load-bearing.

The host does not document how a spectrum becomes bytes. Flux reconstructs it as
the Web Audio `AnalyserNode` convention, which is the only published mapping that
turns a spectrum into a 0 to 255 array, and which fits the one other clue
available: the companion level is in decibels rather than linear.

The convention's *shape* survived contact with real music and its *position* did
not. The window is 70 dB wide as the convention says, and it now sits 24 dB higher
than the convention puts it, because a DJ master bus is 24 dB louder than the
desktop audio the convention was written for. That is measured rather than
reasoned: see below.

| Step | Value | Flux symbol | Why |
|---|---|---|---|
| Window | Hann, 2048 samples | `FftSize` | 42.7 ms at 48 kHz. Half of it and the bass bins cannot separate a kick from the bass line under it; double it and the window smears the attack across most of a sixteenth note at 175 BPM |
| Magnitude | `4 x` the bin magnitude | `SpectrumAnalyzer.MagnitudeScale` | The Hann window sums to half its length and a real signal's energy splits between the positive and negative frequency, so a full-scale tone arrives at a quarter of full scale |
| Smoothing | 0.8 of the previous frame | `SpectrumSmoothing` | Spectral flux is a difference between consecutive frames, so smoothing decides how spiky that difference is. The thresholds were tuned against a smoothed spectrum; a raw one makes every frame look like an onset |
| Decibels | `20 x log10(magnitude)` | - | Music covers four orders of magnitude, and a linear scale spends nearly all of a byte on the loudest tenth of it |
| Byte | `255 x (dB + 76) / 70`, clamped | `SpectrumMinDb`, `SpectrumMaxDb` | -76 dBFS reads 0 and -6 dBFS reads 255. The width is the convention's; the position is measured against this rig, and the measurement is the section below |
| Band energy | mean of `(byte / 255)^2` | `SpectrumScale.BandEnergy` | The mean and not the sum, so the same music gives the same answer over a band of 7 bins and one of 23. A sum would make every threshold depend on the sample rate |

**This is the riskiest part of the transcription.** If the reconstruction is out by
a factor of two in magnitude, that is 6 dB, which is 22 byte values, which moves
every threshold below at once - and the symptom is not a crash but a detector that
is uniformly slightly deaf or slightly hysterical. Two things guard against it: a
test that a tone of a known level reads the byte value the scale promises
(`SpectrumAnalyzerTests.ReadsAToneAtTheLevelTheScalePromises`), and
`Audio:Sensitivity`, which compensates without anyone having to touch the scale.

### Measured against a real master bus, and it was mispositioned

Two recordings off the FLX-10's master return, 48 seconds each, said the window
was in the wrong place for this signal:

| Measurement | Value |
|---|---|
| Kick band byte value | median 214 of 255 |
| Kick band bytes above 240 | 14.8% |
| Kick band bytes clamped at 255 | 3.2% |
| Kick band energy, p10 to p90 | 0.49 to 0.79 |
| Span of the 70 dB window actually used | about 13 dB |
| Frames clearing the 0.06 energy floor | 100% |
| Spectral flux, p99 | 0.046 |

The top of the window, -30 dBFS, sat below this signal's peaks. A master bus at
around -22 dBFS RMS has bass bins well above that, so the kick band parked near
the top of the byte range and a kick's onset became a small rise on a high plateau
instead of a spike from near silence. Two consequences followed directly: the 0.06
energy floor gated nothing at all, and the flux the detector triggers on was
compressed into the top few percent of its range.

The scene will not have seen this. Its host captured system audio at ordinary
desktop levels, which lands inside the window rather than above it.

**It was not fixed by moving a threshold**, and that was the right call: the
thresholds are the part with evidence behind them and the window position was the
part that had been guessed. What follows is the calibration that replaced it.

### Repositioned, on 2026-09-04

The material is a four minute capture off the same master return: three
beatmatched tracks, fader at playing level, nothing touched during the run, with
Link independently reporting **122 BPM** throughout. Two recordings were made in
the same run, a WAVE capture of the audio and a JSONL capture of the analyzed
frames, and the second exists to check the first: the harness replays the audio
through the analyzer's own transform, so it has to reproduce the frames the
analyzer wrote at the time before anything it says is worth reading.

**The measurement had to start from the samples, and that is the whole reason the
audio is recorded at all.** `SpectrumScale.ToByte` clamps at `SpectrumMaxDb`, so
on a signal that reaches the top of the window every frame recording and every
frame on the wire holds the ceiling instead of the level. Choosing the ceiling
from data already cut off at it is circular. The unclamped kick band, recomputed
from the audio:

| Kick band, unclamped | loudest bin | band mean |
|---|---|---|
| p50 | -27.7 dBFS | -32.1 dBFS |
| p99 | -18.3 dBFS | -24.1 dBFS |
| maximum | -17.0 dBFS | -22.8 dBFS |

So the old ceiling sat about 13 dB below the signal's peaks, and it clamped
**22.6% of every kick-band bin in the run**.

Candidate ceilings, span held at 70 dB, each one replayed through the real
detector against a true 122 BPM. That detector still took the median gap for the
tempo, so the last two columns compare the ceilings and not today's tempo:

| Ceiling | Clamped bins | Kick energy p50 | Median locked BPM | Frames locked |
|---|---|---|---|---|
| -30 dBFS (old) | 22.6% | 0.789 | 125.05 | 9% |
| -20 dBFS | 0.9% | 0.581 | 121.85 | 54% |
| -16 to -12 dBFS | 0.0% | 0.50 to 0.42 | 122.50 | 65% |
| **-10 to -2 dBFS** | **0.0%** | **0.39 to 0.26** | **122.0 to 122.7** | **74 to 77%** |
| 0 dBFS | 0.0% | 0.232 | 114.74 | 38% |

**Both edges of that plateau fail, and they fail differently**, which is why the
answer is its middle rather than its best single reading. Too low and the loudest
bins clamp, the flux the detector triggers on is compressed, and the reported
tempo climbs: at the old ceiling it read 125 against a true 122 while holding a
lock for 9% of the run. Too high and the bins are faithful but the detector's
*absolute* energy gates stop being met in quiet passages, because
`MinEnergyFloor` and the strong-beat multiple are levels rather than ratios. At
0 dBFS that collapses to 114 BPM.

`SpectrumMaxDb = -6` therefore sits in the centre of the working range: 11 dB of
headroom above the loudest bin measured, 6 dB of margin above the cliff.
`SpectrumMinDb = -76` follows from holding the span at 70 dB, which is not
negotiable - the span is what converts a decibel rise into a byte rise, so
changing it would retune every threshold in this document at once.

**The two tempo columns of that table are the estimator of the day, and the
rules under "Changed from the scene" have since improved them** - the plateau
now reads 122.0 to 122.5 and both failing edges degrade more gently, so a
re-run will not reproduce those two columns exactly. The clamping percentages
and energy levels will, and they are what chose the ceiling: they are
properties of the signal rather than of the estimator, which is why -6 dBFS
does not move.

The harness is `WindowCalibrationTests` with `SpectrumProbe`, and it is skipped
unless a local recording is present. Recordings are made by running with
`Audio:RecordAudioPath` and `Audio:RecordFramesPath` both set.

**What this does not yet establish.** One session, one rig, one master level: the
three tracks were beatmatched and played at a single gain, so the survey covers
several pieces of music but only one level. A second take at a noticeably
different level would test the headroom claim rather than assume it, and until
that exists the 11 dB above the loudest measured bin is a margin rather than a
proven bound. Note also that a frame recording carries no record of the window it
was made under, so an old JSONL fixture is only interpretable alongside the
constants of the day: that is why the WAVE capture is the durable fixture and the
frame recording is a derived one.

## The bands

The scene's band edges are indices into its 200-element array, so they are only
meaningful alongside how wide one of its bins is. Its own comment answers that:
the array reaches about 10 kHz, so a bin is about **50 Hz**. Its
`usedFreqSector` setting, which defaults to showing the first 50 of the 200
bands as "the highest visible frequencies", is consistent with that reading.

| Band | Scene bins | Hz at 50 Hz per bin | Scene's own comment | FFT bins at 48 kHz | Width |
|---|---|---|---|---|---|
| Kick | 1 to 3 | 50 to 200 | "kick drums are ~50-100Hz" | 2 to 8 | 7 bins |
| Mids | 4 to 8 | 200 to 450 | "snares/claps are ~200-400Hz" | 9 to 18 | 10 bins |
| Highs | 15 to 25 | 750 to 1300 | "hi-hats are ~8k+Hz" | 32 to 54 | 23 bins |

The derivation, with a bin at 48 kHz over 2048 samples being
`48000 / 2048 = 23.4375 Hz`:

```
bin(hz)    = round(hz / 23.4375)
kick       = [bin(50), bin(200))  = [2, 9)   -> bins 2 to 8
mids       = [bin(200), bin(450)) = [9, 19)  -> bins 9 to 18
highs      = [bin(750), bin(1300)) = [32, 55) -> bins 32 to 54
```

Three notes on that table, in order of how much they matter.

**The ranges are half-open, and that is not tidiness.** The kick and mid bands
meet at 200 Hz. A bin counted in both would tilt `kickEnergy > midEnergy x 0.7`
towards the mids on every kick, and that comparison is the only test in the
detector separating a kick drum from a snare - the one with no threshold to absorb
an error.

**The kick and mid comments disagree with the indices, and the indices win.** The
comment says 50 to 100 Hz where bins 1 to 3 cover 50 to 200. The wider range is
what ran, and it is also the more defensible of the two: a kick's fundamental sits
near 50 Hz, but its *attack*, which is what spectral flux measures, carries well
above 100.

**The highs comment is wrong by nearly an order of magnitude, and the indices win
here too.** Bins 15 to 25 are 750 to 1300 Hz on the scene's own scale, not "8k+".
The beat detector decides nothing on this band, so its edges cannot cost a beat.
The light engine does read it: `BandDynamics` weighs it beside the kick and the
mids, so moving its edges changes what the lights do. It reaches a browser as the
protocol's `highs`. Hi-hats have a band of their own, below.

**Band edges are recomputed from the device's real sample rate**, never assumed.
44.1 kHz happens to put the kick band in exactly the same bins as 48 kHz, which is
a coincidence worth knowing and not worth relying on; a device that opens at 96 kHz
would put a band computed for 48 kHz an octave out.

### A band for the lights

`HatLowHz` and `HatHighHz`, 6 to 14 kHz, are Flux's own and are read by the light
engine only. Nothing in the detector changes with them, and no number above moves.
None of the scene's three bands reaches above 1.3 kHz, so before this band existed
the lights had no way to see a hi-hat: what the room called its top was voices and
leads.

It is measured differently from the other three, on purpose. Replaying
`2026-09-08-session-b-01.wav` through the analyzer's own transform showed two
things:

| Measurement | Open hat at 130.42 s | What it means |
|---|---|---|
| Band energy on the byte scale | about 0.005 | Hats sit at the floor of `SpectrumMinDb`, so the bytes hold almost nothing |
| Smoothed magnitude, in dB | -72 to -57 over four frames | `SpectrumSmoothing` spreads a hit across the frames after it |
| Raw magnitude, in dB | -86 to -47 in one frame | The hit is a single 39 dB step |

So the band is the mean power of the raw, unsmoothed bins, in decibels, with no
byte scale and no clamp. It reaches the light engine beside the three bands as
`SpectrumLevels.HatsDb` and is never sent to a browser.

`SubLowHz` and `SubHighHz`, 40 to 100 Hz, are the second band for the lights,
measured the same raw way and reaching the engine as `SpectrumLevels.SubDb`. It
exists because the kick band's level could not tell a kick from a bassline: a break
recorded on 2026-11-12 (`2026-11-12-desk-01.wav`) held its bass as loud as the
drop's kicks. What separates them is how far the band swings within a beat:

| Passage | Raw 40 to 100 Hz swing per beat, median | Kick band (bytes) swing per beat |
|---|---|---|
| Before the break, kick playing | 27 dB | 4.8 dB |
| Break, held bass | 2.6 dB | 2.4 dB |
| Build, no kick | 2.6 dB | 2.0 dB |
| Drop | 19 dB | 3.5 dB |

The byte-scale kick band, smoothed and spread over 50 to 200 Hz where the bassline
lives, barely moves either way; the raw sub band moves ten times as far with a kick
in it as without.

`SnareLowHz` and `SnareHighHz`, 1.5 to 4 kHz, are the third band, reaching the engine as
`SpectrumLevels.SnareDb`. It answers which beats carry a snare or a clap: over sixteen beats,
the mean level in the first fifth of each, the even ones against the odd. On six recordings,
with the beats as the detector finds them, each band gave a steady answer for the first share
of the beats in full parts, and was the louder on the second share of the beats it then named:

| Band | Mix at 175 BPM | Track at 174 | Four at 122 to 125 |
|---|---|---|---|
| 1 to 3 kHz | 63%, 86% | 36%, 81% | 80 to 92%, 86 to 97% |
| 1.5 to 4 kHz | 69%, 89% | 26%, 79% | 80 to 92%, 92 to 98% |
| 2 to 5 kHz | 70%, 89% | 28%, 83% | 79 to 91%, 93 to 96% |

The three are close, and the middle one stays furthest from both the kick's click below and
the hats above. What mattered more was when to listen. Taking the loudest moment from 0.15
beats before the beat to 0.35 after it let in the hat before the beat, and one of the four
fell from 80% to 9%. Going by the attack instead of the level named wrong beats a quarter of
the time or more on five of the six, since hats and stabs attack as hard as a snare.

## The thresholds

Transcribed values. "Scene" is the identifier in the scene's source; "Flux" is the
symbol in `AudioConstants.cs`.

| Scene | Value | Flux | Used for | Why this number |
|---|---|---|---|---|
| `beatSensitivity` | 50 (1 to 100) | `DefaultSensitivity` | Scales the onset threshold | The scene's own default, and the only setting Flux exposes |
| `thresholdMult` | `4.0 - sens/100 x 2.5` | `SensitivityBase`, `SensitivitySpan` | Multiplier on average flux | At 1 an onset needs nearly four times the recent average; at 100, one and a half |
| `fluxThreshold` offset | 0.015 | `FluxThresholdOffset` | Floor under the adaptive threshold | The adaptive part goes to zero in silence, where any flicker then clears it |
| `minEnergyFloor` | 0.06 | `MinEnergyFloor` | Minimum bass energy for a beat | Stops the threshold finding onsets in noise between tracks |
| `minBeatInterval` | 280 ms | `MinBeatIntervalMillis` | Minimum gap between beats | Caps detection at ~214 BPM, but its real job is the snare 100 ms after a kick: without it half the beats count twice and the tempo comes out doubled |
| `isLikelyKick` | `kick > mid x 0.7` | `KickOverMidRatio` | Kick versus snare | The only test distinguishing the two, and the reason a loud backbeat does not read as twice the tempo |
| `strongBeatEnergyThreshold` | `floor x 2.5` | `StrongBeatEnergyMultiplier` | Strong beat energy | Strong beats are what the grid is anchored to, so they are a stricter test, not merely a louder one |
| `strongBeatFluxThreshold` | `threshold x 1.8` | `StrongBeatFluxMultiplier` | Strong beat flux | As above |
| `minStrongBeatInterval` | 350 ms | `MinStrongBeatIntervalMillis` | Minimum gap between strong beats | Above the ordinary interval, so a fill cannot re-anchor the grid twice in a beat |
| `historyLength` | `max(20, 0.5 s of frames)` | `HistoryMinFrames`, `HistorySeconds` | Flux and energy history | The scene's frame rate was whatever the browser gave it. At Flux's fixed 60 fps the half second always wins and the floor only applies at startup |
| `beatTimes.length >= 6` | 6 | `MinBeatsForBpm` | Beats before a tempo exists | Fifteen pairs of them, enough for one tempo to stand out |
| lock threshold | 12 beats | `LockAfterBeats` | Beats before the tempo can lock | Seven estimates, one a beat from the sixth on |
| `quietThreshold` | 0.02 | `QuietEnergyThreshold` | Energy counting as quiet | |
| `minQuietForDrop` | 800 ms | `MinQuietForDropMillis` | Silence before a drop can happen | A passing gap between phrases is not a breakdown |
| drop energy ratio | 5 | `DropEnergyRatio` | Loudness of the return | |
| drop energy floor | 0.25 | `DropMinEnergy` | Absolute loudness of the return | The ratio alone is met by any rise out of near-silence, which is why there is a floor beside it |
| drop ratio guard | 0.001 | `DropRatioEpsilon` | Denominator floor for the drop ratio | A numerical guard, not a tuned value: it keeps the ratio finite when the previous frame was bit-exact silence. A twentieth of `QuietEnergyThreshold`, so against any passage quiet enough to arm a drop it barely moves the ratio it protects |
| `dropCooldown` | 5 s | `DropCooldownMillis` | Minimum gap between drops | A drop rebases the beat numbering, which is the most disruptive thing the detector can do |
| max drops | 3 per 30 s | `MaxDropsPerWindow`, `DropCountWindowMillis` | Drop rate limit | A breakdown with stabs in it would otherwise re-anchor the grid every couple of bars |

### Not transcribed

- **`pastEnergies` and `avgEnergy`.** The scene maintains an energy history and
  averages it, and then never uses the average in any detection test. Left out
  rather than carried as dead state.
- **`manualBPM`.** The scene's manual tempo override is Flux's `ManualSource`,
  which is a sync source of its own rather than a mode inside the detector.
- **The time-based beat grid** (`beatGridInterval`, `lastGridBeatTime`,
  `totalBeatsDetected`). The scene advanced its own beat counter by wall-clock
  time. Flux already has exactly one of those, shared by every source, so the
  detector publishes a `BeatTimeline` and `BeatGrid` does the counting. That is
  what makes an audio tempo interchangeable with a Link tempo instead of a second
  opinion running beside it.
- **The tempo estimate** (`beatTimes`, the interval filter, the median, the smoothing, the
  lock's consistency and the unlock). The scene took the median gap between neighbouring
  beats, which needs a kick on every beat. See [The tempo](#the-tempo).
- **Everything visual**: palettes, flash decay, strobe, gradients.

### Added by Flux

The numbers here are not the scene's, and each exists because of a difference
between the two programs rather than a disagreement about music.

| Flux | Value | Why |
|---|---|---|
| `WarmUpFrames` | 20 frames | The scene's host handed it a spectrum that was already running. Ours starts at silence and climbs to the signal over several frames as the smoothing fills, and that climb is a rising flux with no music behind it. A third of a second is enough for the carry-over to fall under a twentieth, and far cheaper than one phantom onset inside the tempo estimate |
| `DisplayBins`, `DisplayLowHz`, `DisplayHighHz` | 128 columns, 30 Hz to 16 kHz | The log-spaced columns the protocol sends. The scene's visible width is a user setting defaulting to its first 2.5 kHz; a visualizer being read as a test instrument wants the whole picture. 64 until the visualizer became the whole page - see the derivation below |
| `ConfidenceLockedFloor`, `ConfidenceLockedSpan` | 0.6 + up to 0.4 | The scene never reported confidence; Flux has a source selector that needs one. These define the protocol's `confidence` field for a locked tempo. The floor sits above the unlocked ceiling so the bands cannot overlap: a lock is a qualitative claim about twelve beats, and no amount of unlocked agreement should outrank it. The span is the remainder of the scale, filled in by how many of the last estimates agree |
| `ConfidenceUnlockedCeiling` | 0.5 | The most an unlocked tempo can claim, a tenth below the locked floor so the two bands stay visibly apart rather than merely disjoint |

`FrameRateHz` is 60, which is the scene's rate because it ran on
`requestAnimationFrame`. It is not free to change: the history windows above are
sized in frames, and 280 ms is only 17 frames at this rate.

`DisplayBins` was 64 and is 128, raised when the visualizer stopped being a panel
and became the whole page: across a monitor, 64 columns read as blocks rather than
as a spectrum. What the doubling actually buys is bounded by the transform and not
by this number, and the bound is the part worth writing down.

At 48 kHz, `FftSize` of 2048 resolves 48000 / 2048 = 23.4 Hz per bin. The columns
are log-spaced, so column *c* of *N* spans from
`DisplayLowHz * (DisplayHighHz / DisplayLowHz)^(c/N)` to the same at *c+1*, and its
width in hertz grows with *c*. Setting that width equal to one bin gives the column
below which the picture is asking for detail the transform does not have:

| `DisplayBins` | Column where a column first exceeds one bin | Frequency there | Columns that resolve |
|---|---|---|---|
| 64 | 21 | 235 Hz | 43 of 64 |
| 128 | 56 | 468 Hz | 72 of 128 |

So the bottom 56 columns of 128 share about 20 bins and repeat each other, where
64 columns had 21 doing the same. The count that resolves real detail rises from
43 to 72, which is what makes the picture finer; the bass end is no worse than it
was, it is only drawn in more columns.

Fixing the bass end properly means a longer transform, and that is deliberately not
done here. `FftSize` is a tuned number with a beat detector downstream: doubling it
doubles the window a kick's onset is smeared over, and the effect of that on the
onset timing is not something to change in a commit about how the picture looks.

None of this touches detection. The detector reads `BandEnergy` over the full
transform, never the display columns, which is why this is a change to one number
and a doc table rather than a re-calibration.

## The tempo

Flux's own, in `TempoEstimator` and `BeatPhase`, and the largest departure from the scene.

**What was wrong.** The scene reads the tempo from the gap between one beat and the next. In
two-step drum and bass the kicks are not one beat apart: the gaps alternate between two and a
half beats and one and a half, and their median is no tempo at all. A 175 BPM mix read as
anything from 88 to 116 BPM, and since every strong kick also moved the grid onto itself, the
grid swung half a beat back and forth.

**The tempo.** Whatever the pattern, the bar repeats, so many pairs of onsets lie a whole
number of beats apart. Every tempo in the range is scored by the pairs it explains, over all
pairs in the window. The best is sharpened from those pairs together, total time over total
beats, and the answer is the median of the last seven of these.

**The beat.** The rises of the kick and the mids are folded onto one beat, and the beat is
where most of them pile up. The mids count here because the snare is on the beat when the kick
is not. A strong kick is still the moment the grid is put right, but it moves onto the beat
nearest to that kick rather than onto the kick. A drop starts this over, since where the beat
fell before a break says nothing about where it falls after.

**With a kick on every beat the kick is the beat.** Then the grid moves onto the kick itself, as
in the scene, and nothing else is asked. Two things go wrong otherwise, both on made-up tracks.
After a change from 125 to 130 BPM the grid slid half a beat off for ten seconds, because the
kicks of the last 16 seconds are folded at a tempo that is still catching up. And a chord
between the kicks that is louder than they are took the grid with it for good.

Measured offline, with the analyzer and the detector as they run, on seven recordings. The
reference is a tempo and beat position worked out per recording from all its onsets, not from
the detector. "On the beat" is within an eighth of a beat, where the reference itself is clear.
One recording was never used to choose anything.

| Recording | Tempo right, before | after | On the beat, before | after | Grid jumps a minute, before | after |
|---|---|---|---|---|---|---|
| Mix, 175 BPM, an hour | 15 % | 96 % | 7 % | 91 % | 24.7 | 0.9 |
| Drum and bass, 174 BPM | 18 % | 87 % | 17 % | 100 % | 9.5 | 1.1 |
| 122 BPM | 77 % | 83 % | 65 % | 96 % | 8.0 | 0.3 |
| 125 BPM, three takes | 86 to 95 % | 86 to 95 % | 86 to 100 % | 100 % | 0 to 0.9 | 0 |
| 124 BPM, not used to choose | 52 % | 84 % | 25 % | 40 % | 3.7 | 1.8 |

What is missing from a hundred is mostly the time before there is a first tempo. From a start
anywhere in the mix the tempo is right after 4 seconds (median), where nine starts in ten did
not get there within a minute.

A change of tempo is followed after 10 to 13 seconds. With a kick on every beat the grid stays
on the kicks meanwhile. In a broken beat it does not: from 174 to 170 BPM it is off for eight
of those seconds.

Still open is the half beat. In the 124 BPM take the grid sits half a beat off for 43 % of the
moments where the reference is clear, and in the mix for 4 %.

| Flux | Value | Why this number |
|---|---|---|
| `TempoWindowMillis` | 16 s | Eleven bars at 175 BPM and six at 90. The recordings score about the same from 12 to 24 s; longer follows a change of tempo later (16 s instead of 10 from 125 to 122 BPM) |
| `TempoLowBpm`, `TempoHighBpm` | 90 to 178 BPM | Just under one doubling, see below |
| `TempoStepBpm` | 0.5 | Half a step is 8 ms over sixteen beats at 175 BPM and 30 ms at 90, which the tolerance just covers, so no tempo falls between two steps |
| `TempoPairToleranceMillis` | 30 ms | Both onsets sit on the 16.7 ms frame grid, so an exact pair can read almost two frames off. 20 to 40 ms score about the same |
| `TempoPairBeats` | 1, 2, 4, 8, 12, 16 | Distances that repeat in any pattern of whole bars. Counting 3, 5, 6 and 7 as well cost a quarter of one drum and bass take, and stopping at 8 cost 3 % of the mix |
| `TempoAgreement` | 2 % | 1.8 BPM at 90 and 3.5 at 175. Reasoned: several steps of the search, and less than a change of track usually is |
| `TempoHoldMargin` | 1.3 | From 1.2 a stretch where a stray bass note lands between the kicks no longer takes the tempo with it; at 1.5 one start in ten takes about 50 s to the right tempo on two takes, instead of 23 and 32 s |
| `TempoEstimatesKept`, `TempoEstimatesToLock` | 7, 5 | Seven are what there are at the twelfth beat, where the scene locks. Four to lock scores the same |
| `SteadyGaps`, `SteadyGapsNeeded` | 11, 7 | What counts as a kick on every beat. All but four, because one stray bass note spoils two gaps. 5 of 7 took one passage of the 122 BPM take for steady and put 11 % of it half a beat off; 6 of 7 let one stray note in eight beats undo it |
| `SteadyTolerance` | 0.12 beat | Holds from 128 to 140 BPM, where a new beat is 0.09 short of an old one, plus a frame. 0.08 to 0.16 score the same |
| `PhaseWindowMillis` | 16 s | 8 to 30 s score about the same, with more jumps at 8 |
| `PhaseMinFrames` | 120 | Two seconds, a bar at 120 BPM. Until then a broken beat leaves the grid where it is |
| `PhaseBins`, `PhaseFollowBins` | 32, 2 | A part is 11 ms at 175 BPM and 21 ms at 90, about one frame. Two of them follow a grid that drifts, far from the half beat that is a move |
| `PhaseHoldMargin` | 1.3 | Two places half a beat apart often weigh nearly the same in two-step. 1.1 jumps more often, and 1.6 keeps a wrong half for a third of one take |

**The range decides between a tempo and its double.** A pattern that fits a tempo fits half of
it and twice it nearly as well, so an answer has to come from one doubling. This one holds
house, techno, trance and drum and bass. Its price is that **music under 90 BPM reads double**:
80 BPM is followed as 160. It stops at 178 and not 180, because at 180 a track of exactly
90 BPM fits both ends. **Music above 178 BPM reads at half its tempo**: 190 is followed as 95,
and between 178 and 180 it can be either. Inside the range the
answer was never more than 0.4 BPM off, on made-up patterns whose onsets were moved up to 12 ms.

Tried and dropped: finding the tempo from how the loudness of the onsets repeats
(autocorrelation) instead of from pairs. It hears 156 in the 125 BPM takes, whose bass moves in
groups of three sixteenths.

## What none of this proves

The constants are evidence about music, so the only test that can confirm them is
music. There are two recorders for that reason. `Audio:RecordFramesPath` writes
every analyzed frame to a JSON Lines file, so a run against a real track through
the real controller becomes a fixture that replays through the detector at any
speed and a defect found on stage becomes a test rather than a memory.
`Audio:RecordAudioPath` writes the captured audio itself, which is what any
question about the analyzer rather than the detector has to be answered from.

What the synthetic fixtures in `tests/Flux.Audio.Tests` do prove is the
arithmetic: that an onset every 469 ms comes out as 128 BPM, that a snare louder
than its kick is rejected, that a drop renumbers the beats and a short gap does
not, and that the analyzer's frame loop actually fires. Those are worth having and
they are not the same claim.

One consequence of the frame format is worth knowing, and it is broader than it
first looks: a frame recording holds band energies, not audio. Change where a band
is and every existing fixture describes the old bands. The same argument applies
to everything upstream of a band energy, and that is the sharper half of it: the
energies are computed from bytes that `SpectrumMaxDb` has already clamped, so a
frame recording cannot be used to reposition the window that produced it, and it
carries no record of where that window was. This was found the hard way, by trying
it. An audio recording has neither problem, which is why the calibration above is
measured from one and why the WAVE capture is the durable fixture.
