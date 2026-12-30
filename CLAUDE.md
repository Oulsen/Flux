# Flux - agent notes

Flux drives lights from music, built in phases. `README.md` says what works
right now; `docs/protocol.md` is the WebSocket wire contract and wins over any
other description of a message, including code comments;
`docs/audio-constants.md` is the audit trail for every number audio beat
detection runs on, and a constant in `AudioConstants` without a derivation
there is not checkable by anyone. `docs/rekordbox-chains.md` is the same for
`src/Flux.Rekordbox/chains.json`: an entry is keyed to one exact rekordbox
version, is never reused for a nearby one, and goes in only after the checks
listed there. `docs/rekordbox-anlz.md` is where the analysis-file layout was held
against a real library; what it found there beyond the published notes (signed
beat times, phrases unmasked on disk) is what the readers rely on.

That audit trail is scoped to audio beat detection and does not cover the light
engine, which is deliberate rather than an omission: the light engine's tuned
numbers were not derived, they were carried across. Eight palettes as hue
degrees, the 0.12 hue separation, 50 attempts at meeting it, the
5.0-per-second transition rate, the 240 ms default pulse and the strobe's
quarter-cycle flash all come from the
scene this project reimplements, and each is documented where it is declared -
`src/Flux.Hue/LightPalette.cs`, `LightSettings.cs`, `HuePicker.cs`, `BeatPulse.cs` and
`StrobeFlash.cs`, with the longer arguments in `docs/light-engine.md`. How
long a bar is is not among them: it is `Beat:Quantum`, which predates the light
engine and is Flux's own, and the engine takes its bar count from the beat grid,
which reads it, rather than restating four.
The standing rule for the carried-across material is that structure gets
rewritten while values somebody arrived at by listening get copied unchanged,
so do not re-derive one from colour theory or from a fresh reading of the
hardware: a plausible replacement would look entirely reasonable and would
quietly regress something already tuned by ear. Where the code departs from the
scene it says so and says why, and those departures are the parts open to
argument.

**Not every number in the light engine is carried across, and the difference
matters more than the numbers do.** The scene drove colour sections by index and
never compared one frequency band against another, so everything in
`src/Flux.Hue/BandDynamics.cs` is Flux's own and has no ancestor to be faithful
to - the per-band and per-room reference windows, the transient ratio, the kick
presence ramp, the sub-band punch and the kick's attack that size the pulse, the section energy that
scales it, the hi-hat and kick hit detectors, the swell a break follows - as are the heard
kick's size and when the grid counts as gone (`HeardKicks.cs`), `ShimmerShare`, `MinimumLitFraction`,
`StrobeStaleBeats` (in `StrobeFlash.cs`), the two beat accents and the return to full in silence (`BeatPulse.cs`),
the sparkle (`Sparkles.cs`), every number of the section detector and of what a
breakdown, buildup, full part and phrase hit do (`SectionDetector.cs`,
`SectionLook.cs`), every number of the movements across the room
(`RoomMovement.cs`) and what each `LightMovement` changes of them, when a heard section
changes the colour (`SectionColors.cs`), which beats the snare is expected on and what its
lights do (`SnareBeats.cs`, `SnareAccents.cs`), how the room follows the loudness of a
passage (`PassageLevel.cs`), the break follow and wave (`ContourShare`,
`SwellBase`, `WaveWidth`) and the lift smoothing in `BreakFollow.cs`, the hat, sub and snare
bands (`HatLowHz`, `HatHighHz`, `SubLowHz`, `SubHighHz`, `SnareLowHz`, `SnareHighHz`) in
`AudioConstants.cs`, which the beat detector never reads, and the six
stand-in lights in `LightPreview.cs`. The stage's afterimage trail in
`src/Flux.Web.Frontend/src/lib/scene.ts` is Flux's own too: the scene's trail
ran to nearly ten seconds and was cut to one by looking, and the copy count and
opacity beside it were reasoned about. These are the
opposite case to the palette: they were reasoned about rather than listened to,
they are the first things to move when the room looks wrong, and each says so
where it is declared. Treating them as carried-across material would protect
numbers nobody has ever heard.

## Building and testing

- The build is two steps in a fixed order: `npm run build` in
  `src/Flux.Web.Frontend` writes the SPA into `src/Flux.Web.Server/wwwroot`,
  then the .NET build copies it along. After frontend changes, rebuild both.
