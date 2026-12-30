# Coding standards

What good code looks like in Flux. The rules here are the ones that need judgment: each is short,
says why in one line, and names what checks it. Mechanical rules are not written out here. They
live in config. The build enforces the ones at `warning` or `error`. A rule at `suggestion` only
reports, until the change that brings its count to zero raises it (section 6):

- `.editorconfig`: layout and C# style
- `Directory.Build.props`: nullable, analysis level, style in the build
- `CodeMetricsConfig.txt`: the complexity limit
- `src/Flux.Web.Frontend/tsconfig.json`: TypeScript strictness
- `src/Flux.Web.Frontend/eslint.config.js`: frontend lint

The rules apply to new and changed lines. Existing code is brought up to them by refactor PRs of
their own, one at a time, never as a drive-by rewrite inside an unrelated change.
`CLAUDE.md` comes first. Where a rule here conflicts with it, `CLAUDE.md` wins.

## 0. What stays as it is

Some text looks like it could be tidied, but it must not be. A plausible "improvement" to it breaks
something nobody would notice in a review.

| What | Why | Checked by |
|---|---|---|
| Tuned numbers carried across from the scene: the palettes in `LightPalette.cs`, the separation, attempts, transition rate, pulse and strobe values in `LightSettings.cs`, `HuePicker.cs`, `BeatPulse.cs` and `StrobeFlash.cs`, and every constant in `AudioConstants.cs` that `docs/audio-constants.md` does not call Flux's own | Somebody arrived at them by listening. A re-derived value looks reasonable and quietly regresses the room (`CLAUDE.md`) | `docs/audio-constants.md`, the beat and light tests, review |
| Entries in `src/Flux.Rekordbox/chains.json` | Each one is keyed to one exact rekordbox build and was checked against it | `docs/rekordbox-chains.md`, `RekordboxChainsTests` |
| Message names, field names and their meaning on the WebSocket | `docs/protocol.md` is the contract. A change bumps the protocol version when an existing client could misread it | `WireFormatTests`, review |
| `packages.lock.json` and `package-lock.json` | Restored with `--locked-mode` / `npm ci`. A package change commits its lock file in the same change | CI |
| `Directory.Build.targets` (the WebView2 WPF drop) | Without it, `-warnaserror` fails on MSB3277 | CI build |

No rule below is a reason to edit these.

## 1. Cross-cutting

**C1. Comments say why, never when.** A comment carries what the code cannot show: the constraint,
the measurement behind a number, the thread a method runs on, or the reason a simpler way fails.
History belongs in git and the PR: what the code used to do, which phase added it, what a plan or a
private note said. *Why: a comment that narrates the past is wrong the day the code changes, and a
reader cannot follow a pointer to notes that are not in the repo.*
- Keep the house register: a type's summary argues the design decision the code cannot show. Keep
  it short: a member's comment is at most about 6 lines, a type's summary at most about 15. A longer
  argument goes into `docs/`, with a pointer to it.
- Say where a tuned number comes from: carried across from the scene, or Flux's own and open to
  argument (`CLAUDE.md`).
- No "Phase N", no "no longer", "used to" or "until now", no "the plan" or "the findings". Issue
  numbers only where a reader must follow the link, at the end of a sentence, never as a label.
- No `TODO` without an issue.
- Bad: `// Phase 3 puts bridge pairing on this socket, so tighten this first.`
- Good: `// Loopback is trusted only on our own port: any local process can serve a page.`
- Checked by: review (`/code-review`, the `comment-cleanup` skill).

**C2. Names say what a thing is, and can be found with grep.**
- C#: PascalCase for types and members, camelCase for locals and parameters. Fields are camelCase
  without a prefix and are read as `this.field`. Interfaces start with `I`. Every method that
  returns a task ends in `Async`.
- TypeScript: camelCase, PascalCase for types and components. The wire names are the ones in
  `docs/protocol.md`.
