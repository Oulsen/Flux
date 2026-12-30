# Changelog

What changed in each version for the people who use Flux, newest first. A bug is named by
what went wrong; it is fixed in the version it is listed under.

## v0.8.0

- (FEATURE) Breakdowns stay low and drops land big
- (FEATURE) Stronger beats when the drop is in full swing
- (FEATURE) Movement across the room
- (FEATURE) Colour changes follow the music, not just a bar count
- (FEATURE) Accents beyond the kick
- (FEATURE) Lights follow the music's loudness, quiet to loud
- (BUG) Choosing another room or forgetting the bridge while the lights start is ignored
- (BUG) The visualizer and the lights hang on the last sound when the PC's own sound stops
- (BUG) The lights miss the kick in tracks whose bass never stops
- (BUG) The lights stand still until Flux has found the tempo
- (BUG) The tempo drifts in drum and bass and other broken beats
- (BUG) Pressing start right after a stop or a room change can do nothing
- (BUG) Flux does not tell the bridge when light sync stops

## v0.7.0

- (FEATURE) A deck panel that shows the track that is playing
- (FEATURE) The playing track's waveform and beatgrid on the stage
- (FEATURE) A QR code on the page to open Flux on a phone
- (FEATURE) Only phones that scanned the QR code can open the page
- (FEATURE) A phone that was forgotten says that it has to scan the code again
- (FEATURE) Every lighting setting adjustable from the page
- (BUG) The lights stay at their default after the bridge drops the stream
- (BUG) The lights take about five seconds to come back after Flux starts
- (BUG) Flux closes at start when another device has the bridge's old address
- (BUG) A paired bridge that comes on after Flux cannot be connected from the page
- (BUG) Audio stays dead until a restart after Windows has refused a device once

## v0.6.1

- (FEATURE) Calmer beats: the downbeat lights the whole room, the other beats roll through it in smaller pulses
- (FEATURE) Through a break the room swells with the vocals and instruments
- (FEATURE) Hi-hats and cymbals sparkle a single light
- (BUG) A break with a heavy bassline pulses on every beat
- (BUG) The lights flicker between beats

## v0.6.0

- (FEATURE) Follow the beat from rekordbox 7.2.19, Ableton Link or the audio itself
- (FEATURE) A light of its own for every bulb, with palettes, pulses on the kick and a strobe
- (FEATURE) A stage visualizer, and a preview of the lights when no bridge is streaming
- (FEATURE) Everything controlled from a web page, in the Flux window or on a phone
- (FEATURE) An installer that needs no administrator rights, and updates offered in the app
