import {
  PROTOCOL_VERSION,
  decodeAudio,
  decodeBeat,
  decodeDevices,
  decodeError,
  decodeHello,
  decodeHue,
  decodeProtocolVersion,
  decodePhone,
  decodePong,
  decodeReplay,
  decodeSpectrum,
  decodeStage,
  decodeState,
  decodeUpdate,
  type AlignmentData,
  type BeatData,
  type DeviceData,
  type DevicesData,
  type EchoData,
  type DiagnosticsData,
  type ErrorData,
  type GridData,
  type HelloData,
  type HueData,
  type HueEngineData,
  type PhoneData,
  type LightData,
  type PreviewData,
  type RawMessage,
  type ReplayData,
  type SourceReportData,
  type SourceState,
  type SpectrumData,
  type StageData,
  type AudioData,
  type StateData,
  type UpdateData,
} from './protocol.ts';
import { BAND_DEFAULT, COLOR_DEFAULT, HUE_SPEED_DEFAULT, LAYOUT_DEFAULT, SHAPE_DEFAULT } from './scene.ts';
import type { ConnectionState } from './socket.ts';
import type { HeldDeck } from './waveform.ts';
import {
  clearsPendingSelection,
  resolvePending,
  resolvePendingFields,
  retiresHeldBeat,
} from './storeLogic.ts';

/**
 * Everything the page knows, which is exactly what the server has told it.
 *
 * There is no client-side derivation of tempo or beat position here, and there
 * should never be: the backend owns the timing, and a page that extrapolated on
 * its own would drift away from the lights it is supposed to be a window onto.
 */
export class FluxStore {
  connection = $state<ConnectionState>('connecting');

  app = $state<string | null>(null);
  protocol = $state<number | null>(null);
  phoneUrl = $state<string | null>(null);
  quantum = $state(4);
  stateHz = $state(20);

  source = $state('link');
  sourceState = $state<SourceState>('waiting');

  /**
   * Every source the build has, whether or not it is the active one.
   *
   * Empty until the first snapshot, and never filled in from a guess: which
   * sources exist is a property of the running server, not of this page, and a
   * selector offering one that is not there would be offering a dead end.
   */
  sources = $state<SourceReportData[]>([]);

  alignment = $state<AlignmentData>({ aligned: false, method: null });

  /**
   * The source the user asked for, until a snapshot says it happened.
   *
   * The server decides what is active, so the control shows this rather than the
   * request itself: a selection can be declined, and a button that moved on the
   * press would then be lying about the state of the machine.
   */
  pendingSource = $state<string | null>(null);

  /**
   * Every audio endpoint Flux can see, and empty until something subscribes.
   *
   * Empty therefore means "not asked for" rather than "none exist", which is why
   * the picker is the thing that subscribes: a list nobody wanted is not a list
   * that came back short.
   */
  devices = $state<DeviceData[]>([]);

  /** The device the user asked for, until a frame shows it selected. */
  pendingDevice = $state<string | null>(null);

  /**
   * The newest analyzer frame, replaced rather than accumulated.
   *
   * Only the newest one is worth holding: the server samples its analyzer rather
   * than queueing from it, so a page that fell behind should catch up to what is
   * being heard now and never work through a backlog of what was.
   *
   * Null means no frame has arrived, which is not the same as silence - it is
   * what an unsubscribed page and a dropped socket both look like. Whatever
   * draws this has to say so rather than render an empty spectrum.
   */
  latestSpectrum = $state<SpectrumData | null>(null);

  grid = $state<GridData | null>(null);
  // Only the grid's own metric starts at a number. Every other counter belongs
  // to whichever source is active, and a zero before the first frame would
  // claim a measurement nobody has made.
  diagnostics = $state<DiagnosticsData>({ reanchorMaxBeats: 0 });

  /**
   * The bridge picture, or null before the first frame has arrived.
   *
   * Null is "not told yet" and never "no bridge": the server sends one of these the
   * moment a socket opens, so null lasts about as long as the handshake. A page that
   * rendered "unpaired" while it was null would flash a pairing screen at somebody
   * whose lights are already running.
   */
  hue = $state<HueData | null>(null);

  /**
   * The light settings this page has asked for and not yet seen come back.
   *
   * Per field rather than a whole record, which is what makes the message safe to send
   * as one. Every control sends all five settings, because that is what the message is,
   * but it composes them from the server's picture with this on top: built from the
   * server's picture alone, a brightness drag carries the palette this page last heard
   * about and quietly undoes one chosen on another phone half a second ago.
   */
  pendingEngine = $state<Partial<HueEngineData>>({});

  /** Non-null exactly while Flux is streaming to a bridge. */
  light = $state<LightData | null>(null);

  /** Whether Flux is getting a dropped stream back. Never true alongside `light`. */
  reopening = $state(false);

  /** The engine's picture while nothing streams. Never non-null alongside `light`. */
  preview = $state<PreviewData | null>(null);