- Test names are sentences about behaviour (`RefusesTheSameVersionTwice`).
- No abbreviations a newcomer would have to guess. No name that says which change added it.
- *Why: agents and people find code by searching for it, and a unique, plain name is the index.*
- Checked by: `.editorconfig` naming rules for types, members and the `I` prefix (at suggestion).
  Fields, locals, parameters and the `Async` suffix by review.

**C3. Size: a function fits on a screen.** About 60 lines, a cyclomatic complexity of 15 or less,
and nesting at most 3 deep. Past that, split by step and name the steps. A class past a few hundred
lines, or a component past about 300, is a sign to split it by responsibility. These are warnings,
not gates. A flat dispatcher (one `case` per message, each a call) may be longer.
*Why: a long method mixes steps a reader has to tell apart, and it is where an edit lands in the
wrong branch.*
- Checked by: CA1502 (15, at suggestion), ESLint `complexity` 15, `max-depth` 3 and
  `max-lines-per-function` 60. Nesting in C# by review.

**C4. No silent errors.** Every caught exception is handled, logged with what failed, or ignored
with a comment inside the block that says why (`// The host is stopping: nothing to answer.`).
Every background task and every dedicated thread has a top-level catch that logs. A failure leaves
Flux in a state the page can show: the stream stopped, the source waiting, the device gone.
*Why: an exception in a task nobody awaits disappears, and the page waits forever.*
- Checked by: review. Empty catches are commented today, keep it that way.

**C5. Validate at the boundary, trust inside.** Boundaries are where data comes from outside:
- WebSocket messages and HTTP requests
- settings files and `appsettings.json` (options validators)
- device data: WASAPI buffers, MIDI messages, Link packets
- rekordbox's memory and ANLZ files
- bridge responses

Inside, nullable annotations and types are the contract. Do not re-check what the caller already
guarantees, and do not handle cases that cannot happen. *Why: defensive checks for impossible states
hide where the real check lives and add branches nobody tests.*
- Good: `Frames.TryReadSubscribe(envelope.Data, out ...)` at the socket, plain parameters after it.
- Bad: `if (frame is null) return;` three calls below a method that cannot pass null.

**C6. No speculative abstraction.** No interface, base class, option or extension point until a
second caller or a test needs it. Flux's interfaces exist as seams for tests (`IMonotonicClock`,
`IHueBridgeClient`, `IProcessMemory`) or between projects (`Flux.Audio.Contract`), and a new one
needs one of those reasons. *Why: an abstraction with one implementation is indirection a reader
pays for and nobody uses.*

**C7. Search before adding.** Before writing a helper, a fake, a settings store or a frame builder,
`git grep` for an existing one and use or extend it. *Why: near-copies drift apart.* The JSON
settings stores share `JsonSettingsStore<T>` in `Flux.Beat`, which takes how a failed write
behaves as a parameter.

**C8. Tests.**
- New behaviour comes with a test that fails without it.
- Pure logic is unit-tested: parsers, the grid, the detector, the engine, the protocol frames.
- Device and OS plumbing is verified by use, and the PR's "Tested" section says what was seen.
- A test that seems wrong is reported in the PR or the reply, not bent to pass.
- Product code never detects or special-cases a test.
- A skip because a local recording or a running rekordbox is missing is intended (`CLAUDE.md`).

*Why: a test changed to match the code proves nothing.* Checked by: CI runs every suite, review.

**C9. Dependencies.** Versions are pinned exactly (csproj, `package.json`) and the lock files are
committed. A new package needs a reason in the PR: what it does that the BCL or a few lines cannot.
An analyzer package is first counted on a branch of its own. *Why: every package is code Flux ships or
builds with and has to trust.*

**C10. Layout.** `.editorconfig` holds the layout: 2 spaces, CRLF for C# and MSBuild, LF for the
frontend, UTF-8 without a BOM, a final newline. Lines are at most about 120 characters (positional
records and test data may run longer). No formatter runs over existing code. After C# edits, run
`dotnet format style --severity warn --verbosity quiet` on the changed project (`CLAUDE.md`).
Prose on disk uses " - " or a colon, never an em dash. *Why: a mass reformat breaks `git blame` and
every open branch.*

