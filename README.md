<p align="center">
  <img src="assets/branding/flux-mark.svg" width="128" height="128" alt="The Flux mark: a waveform seen through five bars">
</p>

# Flux

Music in, light out.

Flux is a Windows app that drives Philips Hue Entertainment lights from music,
in time with the beat. It finds the beat from rekordbox, from an Ableton Link
session, or by listening to the music, and streams light to a Hue entertainment
area at 50 frames a second.

- **Lights that follow the track**, not only the beat: pulses on the kick, a swell
  through a break, lights of its own for the snare, sparkles on the hi-hats, and a
  new colour on the phrase
- **The bar is right without a tap** when rekordbox plays: Flux reads it from the
  track's own beatgrid
- **Every bulb its own light**, by its place in the room
- **The track on screen:** title, artist, key, time left and its waveform
- **Everything from one page**, in the Flux window or on a phone that has scanned its
  QR code
- **It looks after itself:** updates arrive in the app, and the lights come back when the
  bridge drops out

What changed in each version: [CHANGELOG.md](CHANGELOG.md). What is coming:
[Roadmap](#roadmap).

## Help and contact

- **Bugs and feature requests:** [GitHub issues](https://github.com/Oulsen/Flux/issues)
- **A security hole:** privately, not in an issue: [SECURITY.md](SECURITY.md)
- **Enjoying it?** [Buy me a cold one](https://github.com/sponsors/Oulsen), any amount helps

## Install

Download `Flux-win-Setup.exe` from the latest
[release](https://github.com/Oulsen/Flux/releases) and run it. It installs for the
current user, into `%LOCALAPPDATA%\Flux`, without asking for administrator rights,
and adds Flux to the Start menu.

> [!NOTE]
> The installer is not code-signed, so Windows SmartScreen warns about it the first
> time: choose "More info", then "Run anyway".

> [!IMPORTANT]
> On the first start Windows asks whether Flux may use the network. Allow it on private
> networks: that is how a phone reaches the page and how Flux hears an Ableton Link
> session.

You also need:

- Windows 10 version 2004 (build 19041) or newer, or Windows 11. That floor comes
  from the WinRT MIDI API the controller observer uses.
- A beat to follow, any one of: rekordbox 7.2.19 on the same machine, an Ableton
  Link peer on the network (such as rekordbox with LINK on), or an audio input
  carrying the music (such as a DJ controller's master return).
- A Philips Hue bridge on the network with at least one entertainment area,
  created in the Hue app. Without one, set `Hue:Enabled` to `false` (see
  [Configuration](#configuration)) and the beat side runs on its own.
- The Microsoft Edge WebView2 Runtime for the window, which Windows 11 ships with.
  Without it Flux opens the page in the default browser and runs from the tray.

## First run

1. Pick a beat source on the page: enable LINK in rekordbox, or pick an audio
   device and switch to Audio. The choice is remembered.
2. Find the bridge, press its link button while the countdown runs, and pick an
   entertainment area. Pairing survives restarts.
3. Start light sync.

The lag between a beat and a bulb can only be judged in the room: set the latency offset
while the music plays, until the light lands on the beat.

> [!TIP]
> To control Flux from a phone, scan the QR code under "phone" in the setup tab, with
> the phone on the same network.

The code carries a key that the phone keeps, so the page opens again later from the same
bookmark; an address typed in by hand has no key and is refused. "Forget phones" under
the code replaces the key and disconnects every phone, which then has to scan the code
again. The log lists every address this PC has.

## Updates

Flux looks for a newer release a minute after start and every two hours after
that, and downloads it in the background. The drawer then offers to restart into
it, which stops the lights for a few seconds. If nobody does, it is applied the
next time Flux quits. `Updates:Enabled` turns this off.

To uninstall, use Windows Settings, Apps. Settings in `%APPDATA%\Flux` stay
behind; delete that folder as well for a clean slate.

**Logs** are in `%LOCALAPPDATA%\Flux\logs`, one file a day, kept two weeks.

## What Flux does

### Finding the beat

Three sources, switchable live from the page. Each reports its own tempo,
confidence and health, so they can be compared rather than trusted blindly.

- **rekordbox** - follows the master deck's tempo and playhead, read-only, and
  takes bar 1 from the track's own beatgrid, so the bar is right without a tap
  and follows a deck switch.
- **Ableton Link** - rekordbox, Ableton Live or any Link peer. Flux listens
  without joining, so it never shows up as a peer or influences the session.
- **Audio** - analyses the sound itself: the only source that reports what is
  actually coming out of the speakers. It follows music from 90 to 178 BPM;
  slower music is followed at double its tempo and faster music at half.

> [!IMPORTANT]
> The rekordbox source works with **rekordbox 7.2.19** only. On any other version it says
> so and stays silent, and Link and audio carry on. Before you update rekordbox, look here
> whether Flux knows the new version; why it is this strict is in
> [docs/rekordbox-chains.md](docs/rekordbox-chains.md).

Around them:

- **Phrases.** With rekordbox, a new phrase (Intro, Chorus, Down) changes the
  colour on the track's structure rather than a bar or three off it, and the
  phrase playing is named on the stage. Works under Link too; the switch
  "follow the music" turns it off.
- **Setting bar 1.** Link and audio carry no downbeat, so it comes from a tap on
  the page or a cue press on a DDJ-FLX10. A cue press only counts from a deck
  whose fader is up, so previewing in headphones does not move the grid. Under
  rekordbox the page offers to shift a misplaced grid by a beat instead.
- **Dropouts.** When a source goes quiet the grid keeps running and says so,
  rather than freezing or guessing.

### Driving the lights

- **Setup from the page.** Flux finds the bridge (mDNS, SSDP, a network scan,
  then the Hue cloud lookup) and remembers where it was. Pairing shows a
  countdown for the link button. An area that Hue Sync is already streaming to
  is flagged as busy before anything connects, since a bridge serves one stream
  at a time.
- **A steady stream.** An encrypted 50 Hz stream, with the rate actually
  achieved shown on screen. Bulbs render about 25 updates a second over Zigbee
  whatever the stream does.
- **Back after a dropout.** When the bridge drops the stream, the page says so and
  Flux opens it again by itself. A room that another app has taken over is left
  alone.
- **Per-bulb light.** A new hue every few bars, landing on the downbeat. A breakdown
  holds one hue, and the kick coming back always brings a new one; a switch turns that
  off.
  Brightness pulses on the beat and fades: the whole room on the downbeat, then
  a smaller pulse moving outward through the room over the rest of the bar, and
  less again in a passage quieter than the rest of the track. In a full part
  those smaller pulses hit harder and move across the room by where the bulbs
  stand, in a movement that keeps changing. When a snare or clap keeps coming on
  every other beat, one bulb in three leaves the kick to the others and lights up
  on the snare, and every four bars other bulbs take that over.
  Each bulb follows the part of the spectrum nearest its place in the room, so a
  kick punches in the middle and voices and leads lift the corners, and a
  hi-hat or cymbal hit outside a breakdown sparkles one bulb. A beat without a kick
  under it does not pulse: through a break the room swells with the voice and instruments while a
  soft wave sweeps it once a bar.
- **Quiet and loud.** A passage quieter than the rest of the track is dimmer and
  played by fewer bulbs, a third of them at the quietest, while the others hold a
  soft glow. More join as the music grows, and a loud moment gets the whole room at
  once. It goes by the track and not by the volume, so a quietly mastered track
  still gets a full show.
- **Before there is a tempo.** With music playing and no beat to follow yet, or
  when the tempo is lost, the whole room pulses on the kicks Flux hears until
  the beat takes over.
- **Breakdowns and drops.** In a breakdown the room comes down to about half its
  brightness. Through a buildup it grows and the wave speeds up, and when the
  kick is back it is let go at once. Heard from the audio, or taken from
  rekordbox's phrases where they name the part.
- **Tuning while it plays.** Eight palettes, one to three colours and how they
  spread, brightness, pulse length and depth, how much moves on top of the beat
  (off, calm or lively), and a latency offset. All of it is saved for next time.
- **Strobe.** White, on the beat grid, off by default. Switch it on to run hands
  free, or hold the button on the stage. A hold ends by itself if the page goes
  away, so a phone falling asleep cannot leave the room strobing.

### The page

- The visualizer fills the window, with tempo, bar position, the anchor and
  strobe buttons and the connection health over it.
- The beat source and the palette are one tap away from the corner reading.
  Everything else is in a drawer with three tabs: **lights**, **screen** and
  **setup**.
- With light sync off, the stage previews the look in the colours the lights
  would get, laid out like the room, so palettes can be judged with no bulbs on
  or no bridge at all.
- With Flux following rekordbox or Link, and rekordbox playing an analysed track,
  a panel above the beat shows the master deck's track: title, artist and key,
  with its tempo, beat in the bar and time left. The key is the track's own and
  does not follow a key shift. A title that cannot be read is stood in for by the
  file's name, marked as one.
- Under the panel, a strip shows the master deck's waveform scrolling under a
  playhead, in rekordbox's RGB or 3-band colours or Flux's own, with the track's
  beatgrid and Flux's bar 1 over it: a bar 1 off the track's downbeat is
  something to see rather than hear.
- A phone can switch the visualizer off and keep the numbers.
- The page reconnects by itself through a Flux restart or a Wi-Fi drop.
- State, beats, spectrum and bridge status travel over a WebSocket, specified in
  [docs/protocol.md](docs/protocol.md).

### The window

Flux runs as a desktop window with a tray icon.

- Closing the window hides it; the lights keep going. Quit from the tray icon.
- Launching Flux again brings the running window back instead of starting a
  second copy.
- F11 puts the stage on the whole screen.
- Links to anything other than Flux's own page open in the default browser.

## Configuration

Installation settings come from `appsettings.json` beside the executable, and
from an `appsettings.local.json` that overrides it. Put that file in
`%APPDATA%\Flux`, beside the settings the page saves: an update replaces the
install folder, and a file kept there would go with it. The command line
overrides both for one run, for example `--Hue:Enabled=false`.

```json
{
  "Hue": { "Enabled": false }
}
```

| Key | Default | Meaning |
|---|---|---|
| `Web:Port` | `5050` | HTTP and WebSocket port for the page. A build run from source uses 5051 unless this is set in `appsettings.local.json` or on the command line |
| `Beat:DefaultSource` | `link` | Source on first run: `link`, `audio`, `manual` or `rekordbox`. Once one is picked on the page, that choice wins |
| `Beat:Quantum` | `4` | Beats in a bar. rekordbox counts in fours, so any other value logs a warning at startup |
| `Link:InterfaceAddress` | `null` | Network adapter to listen for Link on; `null` picks one |
| `Audio:DeviceId` | `null` | Exact endpoint id of the device to capture; `null` goes by name. A device picked on the page wins |
| `Audio:PreferDeviceNamed` | `DDJ-FLX10` | Part of the capture device's name, inputs before outputs; empty captures nothing until one is picked |
| `Audio:Sensitivity` | `50` | How eagerly audio beat detection triggers, 1 to 100. The starting value: the sensitivity slider under beat, with audio as the source, overrides it and is remembered |
| `Audio:RecordFramesPath` | `null` | Write analysed audio frames to this file, to turn a track into a test fixture |
| `Audio:RecordAudioPath` | `null` | Write the captured audio to this mono WAVE file; about 11 MB a minute |
| `Audio:ReplayAudioPath` | `null` | Play such a recording instead of capturing a device, see [Replaying a recording](#replaying-a-recording) |
| `Midi:Enabled` | `true` | Watch a MIDI controller for cue presses, read-only |
| `Midi:PreferDeviceNamed` | `DDJ-FLX10` | Part of the MIDI input's name; empty watches nothing, since the notes were measured on one controller |
| `Rekordbox:Enabled` | `true` | Read rekordbox for the master deck's tempo, beat and bar. With Link selected, rekordbox still sets bar 1 |
| `Hue:Enabled` | `true` | Contact a Hue bridge at all. Off leaves only the beat side |
| `Hue:BridgeAddress` | `null` | Skip discovery and use this address. Only for networks discovery cannot cross, since DHCP can move a bridge |
| `Hue:StreamHz` | `50` | Frames a second to the bridge, 10 to 60. Higher does not look smoother: bulbs render about 25 a second |
| `Hue:LatencyOffsetMs` | `0` | Starting light offset, -500 to 500 ms; positive sends light early. The page owns it from there |
| `Updates:Enabled` | `true` | Look for newer releases. Only an installed copy can update; a build run from source never checks |
| `Console:BeatLog` | `false` | One console line per beat. Needs `--console` |
| `Console:AudioMeter` | `false` | Capture level four times a second. Needs `--console` |

### Replaying a recording

A recording goes through the same analyzer, beat detector and light engine as live audio, so
a change to the lights can be judged on the same moment of the same track before and after.
The stage shows it with its stand-in lights, so no bridge is needed.

1. Record: run with `--Audio:RecordAudioPath=C:\Takes\friday.wav` while the music plays, and
   quit Flux to end the take. Give every take a new filename: recording empties the file
   first.
2. Note the time of a moment worth seeing again, counted from the start of the take. The log
   says how long the take is every 15 seconds.
3. Replay: run with `--Audio:ReplayAudioPath=C:\Takes\friday.wav`, select the audio source on
   the page and press play. The sound goes to Windows' default output.
4. Jump: type a time such as `12:34` or `1:02:03` beside the play button. The beat detector
   starts over at a jump, so go a little before the moment.

No device is captured while replaying. A recording is somebody's music: never commit one.

### Saved from the page

What is tuned while the music plays belongs to the page rather than to a settings
file, and is saved in the same folder, `%APPDATA%\Flux\`:

| File | Holds |
|---|---|
| `hue-settings.json` | Palette, colour changes, brightness, pulse, latency offset and the chosen entertainment area. The bridge key sits beside it, encrypted for the Windows account that paired |
| `stage-settings.json` | How the visualizer draws. Shared by every screen, since the look of the stage is part of the show; only whether a device draws it at all stays per device |
| `audio-settings.json` | The capture device and the beat sensitivity. If the device is unplugged, Flux falls back to `Audio:PreferDeviceNamed` |
| `beat-settings.json` | The sync source, so a restart does not silently put the grid back on a source with nothing playing |
| `page-key` | The key in the QR code, which phones need to open the page. "Forget phones" replaces it |

## Roadmap

What is planned: the [milestones](https://github.com/Oulsen/Flux/milestones) (what goes
into which version) and the [issues](https://github.com/Oulsen/Flux/issues) (the details,
and new reports). Missing something? Open a feature request.

## rekordbox

Flux is an independent project, not affiliated with or endorsed by AlphaTheta.
rekordbox is a trademark of AlphaTheta Corporation.

The rekordbox source reads, and never writes:

- the running rekordbox's memory, on the same machine, for the master deck's
  tempo, playhead and analysis file, and its track's title, artist and key;
- the analysis files rekordbox writes for each track, for its beatgrid,
  phrases, waveforms and the audio file's name.

It does not modify rekordbox, does not open its encrypted library database, and
gets around no protection. It needs nothing from the network. `Rekordbox:Enabled`
turns it off.

## Development

Building needs the [.NET SDK](https://dotnet.microsoft.com/download), version
pinned in `global.json`, and [Node.js](https://nodejs.org/) 22 or newer for the
frontend. The frontend builds into the backend's `wwwroot`, so build it first:

```
cd src/Flux.Web.Frontend
npm install
npm run build
cd ../..
dotnet run --project src/Flux.App
```

**A build run from source is kept apart from an installed Flux.** It is called
"Flux (dev)", keeps its settings, bridge key and `appsettings.local.json` in
`%APPDATA%\Flux-dev` and its log in `%LOCALAPPDATA%\Flux-dev\logs`, and serves
the page on port 5051. Both can run at once, but only one can stream to the
bridge, and a development build has to be paired once on its own. An
`appsettings.local.json` beside `src/Flux.App/appsettings.json` works too.

`dotnet run --project src/Flux.App -- --console` prints the log to the terminal
as well.

**Frontend work with hot reload:** keep the backend running and run `npm run
dev` in `src/Flux.Web.Frontend`; Vite proxies the WebSocket through.

**Releases** are drafted by `.github/workflows/release.yml` from a version tag, using
`tools/publish-release.ps1`, which also builds the installer locally. The draft's notes
come from `CHANGELOG.md` through `tools/release-notes.sh`.

### Tests

```
dotnet run --project tests/Flux.Beat.Tests
dotnet run --project tests/Flux.Audio.Tests
dotnet run --project tests/Flux.Midi.Tests
dotnet run --project tests/Flux.Web.Server.Tests
dotnet run --project tests/Flux.Hue.Tests
dotnet run --project tests/Flux.Rekordbox.Tests
dotnet run --project tests/Flux.Rekordbox.ChainFinder.Tests
dotnet run --project tests/Flux.App.Tests
```

The .NET test projects are xunit v3 executables, run directly. Frontend checks,
from `src/Flux.Web.Frontend`:

```
npm run check
npm test
npm run lint    # fails on any warning; CI runs it as a gate
```

### Layout

| Path | Holds |
|---|---|
| `src/Flux.Beat` | Sync sources and their manager, the Link listener, the manual tap source, beat grid, bar anchor and scheduler |
| `src/Flux.Audio` | WASAPI capture, device catalog, level meter, spectrum analyser, beat detector |
| `src/Flux.Audio.Contract` | What audio looks like to the rest of Flux: devices, levels, spectrum frames and band energies |
| `src/Flux.Midi` | Read-only FLX-10 observer: message parsing, deck audibility, cue press as downbeat |
| `src/Flux.Rekordbox` | Read-only rekordbox access: the process, per-version pointer chains, analysis files, and the `rekordbox` sync source |
| `src/Flux.Hue` | Bridge discovery and pairing, entertainment areas, the 50 Hz stream, the light engine and its preview, and the encrypted key store |
| `src/Flux.Web.Server` | WebSocket hub, broadcasters, stage settings, web hosting |
| `src/Flux.Web.Frontend` | The Svelte single-page app |
| `src/Flux.App` | The host executable: window, tray icon, single instance, log file |
| `assets/branding` | The Flux mark as SVG and the script that builds `flux.ico` |
| `tools/publish-release.ps1` | Builds the installer and update feed; the release workflow runs the same script |
| `tools/release-notes.sh` | Turns a version's section of `CHANGELOG.md` into the notes of its release |
| `tools/Flux.Rekordbox.ChainFinder` | Desk tool that finds the pointer chains for a rekordbox version; see `docs/rekordbox-chains.md` |
| `docs/CODING-STANDARDS.md` | The rules new and changed code follows |
| `docs/light-engine.md` | How the lights are worked out, and why they do what they do |
| `docs/protocol.md` | The WebSocket wire contract; where it and anything else disagree, it wins |
| `docs/rekordbox-chains.md` | The chain table's rules, format and per-version evidence |
| `docs/rekordbox-anlz.md` | The analysis-file layout Flux reads, checked against a real library |
| `docs/stage-trail.md` | How the visualizer's afterimage relates to the scene Flux reimplements |
| `docs/audio-constants.md` | Every number audio beat detection runs on, and where it came from |

## License

MIT, see `LICENSE`.