  /**
   * The DJ program's deck and when its frame arrived on this page's clock, so the strip
   * can carry the playhead on between frames. Null while no deck is followed.
   */
  deck = $state<HeldDeck | null>(null);

  /**
   * Whether a newer Flux is waiting. Null until the server says, and a host with no
   * updater never does.
   */
  update = $state<UpdateData | null>(null);

  /**
   * How the stage draws, as the server has it.
   *
   * Seeded with the same defaults the server starts from rather than left null, on the
   * argument `quantum` and `stateHz` already run on: the real frame arrives within a
   * handshake, and a canvas that waited for it would flash an empty window on every
   * load. The server is still the authority - this is only what to draw for the frame
   * or two before it says so.
   */
  stage = $state<StageData>({
    layout: LAYOUT_DEFAULT,
    shape: SHAPE_DEFAULT,
    color: COLOR_DEFAULT,
    bands: BAND_DEFAULT,
    trailMs: 0,
    hueSpeed: HUE_SPEED_DEFAULT,
  });

  /** Where a replayed recording is; null in every normal run. */
  replay = $state<ReplayData | null>(null);

  /** The audio source's beat sensitivity; null until a server with an audio source says. */
  sensitivity = $state<number | null>(null);

  /** The sensitivity this page asked for and has not seen come back, as for the stage. */
  pendingSensitivity = $state<number | null>(null);

  /**
   * The stage settings this page has asked for and not yet seen come back.
   *
   * The same arrangement as `pendingEngine`, for the same reason: every control sends
   * all four fields because that is what the message is, but composed from the server's
   * picture with this on top. Built from the server's picture alone, tapping a shape
   * would carry the band count this page last heard about and undo one chosen on another
   * phone half a second ago.
   */
  pendingStage = $state<Partial<StageData>>({});

  beat = $state<BeatData | null>(null);

  /** Bumped once per beat, so a flash can be retriggered even on a repeat position. */
  beatTick = $state(0);

  latencyMs = $state<number | null>(null);
  lastError = $state<ErrorData | null>(null);

  /**
   * Whether the server speaks a protocol this page was not built for.
   *
   * Worth surfacing rather than muddling through: the fields may have moved, so
   * every number on screen is suspect, and a stale page left open on a phone is
   * exactly how that goes unnoticed.
   */
  get protocolMismatch(): boolean {
    return this.protocol !== null && this.protocol !== PROTOCOL_VERSION;
  }

  /** The position to light up: the beat's own, falling back to the snapshot's. */
  get positionInBar(): number {
    return this.beat?.positionInBar ?? this.grid?.positionInBar ?? 0;
  }

  apply(message: RawMessage): void {
    // The protocol's escalation rule: on a version mismatch the fields may have
    // moved, so nothing is ingested and the stage freezes behind the banner. A
    // hello still passes - it is what clears the mismatch after Flux is rolled
    // back or the page reloads mid-session.
    if (this.protocolMismatch && message.type !== 'hello') {
      return;
    }

    // A payload a decoder rejects is dropped like an unknown type: one malformed
    // frame must not take the page down or leave a half-applied picture.
    switch (message.type) {
      case 'hello':
        return this.applyHello(decodeHello(message.data), decodeProtocolVersion(message.data));
      case 'update':
        return this.applyUpdate(decodeUpdate(message.data));
      case 'state':
        return this.applyState(decodeState(message.data));
      case 'devices':
        return this.applyDevices(decodeDevices(message.data));
      case 'phone':
        return this.applyPhone(decodePhone(message.data));
      case 'audio':
        return this.applyAudio(decodeAudio(message.data));
      case 'replay':
        return this.applyReplay(decodeReplay(message.data));
      case 'stage':
        return this.applyStage(decodeStage(message.data));
      case 'hue':
        return this.applyHue(decodeHue(message.data));
      case 'spectrum':
        return this.applySpectrum(decodeSpectrum(message.data));
      case 'beat':
        return this.applyBeat(decodeBeat(message.data));
      case 'pong':
        return this.applyPong(decodePong(message.data));
      case 'error':
        return this.applyError(decodeError(message.data));
      default:
        // Unknown types are ignored on purpose: it is what lets a newer server
        // add a message without breaking a page left open on a phone.
        return;
    }
  }

  private applyHello(hello: HelloData | null, protocol: number | null): void {
    if (hello === null) {
      this.protocol = protocol ?? this.protocol;
      return;
    }

    this.protocol = hello.protocol;
    this.app = hello.app;
    this.phoneUrl = hello.phoneUrl ?? null;
    this.quantum = hello.quantum;
    this.stateHz = hello.stateHz;
    // Cleared on every greeting: the update frame follows it from a host that has an
    // updater, and a page reconnecting to one that has none should not keep the
    // last host's answer.
    this.update = null;
    // Likewise: only a Flux replaying a recording follows with where it is.
    this.replay = null;
  }

  private applyReplay(replay: ReplayData | null): void {
    if (replay !== null) {
      this.replay = replay;
    }
  }