## 2. C# (.NET 10)

**N1. Async.**
- No `async void`, except an event handler or override that the framework calls. Whatever it
  awaits catches and logs (`MainWindow.OnLoad` awaits `ShowPageAsync`, which does).
- No `.Result`, `.Wait()` or `GetAwaiter().GetResult()`, except at the STA boundary in
  `Program.Main`, where nothing else is possible: the start inside `Task.Run`, and `StopHost`, which
  must wait on the thread that holds the single-instance session.
- Every async method that can wait takes a `CancellationToken` and passes it on (CA2016).
- Periodic loops use `PeriodicTimer`.
- A fire-and-forget task goes through one method that awaits it and logs any exception. It is
  never a bare `_ = SomethingAsync()` or `Task.Run(...)` whose exceptions are unobserved.
- `CancellationTokenSource.CancelAsync()` inside async code (CA1849).

*Why: unobserved exceptions vanish, and a blocked wait on the UI thread freezes the window.*
Checked by: CA1849 (warning), CA2016 (suggestion), review.

**N2. ConfigureAwait is a convention, not a rule.** CA2007 is off.
- Code that runs on the WinForms UI thread (`Flux.App`'s window and shell) never uses
  `ConfigureAwait(false)`, because its continuation must come back to that thread. It writes
  `ConfigureAwait(true)`, as `MainWindow` does, or nothing.
- The library projects use `ConfigureAwait(false)` today (116 of 126 awaits). A new await in them
  follows the file it is in.

*Why: the process has a UI SynchronizationContext. A library continuation queued onto it for no
reason waits behind the window's work.*

**N3. Nullable.** Nullable is on everywhere, and its warnings are errors. The null-forgiving `!`
needs a comment that says why the value cannot be null there. *Why: `!` turns the compiler's proof
into a promise.* Checked by: `Directory.Build.props`.

**N4. Exceptions.**
- Catch what you can handle, by type.
- `catch (Exception)` is allowed in two places only: at the top of a task, thread or loop, with a
  log line, or with a `when` filter that names the types.
- Rethrow with `throw;`.
- A domain exception (`HueBridgeException`) carries a message the page can show as it is.

*Why: a broad catch in the middle of the code turns a bug into a wrong state.* Checked by: review.

**N5. Logging.**
- Message templates with named holes, never interpolation.
- A log call on a per-frame or per-message path (P1) uses a `[LoggerMessage]` method, or is a
  rate-limited state change. Elsewhere the extension methods are fine.
- Never log the bridge's application key or client key.

*Why: on hot paths, interpolation and boxing allocate at frame rate.* Checked by: CA1848
(suggestion), review.

**N6. Disposal.** Whoever creates a disposable owns it and disposes it: `using` declarations for
locals, `Dispose` for fields (token sources, sockets, streams, timers). A type that owns
disposables is `IDisposable` and `sealed`. *Why: a socket or DTLS session that is never closed
holds the bridge's one entertainment slot.* Checked by: CA2000, CA2213, CA2025 (warning; at
suggestion in tests, which build fakes and hosts per case), CA1001 (suggestion).

**N7. Threads, locks and state.**
- No static mutable state.
- New lock objects are `System.Threading.Lock` (IDE0330).
- A lock is held only for a copy or a field update: never across an `await`, I/O, logging or a
  call into another component.
- A dedicated `Thread` is only for a paced loop (spectrum, beat scheduler, light stream). Anything
  else is a task.
- Values shared between threads are immutable records, published whole.

*Why: a lock held across work is a stall on whichever thread waits for it, and two of those
threads run the beat.*

**N8. P/Invoke.**
- New declarations use `[LibraryImport]` on a `static partial` method (SYSLIB1054), with
  `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` (CA5392).
- Handles are `SafeHandle` types.
- Every result that can fail is checked: `SetLastError` plus `Marshal.GetLastPInvokeError()`
  (CA1806).
- Reading another process is read-only, and every pointer read is validated before it is followed
  (`PointerChain`).

*Why: interop errors surface as wrong numbers, not exceptions.*