- Solution-level `dotnet test` currently reports zero tests (xunit v3 on
  Microsoft.Testing.Platform). Run the test projects directly instead:
  `dotnet run --project tests/Flux.Beat.Tests`,
  `dotnet run --project tests/Flux.Audio.Tests`,
  `dotnet run --project tests/Flux.Midi.Tests`,
  `dotnet run --project tests/Flux.Web.Server.Tests`,
  `dotnet run --project tests/Flux.Hue.Tests`,
  `dotnet run --project tests/Flux.Rekordbox.Tests`,
  `dotnet run --project tests/Flux.Rekordbox.ChainFinder.Tests` and
  `dotnet run --project tests/Flux.App.Tests`.
- Frontend checks, from `src/Flux.Web.Frontend`: `npm run check`
  (svelte-check) and `npm test` (node --test). Both must pass; `npm run check`
  is the frontend's only type gate.
- Some audio tests skip rather than fail when they find no local recording,
  and that is the intended state: they replay a capture of real music, which
  is several megabytes of somebody's music and deliberately not committed.
  A skip there is not a broken suite. Recordings are made by running with
  `Audio:RecordAudioPath` and `Audio:RecordFramesPath` set, and a new take
  needs a new filename, since both recorders truncate. The light engine's
  replay test skips the same way unless `FLUX_REPLAY_FRAMES` names a frames
  recording.
- The light engine's golden-frame tests (`tests/Flux.Hue.Tests/Golden/`) fail
  on any change to what the lights do. A change that should not alter the room
  must leave them passing. A change meant to alter it regenerates them with
  `FLUX_UPDATE_GOLDEN=1` set while running `tests/Flux.Hue.Tests`, and commits
  the new files with it, so the changed frames are reviewed in its diff.
- `Flux.App` is a window application. Built from source it runs as "Flux (dev)",
  apart from an installed Flux (`FluxEdition`): its log is in
  `%LOCALAPPDATA%\Flux-dev\logs`, its settings in `%APPDATA%\Flux-dev`, its page on
  port 5051. `--console` (after `--` under `dotnet run`) prints the log to the
  terminal too. One copy of each edition runs per Windows session: a second
  launch shows the first one's window and exits with code 0 at once, which looks
  like a start that quietly died. Check `tasklist` for a running `Flux.exe`
  before reading anything into that, and note the installed copy is a
  `Flux.exe` too. The window's DevTools (F12) exist only in a
  Debug build; for inspecting the page in a Release build, open it in a browser.
- After C# edits are complete, run
  `dotnet format style --severity warn --verbosity quiet` (this repo opts in;
  it strips unused usings), then build, then run the tests.
- After frontend edits, `npm run lint` too. It fails on any warning
  (`--max-warnings 0`), and CI runs it as a gate.
- `.github/workflows/ci.yml` runs all of the above on every pull request, and
  adds five rules the local commands do not enforce: the restore is
  `--locked-mode`, so a changed package reference needs its `packages.lock.json`
  committed in the same change; `dotnet format whitespace --verify-no-changes`
  must pass, so no BOM or stray whitespace; the build is `-warnaserror`;
  `bash tests/release-notes.sh` must pass, so the changelog can become notes; and the
  run fails if the frontend build did not leave an `index.html` in
  `src/Flux.Web.Server/wwwroot`.

## Conventions

- Everything committed is written as if the repo were already public: commit
  messages, branch names, PR bodies, comments, docs. No internal chatter, no
  jokes on disk.
- The GitHub issues are the roadmap and the only to-do list. Work found along the
  way becomes an issue once the user agrees; a defect in something not released
  yet is simply fixed. After the merge into `develop` the issue is closed by hand
  with "Fixed in #N." or "Done in #N.".
- Issue titles are plain language with a prefix, and carry the matching label:
  `(FEATURE)` something Flux lets you do, `(BUG)`, `(DEV)` our own tools, tests,
  docs and reviews, `(ANALYSIS) ...?` an idea that needs research first, phrased
  as a question and ending in a decision. Milestones are versions, plus `Later`
  for planned work without one.
- Issue bodies: "What it adds" / "What goes wrong" / "The question" in plain
  words, "Who notices it" (left out when only a developer does), "Done when" (a
  checklist), "Technical notes" (short, with the test group; long details in a
  collapsed `<details>` block) and "Related". The test group says what the check
  by hand needs: A nothing, B the Flux window or a phone, C the lights in the room
  or rekordbox on screen, D the FLX-10. Issues that touch one area share a PR, with
  a `Refs #N` for each.
- `CHANGELOG.md` holds what the people who use Flux notice, one `## vX.Y.Z` section per
  version, newest first. The PR that finishes an issue adds the issue's exact title there
  as a bullet, features before bugs, and no `(DEV)` or `(ANALYSIS)`. A noticeable change
  without an issue gets a bullet of its own in the same form. The first PR after a release
  opens the next version's section. The section becomes the release's notes
  (`tools/release-notes.sh`, checked by `bash tests/release-notes.sh`).