  private applyUpdate(update: UpdateData | null): void {
    if (update !== null) {
      this.update = update;
    }
  }

  private applyState(state: StateData | null): void {
    if (state === null) {
      return;
    }

    // Read before the assignment below overwrites what it is compared to.
    const sourceChanged = state.source !== this.source;

    this.source = state.source;
    this.sourceState = state.sourceState;
    this.sources = state.sources;
    this.alignment = state.alignment;
    this.grid = state.grid;
    this.light = state.light;
    this.reopening = state.reopening;
    this.preview = state.preview ?? null;
    this.deck = state.deck ? { deck: state.deck, receivedAt: performance.now() } : null;
    this.diagnostics = state.diagnostics;
    this.pendingSource = resolvePending(this.pendingSource, state.source);

    if (retiresHeldBeat(this.beat, state.grid, sourceChanged)) {
      this.beat = null;
    }
  }

  private applyDevices(data: DevicesData | null): void {
    if (data === null) {
      return;
    }

    this.devices = data.devices;

    // Confirmed by the list itself rather than by a reply, because the
    // selection is a property of the server and not the answer to a
    // question. A device that was asked for and could not be opened still
    // comes back selected, labelled failed, which is the useful outcome and
    // must not leave the control spinning.
    const selected = data.devices.find((device) => device.selected)?.id;
    if (selected !== undefined) {
      this.pendingDevice = resolvePending(this.pendingDevice, selected);
    }
  }

  private applyPhone(phone: PhoneData | null): void {
    if (phone !== null) {
      this.phoneUrl = phone.phoneUrl;
    }
  }

  private applyAudio(audio: AudioData | null): void {
    if (audio === null) {
      return;
    }

    this.sensitivity = audio.sensitivity;
    this.pendingSensitivity = resolvePending(this.pendingSensitivity, this.sensitivity);
  }

  private applyStage(stage: StageData | null): void {
    if (stage === null) {
      return;
    }

    // Replaced wholesale rather than merged: the frame is a complete statement of
    // the look, which is exactly what the message that set it was.
    this.stage = stage;
    this.pendingStage = resolvePendingFields(this.pendingStage, stage);
  }

  private applyHue(hue: HueData | null): void {
    if (hue === null) {
      return;
    }

    // Replaced wholesale rather than merged. The frame is a complete snapshot
    // and the server compares it field by field before sending, so anything
    // that arrives is genuinely different from what is held.
    this.hue = hue;
    this.pendingEngine = resolvePendingFields(this.pendingEngine, hue.engine);
  }

  private applySpectrum(spectrum: SpectrumData | null): void {
    // Held as the object it arrived as, because the visualizer tells one
    // frame from the next by identity: a frame that redraws several times
    // must trigger its beat flash exactly once.
    if (spectrum !== null) {
      this.latestSpectrum = spectrum;
    }
  }

  private applyBeat(beat: BeatData | null): void {
    if (beat === null) {
      return;
    }

    this.beat = beat;
    this.beatTick += 1;
  }

  private applyPong(echo: EchoData | null): void {
    if (echo !== null) {
      this.latencyMs = Date.now() - echo.t;
    }
  }

  private applyError(error: ErrorData | null): void {
    if (error === null) {
      return;
    }

    this.lastError = error;

    if (clearsPendingSelection(error.code)) {
      this.clearPending();
    }

    console.warn('Flux rejected a message:', error);
  }

  private clearPending(): void {
    this.pendingSource = null;
    this.pendingDevice = null;
    this.pendingEngine = {};
    this.pendingStage = {};
    this.pendingSensitivity = null;
  }

  /** Called when the socket drops, so nothing on screen claims to be live. */
  disconnected(): void {
    this.latencyMs = null;

    // A request made over a socket that then died may never have arrived, and
    // nothing is coming back to resolve it either way. Leaving the control
    // pending would leave it pending until the page is reloaded.
    this.clearPending();

    // A subscription is a preference held by the connection that is now gone, so
    // the list it filled is gone with it. Keeping the rows would show meters
    // frozen at whatever they read when the socket died.
    this.devices = [];

    // Same argument, and it matters more here: a held frame leaves a spectrum
    // standing on screen that looks exactly like a live one, on a display whose
    // whole job is to say what is being heard right now.
    this.latestSpectrum = null;

    // The page carries a playing deck on between frames, so one held past the last frame
    // would go on counting beats and time for a track nobody can vouch for.
    this.deck = null;

    // A stream Flux may or may not still be running is not a measured frame rate,
    // and this field's whole contract is that a number in it was measured.
    this.light = null;
    this.reopening = false;
    this.preview = null;
    this.replay = null;

    // `hue` is deliberately kept, unlike everything above it. A reconnect brings a
    // fresh frame within a second, the connection badge already marks the whole page
    // as last-known, and the one moment this matters is a phone rejoining the Wi-Fi
    // on the way back from the cupboard - blanking the pairing screen exactly then
    // would be the worst possible time to be tidy.
  }
}