**N9. Types.**
- Classes are `sealed` (all of them are today) and `internal` unless another project needs them.
  Tests reach internals through `InternalsVisibleTo`.
- Data is a `record`. A value made per frame is a `readonly record struct`.
- Types are spelled out instead of `var` (`.editorconfig`), with `new T()` on both sides. This is
  the house style. IDE0090 does not apply.

## 3. Svelte 5 and TypeScript

**W1. Types are strict, and `any` stays out.** `tsconfig.json` has `strict` and
`exactOptionalPropertyTypes`. Never use `any`. Use `as` only to narrow a DOM type
(`event.currentTarget as HTMLInputElement`) and never on data from outside (W4). Imports carry the
`.ts` extension so `node --test` runs the same files. *Why: svelte-check is the frontend's only type
gate (`CLAUDE.md`).* Checked by: `npm run check`, ESLint `no-unsafe-*`.

**W2. Runes.**
- `$state` only for values the UI renders. `$state.raw` for large data that is replaced whole
  (spectra, waveforms).
- A computed value is `$derived` / `$derived.by`, never an `$effect` that writes state.
- `$effect` is the escape hatch for the outside world: canvas drawing, timers, focus, DOM APIs. An
  effect that has to write state says why in a comment.
- Every `{#each}` is keyed by an identity (`(area.id)`), never by the index.
- Props are typed with `interface Props` and `const { ... }: Props = $props()`.

*Why: an effect that writes state runs one update behind and can loop.* Checked by:
`eslint-plugin-svelte`, review.

**W3. Logic lives in `lib/*.ts`, components stay thin.** Arithmetic, state machines, message
handling and the maths of drawing go into plain TypeScript modules that `node --test` reaches. A
component wires them to the DOM. *Why: there is no component test harness, so logic inside a
component or an effect is untested logic.* Today the canvas draw loops and `flux.svelte.ts`
`apply` are the counter-examples.

**W4. Wire data is decoded, not cast.** A message from the socket or `/api/track` passes through
one decoding function per message type in `lib/`, which checks the shape it relies on. It is never
cast with `message.data as T`. *Why: the server and a stale page can disagree on a version, and a
cast turns that into `undefined` deep in a component.*

**W5. Lint and tests.**
- `npm run lint` (ESLint: `recommended`, typescript-eslint `recommendedTypeChecked`,
  eslint-plugin-svelte `recommended`, and the size rules of C3) runs with `--max-warnings 0`, so a
  warning fails it. CI runs it as a gate.
- `npm run check` and `npm test` must pass.
- Each new `lib` module gets a `*.test.ts` beside it.

## 4. Project rules

**P1. The per-frame paths do not allocate, log or wait.** These run at audio or frame rate:
- `AudioCaptureSession.OnDataAvailable`, on WASAPI's thread
- `SpectrumAnalyzer.Run` / `TryAnalyze`
- `AudioBeatDetector.Observe`
- `BeatScheduler.Run`
- `BandDynamics.Observe`
- `LightEngine.Render`
- `HueStreamService.Pump`
- the broadcasters' per-tick code
- the frontend's canvas draw loops

In them there are:
- no heap allocation: no `new` of a class or array, no closure, no LINQ, no string formatting, no
  boxing, no `params`
- no logging, except a rate-limited state change
- no I/O and no `await`
- no lock held beyond a copy
- no exceptions used for control flow

Buffers are allocated once and grow only when the shape changes (the light count, the device
format). Per-frame values are `readonly record struct`; `SpectrumFrame`, a `sealed record` made
per frame in `TryAnalyze`, is the current counter-example. Outside these paths, do not optimize what
has not been measured. *Why: a stall here is a late beat or a light frame the room sees.*
- Bad: `lights.Select(l => l.Level).Max()` in `Render`.
- Good: a `for` loop over a preallocated array.
- Checked by: review, CA1848.

**P2. Handing work between threads.** A real-time thread hands work on in one of three ways:
- a copy into a preallocated buffer (`MonoRingBuffer`)
- a bounded `Channel<T>` with `BoundedChannelFullMode.DropOldest`, as the recorders, the beat
  broadcaster and the socket queues do