- Commit messages: imperative mood, specific about what changed.
- Branches: `type/short-description`, lowercase. Every change reaches
  `develop` through a PR, squash-merged; the PR body becomes the commit
  message, so write it as one. `develop` is not the default branch, so open
  each PR with `--base develop` and write `Refs #N`, not `Fixes #N`: a
  closing keyword does nothing outside the default branch.
- Every PR: `/pr`, then `/code-review` on the opened PR (Claude Code's built-in
  review), so the whole diff is read before the merge. Findings
  are fixed as new commits on the PR or named in its description, and Claude
  checks the fixes itself, with no second review pass. Then, before the merge,
  the PR's final state is tried by hand: the dev build started from the branch
  and the change checked in the Flux window (and on a phone where the change is
  about one), with what was seen written into the PR's "Tested" section. A
  docs-only PR skips that and gets no review agent: Claude reads it for
  consistency and correctness instead. The user merges. The release PR `develop` to `main` gets one final `/code-review`
  before `main` is moved.
- `main` holds releases and is the default branch. A release moves `main`
  forward to `develop`'s tip with `git push origin <commit>:main`, which only
  a fast-forward passes, so `main` and `develop` are the same commit after a
  release.
- A patch to the released version, for a correction that should not wait for
  the next release: a `patch/short-description` branch from `main`, a PR into
  `main` (a merge commit, the only method there), then right after the merge a
  `sync/short-description` branch from `develop` with
  `git merge --no-ff origin/main`, never a squash or a PR, which `develop` is
  moved forward to with `git push origin <commit>:develop`. When `develop` has
  nothing beyond the old `main`, skip the sync branch and move `develop` to
  `main` directly. Either way `develop` contains `main`, so the next release
  still fast-forwards. A docs-only patch keeps the version; one that changes
  the app bumps the patch number and is released from `main` like any other
  version.
- Releasing, in order:
  1. Try the installer from `develop`'s tip. Either run
     `pwsh tools/publish-release.ps1` and then `releases\Flux-win-Setup.exe`, or push
     a test tag `vX.Y.Z-test1`, which CI turns into a prerelease draft. Delete a test
     draft and its tag afterwards.
  2. Open a release PR from `develop` to `main`, then move `main` with
     `git fetch origin && git push origin <develop tip>:main`. GitHub then
     counts the release PR as merged, and the 0.6.1 release showed what follows
     from that: with "Automatically delete head branches" on, it deleted
     `develop`, because the maintainer bypasses the `develop` ruleset. So that
     setting stays off, and the rulesets `develop stays` and `main stays` have no
     bypass at all: nobody can delete either branch or force-push it, while
     fast-forward pushes go through. To really delete one, change that ruleset
     first. Feature branches are deleted by hand after their merge.
  3. Tag that commit `git tag -a vX.Y.Z -m vX.Y.Z` and push the tag.
     `.github/workflows/release.yml` refuses a tag that is lightweight, not on
     `main`, or different from `<Version>`. It drafts the release with
     `Setup.exe` and the update feed attached.
  4. Install the draft's `Setup.exe`. Edit its notes, which come from `CHANGELOG.md`: the
     first line has to be replaced and the highlights are a draft, to be put in the words
     of the people who use Flux. Then publish it. Installed copies only see published
     releases.
  A published version is used up: Velopack offers updates by comparing versions,
  so a number is never reused or lowered.
- New and changed code follows `docs/CODING-STANDARDS.md`: the judgment rules,
  with the mechanical ones in `.editorconfig`, `Directory.Build.props` and
  `eslint.config.js` (an analyzer rule at suggestion only reports until it is
  raised to warning; an ESLint warning fails the lint). Existing code is brought
  up to it by refactor PRs of its own, never by a drive-by rewrite.
- Comments explain why, not what, and never tell history (C1 there). Match the
  existing register: file-level summaries argue the design decision the code
  cannot show.
- Prose on disk uses " - " or a colon, never an em dash.
- The version lives only in `Directory.Build.props`, bumped by hand, one minor
  per completed phase. The frontend `package.json` stays at `0.0.0` on
  purpose.
- When the version bumps, review `README.md` and this file in the same change:
  each bump is a phase completing, which changes what a user can do and what
  an agent needs to know here.
- Any protocol change updates `docs/protocol.md` in the same change, and bumps
  the protocol version when an existing client could misread the change.

## Working notes

If a `.plan/` folder exists locally, it is a gitignored archive: the measurements
and the reasons behind earlier decisions. Search it when a question is about why
something is the way it is. Open work goes into an issue, not in there. It is
intentionally never committed; do not reference its contents in committed text.