- an immutable snapshot published by reference

It never calls into code that can block on another thread's work. Hue, MIDI, rekordbox, the socket
and disk I/O never run on the capture, scheduler or stream threads. *Why: the slowest consumer must
not set the pace of the beat.*

**P3. Tuned numbers.** A carried-across value is copied unchanged and says so where it is declared.
A value Flux arrived at by reasoning says that too, and it is the first to move when the room looks
wrong. A constant in `AudioConstants` without a derivation in `docs/audio-constants.md` is not done.
*Why: see `CLAUDE.md`. A plausible replacement regresses what was tuned by ear.*

**P4. The LAN web server.**
- **Binding.** Flux listens on `Web:BindAddress` (`0.0.0.0` by default, since phones in the room
  are the point) and on one port. Nothing opens a second listener.
- **The gate.** `RequestGate` is the first middleware, so every request passes three checks
  before anything answers it:
  - The `Host` header must name Flux itself: `localhost`, a loopback address, or one of the
    machine's own addresses or names on the configured port. This is the defence against DNS
    rebinding, where a web page's own name points at Flux.
  - When an `Origin` header is present, it must be Flux's own origin. Loopback counts only on the
    Vite dev port. The same-origin policy does not cover WebSockets, so this check has to.
  - A request from another device must carry the page key (`PageKey`) as a cookie, which the QR
    code's address hands over. A request from this PC's loopback address needs none.
- **Commands that change state.** These are pairing, forgetting, area, settings, strobe and
  update. Each is listed in `docs/protocol.md`, is accepted only on a connection that passed the
  gate, and answers a refusal instead of dropping it. Every device that scanned the code is equally
  trusted, so nothing new may assume a client is more trusted than the gate makes it.
- **Input.** Client input is bounded (`Frames.MaxInboundBytes`), read into a buffer that is
  reused, and parsed with `Frames.TryRead*`. Bad input gets an `error` frame and never throws.
  Nothing allocates in proportion to what a client sends.
- **HTTP.** HTTP endpoints only read. A change of state goes over the socket.

*Why: the socket is reachable by every device on the LAN and by every page the DJ's browser
opens.* Checked by: `RequestGateTests`, `PhoneAccessTests`, `SocketHubTests`, review.

**P5. Devices and other processes.** The Hue bridge (HTTP and DTLS), MIDI (WinRT), Link (UDP) and
rekordbox (process memory and ANLZ files) are reached on their own tasks or threads, with a
timeout and cancellation. A device that goes away is a state on the wire (waiting, failed,
reconnecting with backoff), not an exception that escapes. *Why: hardware disappears mid-set, and
Flux must keep lighting the room with what is left.*

**P6. Settings on disk.**
- An unreadable settings file means defaults plus a warning in the log, never a failed start.
- A write goes to a temporary file and is moved over the old one (`File.Move(..., overwrite:
  true)`, as `DpapiCredentialStore` does). It is never `File.WriteAllText` over the only copy.
- A failed write is logged and answered, never thrown into a fire-and-forget task.

*Why: a crash mid-write must cost at most the change being made.*

## 5. For agents

Claude and other agents follow everything above, and these points in particular:

- **Do what was asked, no more.** No extra features, options, abstractions or refactors of code
  the task did not need to touch. No new comments or doc comments on lines you did not change.
  Clean-up happens in refactor PRs of its own.
- **No error handling for impossible cases.** Validate at the boundaries (C5), and trust the types
  inside.
- **Search first** (C7). `git grep` for an existing helper, fake, frame builder or store before
  writing one.
- **Tests:** do not edit an expectation to make a test pass unless the requirement changed. A test
  that looks wrong is reported, not worked around. Never special-case test inputs, skip a test or
  delete one to get green.
- **Never re-derive a tuned number** (section 0, P3), however reasonable the new one looks.
- **Comments** follow C1. They never describe the change you are making ("now", "no longer",
  "added for"). That goes in the PR body.
- **Done means run.** After C# edits run `dotnet format style`, then the build, then the test
  projects. For the frontend run `npm run check`, `npm test` and `npm run lint`. Report the actual
  results (`CLAUDE.md`, "Building and testing").

## 6. Tools

| Tool | What it enforces | Run |
|---|---|---|
| `Directory.Build.props` | `Nullable` on, nullable warnings as errors. `AnalysisLevel` pinned to `10-default`, so an SDK upgrade adds no rules. `EnforceCodeStyleInBuild`, so the `.editorconfig` warnings (IDE0005, file-scoped namespaces) are build warnings, errors in CI | `dotnet build` |
| `.editorconfig` | Layout, C# style, naming, and the rules adopted beyond the default set. At warning: CA2000, CA2213, CA2025, CA1849 (the four at suggestion in tests), CA1806, CA5392, SYSLIB1054, IDE0052. At suggestion: CA1502, CA1848, CA1001, CA2016, IDE0051. CA2007 is off | the IDE; `dotnet format style --severity warn --verbosity quiet` |
| `CodeMetricsConfig.txt` | CA1502's limit: cyclomatic complexity 15 | build |
| `tsconfig.json` | `strict`, `exactOptionalPropertyTypes`, `noUncheckedIndexedAccess`, `noImplicitOverride`, unused locals and parameters | `npm run check` |
| `eslint.config.js` | Recommended plus type-checked rules, the Svelte rules, and the C3 size rules, all as warnings | `npm run lint` |
| CI (`.github/workflows/ci.yml`) | `npm run check`, `npm test`, `npm run lint` (a gate: no warnings), the frontend build, `dotnet restore --locked-mode`, `dotnet format whitespace --verify-no-changes`, `dotnet build -warnaserror`, every test project | on every PR |

**Adopting a rule.** A new analyzer rule enters `.editorconfig` at `suggestion`, so it shows in the
IDE and as info in a build, never as a CI failure. The PR that brings its count to zero raises it
to `warning`, and from then on CI holds it there. An ESLint warning fails CI at once, so an ESLint
rule is added only with its count at zero. To count the info-level findings of one project, build
it with a SARIF log:
`dotnet build src/Flux.Hue --no-incremental -p:ErrorLog=hue.sarif%2Cversion=2.1`.

Not used: a third-party analyzer package or Prettier. Adding one is a decision of its own, made
after a count on a branch.

## Sources

- .NET code analysis configuration (`AnalysisLevel`, `EnforceCodeStyleInBuild`, severities):
  https://learn.microsoft.com/dotnet/fundamentals/code-analysis/configuration-options
- CA1502 and `CodeMetricsConfig.txt`:
  https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/ca1502
- ConfigureAwait FAQ (Stephen Toub): https://devblogs.microsoft.com/dotnet/configureawait-faq/
- ASP.NET Core async guidance (David Fowler):
  https://github.com/davidfowl/AspNetCoreDiagnosticScenarios/blob/master/AsyncGuidance.md
- High-performance logging (`[LoggerMessage]`):
  https://learn.microsoft.com/dotnet/core/extensions/high-performance-logging
- P/Invoke source generation (`LibraryImport`):
  https://learn.microsoft.com/dotnet/standard/native-interop/pinvoke-source-generation
- Host filtering and WebSocket origins in ASP.NET Core:
  https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/host-filtering,
  https://learn.microsoft.com/aspnet/core/fundamentals/websockets
- DNS rebinding defence for local servers (MCP transport security):
  https://modelcontextprotocol.io/specification/2025-06-18/basic/transports
- Svelte 5 runes (`$derived`, `$effect`, `$props`): https://svelte.dev/docs/svelte/what-are-runes
- typescript-eslint shared configs: https://typescript-eslint.io/users/configs
- eslint-plugin-svelte: https://sveltejs.github.io/eslint-plugin-svelte/
- Claude Code best practices and prompting guidance (overeagerness, tests):
  https://code.claude.com/docs/en/best-practices,
  https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/claude-prompting-best-practices
