/**
 * The client half of `docs/protocol.md`.
 *
 * This file is a mirror, not a source: the document is authoritative and the
 * backend's `Flux.Web.Server.Protocol` is the other reflection of it. When one
 * of the three changes, all three change.
 */

/** The protocol version this page was built against. */
export const PROTOCOL_VERSION = 2;

export type SourceState = 'waiting' | 'live' | 'quiet';

/** What put the bar where it is, or null while the bar is only a count. */
export type AlignmentMethod = 'cue' | 'tap' | 'drop' | 'rekordbox';

/** What the detector made of one analyzer frame. */
export type SpectrumBeat = 'none' | 'beat' | 'strong';

export type DeviceKind = 'capture' | 'loopback';

/** Which way the stage builds its picture. */
export type StageLayout = 'upward' | 'mirrored';

/** The shape of the bars. The reference scene's six. */
export type StageShape = 'bars' | 'thinBars' | 'chonkerBars' | 'pixel' | 'smooth' | 'smoothSimple';

/**
 * Where the stage's colour comes from.
 *
 * `randomBeat` is the only one the room also does: under it the canvas draws the colour
 * the bridge was sent, read back off `state.light`. The other four are screen
 * embellishments the lights have no equivalent of, which is exactly why they are
 * allowed to be computed here.
 */
export type StageColorStyle = 'randomBeat' | 'hueCycle' | 'hueWave' | 'hueWaveVert' | 'static';

/**
 * How the visualizer draws, which lives on the server and is shared by every page.
 *
 * The one stage setting that is *not* here is whether the stage is drawn at all: that
 * one is genuinely a fact about the device and stays in the browser's own storage. The
 * rest are part of the show.
 */
/**
 * Whether a newer Flux is waiting.
 *
 * A host with no updater sends none. A page that has received none, or `unavailable`,
 * shows no update control.
 */
export interface UpdateData {
  /**
   * `unavailable`: this copy cannot update itself. `checking`: asking, or downloading.
   * `current`: nothing newer is known. `ready`: a newer version is downloaded and waits
   * for a restart. `failed`: the last check got no answer.
   */
  status: 'unavailable' | 'checking' | 'current' | 'ready' | 'failed';
  /** The downloaded version when `ready`, otherwise null. */
  version: string | null;
}

export interface StageData {
  layout: StageLayout;
  shape: StageShape;
  color: StageColorStyle;
  /**
   * How many display columns the analyzer produces, 16 to 128.
   *
   * Size a drawing from the length of `spectrum.bins` rather than from this: the two
   * agree, but a frame in flight when this changed carries the old count, and the array
   * is the thing being drawn.
   */
  bands: number;
  /**
   * How long the picture's afterimage lasts, 0 to 1000 ms, where 0 is off: the last few
   * frames drawn again under the live one, each fainter. Screen only.
   */
  trailMs: number;
  /**
   * How fast the hue travels under the three cycling colour styles, 0 to 100, where 0
   * holds it still. The scene's own dial, and its default of 20. Screen only.
   */
  hueSpeed: number;
}

/** The audio source's sensitivity scale. Mirrored from `IAudioSensitivity.Min` and `Max`. */
export const SENSITIVITY_MIN = 1;

/** @see SENSITIVITY_MIN */
export const SENSITIVITY_MAX = 100;

/** Where a phone opens the page, sent to every page when the key in the address changes. */
export interface PhoneData {
  /** The address for the QR code, key included; null when only this PC can reach the page. */
  phoneUrl: string | null;
}

/** How the audio source listens. Sent only by a build that has an audio source. */
export interface AudioData {
  /** How eagerly a beat is heard, 1 to 100: higher hears softer kicks, lower ignores hi-hats. */
  sensitivity: number;
}

/** Where a replayed recording is. Sent only while one is loaded. */
export interface ReplayData {
  /** Seconds into the recording. */
  position: number;
  /** The recording's length in seconds. */
  duration: number;
  /** False while paused and at the end. */
  playing: boolean;
}

export interface SetReplayPlayingData {
  playing: boolean;
}

export interface SeekReplayData {
  /** Seconds into the recording. */
  position: number;
}

export interface SetSensitivityData {
  sensitivity: number;
}

export type DeviceState = 'signal' | 'digitalSilence' | 'noData' | 'failed';

/**
 * Where Flux has got to with a bridge.
 *
 * Seven rather than a paired boolean, because each one is a different screen.
 * `unpaired` carrying a `message` is the ordinary end of a pairing attempt nobody
 * answered and must not be painted as a failure - nothing broke, the button is on a
 * physical object in another room and it was not pressed in time.
 */
export type HueState =
  | 'disabled'
  | 'unpaired'
  | 'discovering'
  | 'pairing'
  | 'connecting'
  | 'ready'
  | 'failed';

/**
 * Which colours the light engine draws from.
 *
 * `random` is any hue on the wheel; the rest are curated sets of eight. `ocean` and
 * `warm` are tight on purpose, so they change by less than the others and that is not
 * a fault.
 */
export type HuePalette =
  | 'random'
  | 'warm'
  | 'cool'
  | 'neon'
  | 'sunset'
  | 'ocean'
  | 'forest'
  | 'party';

/**
 * How the light engine turns beats into colour.
 *
 * Named for the engine and not for the lights, because `state.light` already means
 * something else - what the stream is achieving, measured. These are settings.
 *
 * Both zeroes read backwards and both are deliberate: no interval means the colour
 * changes as often as it can, and no pulse means a steady colour rather than an
 * instantaneous flash.
 */
export interface HueEngineData {
  palette: HuePalette;
  /** Bars between colour changes, 0 to 16, where 0 means every beat. */
  colorChangeBars: number;
  /**
   * How long a beat's pulse takes to fade, 0 to 2000 ms, where 0 means no pulse.
   *
   * Under about 80 ms is honoured and may not be visible: the bridge forwards to a bulb
   * at roughly 25 updates a second, so a pulse that short is one or two Zigbee frames.
   */
  pulseMs: number;
  /** How bright a beat drives the lights, 0 to 100 per cent. The ceiling for everything sent, so 0 is a blackout. */
  brightness: number;
  /**
   * How far the light drops between beats, 0 to 100 per cent of `brightness`.
   *
   * A fraction of the ceiling rather than a floor of its own, which is what makes a
   * short pulse usable: at a low depth a quick flash sits on a bright room instead of
   * leaving a dark one. 0 never dips; 100 fades to nothing.
   */
  pulseDepth: number;
  /**
   * How many colours the room is in at once, 1 to 3.
   *
   * Above one the lights are split into that many groups along the frequency axis, so
   * the bass end of the room takes one hue and the top end another. Grouped by frequency
   * and not by channel order, so that the colour split says the same thing as the
   * brightness split already does.
   */
  colorCount: number;
  /**
   * How the room is divided between those colours, and a no-op at one.
   *
   * `radial` puts the lights nearest the centre on the first hue and the outer ones on
   * the next, which is the same axis that already decides how hard each is hit.
   * `alternating` hands the hues out to every other light, which is bolder and discards
   * the spatial mapping. `random` re-draws the assignment on each colour change.
   */
  colorLayout: HueColorLayout;
  /**
   * Whether the room strobes white on the beat grid until switched off.
   *
   * Off by default, because a strobe is a photosensitivity hazard and nobody should meet
   * one from a setting they never chose. Holding the strobe button is a separate message
   * and never shows here.
   */
  strobe: boolean;
  /**
   * How long one strobe cycle is, 10 to 100 per cent of a beat, white for the first
   * quarter of each. 50 flashes twice a beat, 100 once. Applies to a held strobe too.
   */
  strobeCycle: number;
  /**
   * Whether a phrase starting changes the colour and restarts the `colorChangeBars`
   * count, when the track playing has phrases - which only rekordbox offers. On by
   * default. Off, or with no phrases, the colours change on the bar count alone.
   */
  followPhrases: boolean;
  /**
   * How busy the room is on top of the beat: the movements across it in a full part, the
   * snare's own lights and the hi-hats' sparkles. The downbeat, breakdowns and drops are the
   * same in all three, and so is the kick in the lights that do not have the snare.
   */
  movement: HueMovement;
}

export type HueColorLayout = 'radial' | 'alternating' | 'random';

export type HueMovement = 'off' | 'calm' | 'lively';

export interface HelloData {
  protocol: number;
  app: string;
  quantum: number;
  stateHz: number;
  spectrumHz: number;
  devicesHz: number;
  /** Where a phone opens the page; null when only this PC can, absent from an older Flux. */
  phoneUrl?: string | null;
}

export interface GridData {
  bpm: number;
  beat: number;
  beatIndex: number;
  positionInBar: number;
  barAligned: boolean;
}

/** One source's own view of itself, whether or not it is the active one. */
export interface SourceReportData {
  name: string;
  state: SourceState;
  confidence: number;
}

export interface AlignmentData {
  aligned: boolean;
  method: AlignmentMethod | null;
}

/**
 * Health counters for the active source.
 *
 * Every field but `reanchorMaxBeats` is optional because the server omits what
 * does not apply to the current source, rather than sending a zero. A missing
 * field means "not a thing this source has", so render a blank and never a 0.
 */
export interface DiagnosticsData {
  reanchorMaxBeats: number;
  packets?: number;
  fps?: number;
  beatsDetected?: number;
  bpmLocked?: boolean;
  lastBeatAgoMs?: number;
  taps?: number;
  lastTapAgoMs?: number;
  /** rekordbox: the master deck, from 1. */
  deck?: number;
  /** rekordbox: why it is not following a playing deck, in words; absent while it is. */
  detail?: string;
  /** rekordbox: the phrase playing as rekordbox labels it ("Chorus 2"), or why there is none, in words; absent while no deck is followed. */
  phrase?: string;
}

/**
 * What the light stream is achieving.
 *
 * `fps` is measured and is not the configured rate echoed back. It is also not the
 * rate a bulb renders: the bridge forwards over Zigbee at roughly 25 updates a second
 * and drops the excess, so a gap between the two is the design and not a fault.
 */
export interface LightData {
  fps: number;
  /**
   * The colour the room is on, or absent until a frame has gone out.
   *
   * What the bridge was sent, so the page can draw the room rather than model it.
   * Anything a bulb also does is decided on the server and read from here; a second
   * engine in the browser would drift from this one and neither could be called wrong.
   *
   * Not the average of `channels`: it is the colour the engine chose before any one
   * light's own band was applied, which is a value it computes rather than a mean of
   * bulbs that nothing in the room is showing.
   */
  color?: LightColorData;
  /** What each light was sent, in the order the bridge streams them. Empty until a frame has gone out. */
  channels?: LightChannelData[];
}

/**
 * One light: what it was sent, and where it listens.
 *
 * `at` is the server's answer and is deliberately not derived here from array order.
 * The same ordering could be recovered in the browser, and that would be a second
 * implementation of one tuned rule - the arrangement this file already refuses for
 * colour.
 */
export interface LightChannelData extends LightColorData {
  /** 0 follows the kick, 1 follows the top. */
  at: number;
}

/** One colour, linear 0 to 1 per channel, exactly as the engine produced it. */
export interface LightColorData {
  r: number;
  g: number;
  b: number;
}

export interface StateData {
  source: string;
  sourceState: SourceState;
  sources: SourceReportData[];
  /** Null exactly when nothing has been received yet. Never render it as zero. */
  grid: GridData | null;
  alignment: AlignmentData;
  /** Null exactly when Flux is not streaming. The only field that says whether it is. */
  light: LightData | null;
  diagnostics: DiagnosticsData;
  /**
   * What the engine would be sending, while nothing streams; null while `light` is
   * present, and null in a build with no Hue support. Draw it in place of `light`, and
   * never treat it as a sign that the room is lit.
   */
  preview: PreviewData | null;
  /**
   * The DJ program's deck being followed and where its playhead is; null while none is,
   * and in a build that reads no DJ program. Absent from a server older than the field.
   */
  deck?: DeckData | null;
  /**
   * Whether the bridge dropped the stream and Flux is opening it again. Only ever true
   * while `light` is null, and `stopStream` ends the attempts. False from a server older
   * than the field.
   */
  reopening: boolean;
}

/** The deck followed, sent with every state. See `docs/protocol.md`. */
export interface DeckData {
  /** The deck, counted from 1. */
  number: number;
  /** Opaque: fetch `/api/track/{track}` for the waveform and grid. Changes with the track or its analysis. */
  track: string;
  /** Milliseconds into the track at normal speed, when the frame was composed. */
  positionMs: number;
  /** Track milliseconds per real millisecond: 1 at normal speed. */
  rate: number;
  /** Whether the playhead is moving. */
  playing: boolean;
  /** The deck's own tempo, pitch included; `grid.bpm` is the active source's. Absent from a server older than the field. */
  bpm?: number | null;
  /** The track's title, or null when it is not known. Absent from a server older than the field. */
  title?: string | null;
  /** The track's artist, or null when there is none to show. */
  artist?: string | null;
  /** The track's key as rekordbox writes it, or null when it is not known. */
  key?: string | null;
  /** The audio file's name without its extension: a stand-in for a title that is not known, never the title. */
  fileName?: string | null;
}

/** The body of `/api/track/{track}`. */
export interface TrackData {
  /** Waveform columns per second of track, for both waveforms; 0 with neither. */
  entriesPerSecond: number;
  /** rekordbox's 3-band waveform: base64 of three bytes per column, low, mid, high, each 0 to 127; null without one. */
  threeBand: string | null;
  /** rekordbox's RGB waveform: base64 of four bytes per column, height 0 to 31 then red, green, blue each 0 to 7; null without one. */
  rgb: string | null;
  beatTimesMs: number[];
  /** Each beat's place in its bar, 1 to 4, as the track's grid says. */
  beatsInBar: number[];
}

/**
 * The engine's output with no stream open: `light` without the frame rate.
 *
 * `channels` is the selected area as the bridge laid it out, or six stand-in lights
 * spread across the spectrum when there is no area to read - never empty, so a colour
 * count above one always has lights to split between.
 */
export interface PreviewData {
  color: LightColorData;
  channels: LightChannelData[];
}

export interface SpectrumData {
  /** 64 display columns, low frequency first, each 0 to 255. */
  bins: number[];
  kick: number;
  mids: number;
  highs: number;
  flux: number;
  beat: SpectrumBeat;
}

/**
 * One audio endpoint, and only what the server actually measured of it.
 *
 * `state`, `rms` and `peak` are optional because only the selected device is
 * measured: metering every endpoint would mean holding all of them open for a
 * whole set. A missing field means "not measured", so render a blank and never a
 * zero - a row of zeroed meters reads as twenty dead devices rather than as
 * nineteen unmeasured ones.
 *
 * A device that was selected and would not open keeps its `state` (`failed`, the
 * answer to why there is no audio) and still has no levels, because it delivered
 * no samples. `digitalSilence` does arrive with levels: zeros are a real reading
 * of a stopped deck.
 */
export interface DeviceData {
  id: string;
  name: string;
  kind: DeviceKind;
  selected: boolean;
  state?: DeviceState;
  rms?: number;
  peak?: number;
}

export interface DevicesData {
  devices: DeviceData[];
}

export interface BeatData {
  index: number;
  positionInBar: number;
  barAligned: boolean;
  bpm: number;
}

export interface HueBridgeData {
  id: string;
  /** Where it answered from this time. Display only: DHCP moves it, so never store it. */
  address: string;
}

export interface HueAreaData {
  id: string;
  name: string;
  channelCount: number;
  /**
   * Whether something already holds this area's one streaming session, which is the
   * pre-flight for a failure that otherwise arrives as an opaque DTLS timeout. It does
   * not say who: the bridge offers no name to blame, and it does not distinguish Flux
   * from another application.
   */
  streaming: boolean;
}

/**
 * Everything the page knows about the bridge, pushed on change rather than at the
 * state rate.
 *
 * Nothing here is optional. Every null is a documented value - no bridge paired, no
 * window running - rather than an absence, which is the opposite of how
 * `DiagnosticsData` and `DeviceData` treat theirs.
 */
export interface HueData {
  state: HueState;
  bridge: HueBridgeData | null;
  discovered: HueBridgeData[];
  areas: HueAreaData[];
  selectedAreaId: string | null;
  /** Non-null exactly when `state` is `pairing`. */
  pairingSecondsRemaining: number | null;
  /** Signed milliseconds; positive sends light early. Always a real number. */
  latencyOffsetMs: number;
  engine: HueEngineData;
  message: string | null;
}

export interface EchoData {
  t: number;
}

export interface ErrorData {
  code: string;
  message: string;
}

/**
 * A complete statement of what this client wants, never a delta.
 *
 * Both fields go out every time on purpose: there is no unsubscribe message, so
 * a client and a server can never end up disagreeing about what is switched on.
 */
export interface SubscribeData {
  spectrum: boolean;
  deviceLevels: boolean;
}

export interface SelectSourceData {
  source: string;
}

export interface SelectAudioDeviceData {
  deviceId: string;
}

export interface SetBpmData {
  /** Null clears the manual tempo, which is not the same as setting it to zero. */
  bpm: number | null;
}

export interface ShiftBarData {
  /** Whole beats to move the downbeat by, -3 to 3 and never 0. Positive is later. */
  beats: number;
}

export interface PairBridgeData {
  bridgeId: string;
}

export interface SelectAreaData {
  areaId: string;
}

export interface SetLatencyOffsetData {
  /** -500 to 500. Outside that is refused rather than clamped. */
  offsetMs: number;
}

/**
 * One complete statement of how the lights should look, never a patch.
 *
 * Every field goes out every time for the reason `subscribe` sends both of its flags:
 * a message carrying a palette alone would rely on the server to supply the rest, and
 * two phones doing that at once produce a look neither of them chose.
 */
export type SetLightSettingsData = HueEngineData;

/** Whether this page's finger is on the strobe button. */
export interface StrobeData {
  held: boolean;
}

/**
 * One complete statement of how the stage should draw, never a patch.
 *
 * Confirmed by the `stage` frame that follows, which goes to every page rather than to
 * the one that asked - that being the whole point of the setting living on the server.
 */
export type SetStageSettingsData = StageData;

/**
 * None of these is answered with a reply.
 *
 * Each is confirmed by the broadcast that follows - a `hue` frame for the bridge
 * messages - because pairing is normally watched on two screens at once, and a reply
 * addressed to the phone would leave the laptop showing a state that had already
 * moved. So a button stays pending until the feed agrees with it.
 */
export type ClientMessage =
  | { type: 'ping'; data: EchoData }
  | { type: 'subscribe'; data: SubscribeData }
  | { type: 'selectSource'; data: SelectSourceData }
  | { type: 'selectAudioDevice'; data: SelectAudioDeviceData }
  // A tap carries no payload: the server times it on arrival, because the two
  // clocks are unrelated and a timestamp from this one would place the beat
  // somewhere arbitrary.
  | { type: 'tap'; data: Record<string, never> }
  // The downbeat without the tempo: a tap under the manual source is also a tempo
  // press, and this is the press for when the tempo is already right.
  | { type: 'anchor'; data: Record<string, never> }
  // Moves the downbeat by whole beats and keeps what put it there: the correction for a
  // rekordbox grid a beat off, which a tap would not fix for longer than the next seek.
  | { type: 'shiftBar'; data: ShiftBarData }
  | { type: 'setBpm'; data: SetBpmData }
  | { type: 'discoverBridges'; data: Record<string, never> }
  | { type: 'pairBridge'; data: PairBridgeData }
  | { type: 'selectArea'; data: SelectAreaData }
  // Confirmed by state.light rather than by a hue frame: it is the only field that
  // says whether Flux is streaming, and it is the one that carries the rate.
  | { type: 'startStream'; data: Record<string, never> }
  | { type: 'stopStream'; data: Record<string, never> }
  | { type: 'forgetBridge'; data: Record<string, never> }
  | { type: 'setLatencyOffset'; data: SetLatencyOffsetData }
  | { type: 'setLightSettings'; data: SetLightSettingsData }
  | { type: 'setStageSettings'; data: SetStageSettingsData }
  // Answered by the audio frame that follows, sent to every page.
  | { type: 'setSensitivity'; data: SetSensitivityData }
  // Both answered by the replay frame that follows, sent to every page.
  | { type: 'setReplayPlaying'; data: SetReplayPlayingData }
  | { type: 'seekReplay'; data: SeekReplayData }
  // Repeated every STROBE_RENEW_MS while the finger stays down, because the server
  // holds the strobe on a lease rather than until it hears a release.
  | { type: 'strobe'; data: StrobeData }
  // Answered by the update frame that follows, sent to every page.
  | { type: 'checkUpdate'; data: Record<string, never> }
  // Stops Flux and starts the downloaded version: every page loses the connection
  // and reconnects to the new one.
  | { type: 'applyUpdate'; data: Record<string, never> }
  // Replaces the page key and disconnects every device but this PC. Answered by a phone
  // frame to every page that stays.
  | { type: 'forgetPhones'; data: Record<string, never> };

/**
 * An inbound message decoded only as far as its type tag.
 *
 * The payload stays `unknown` because it came off a socket: the protocol says a
 * client ignores types it does not recognise, and a union that assumed every
 * message were known would make that rule unexpressible.
 */
export interface RawMessage {
  type: string;
  data: unknown;
}

/** Reads a frame, or returns null if it is not a message at all. */
export function parseMessage(text: string): RawMessage | null {
  let parsed: unknown;

  try {
    parsed = JSON.parse(text);
  } catch {
    return null;
  }

  if (typeof parsed !== 'object' || parsed === null) {
    return null;
  }

  const candidate = parsed as { type?: unknown; data?: unknown };
  if (typeof candidate.type !== 'string') {
    return null;
  }

  return { type: candidate.type, data: candidate.data };
}

/**
 * What a field must be for a decoder to accept the payload. A trailing `?` also
 * accepts a missing or null value, for fields the protocol documents as nullable or
 * as absent from an older server.
 */
type FieldKind = 'string' | 'number' | 'boolean' | 'array' | 'record' | `${'string' | 'number' | 'boolean' | 'array' | 'record'}?`;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function fieldMatches(value: unknown, kind: FieldKind): boolean {
  const optional = kind.endsWith('?');
  if (optional && (value === undefined || value === null)) {
    return true;
  }

  switch (optional ? kind.slice(0, -1) : kind) {
    case 'array':
      return Array.isArray(value);
    case 'record':
      return isRecord(value);
    default:
      return typeof value === (optional ? kind.slice(0, -1) : kind);
  }
}

/**
 * Whether `data` is an object carrying every listed field in the listed kind.
 *
 * Only the fields the store reads or replaces wholesale are checked: a decoder that
 * rejected every unknown shape would turn a field a newer server adds into a dropped
 * message, and the protocol says a client ignores what it does not recognise.
 */
function hasFields(data: unknown, fields: Record<string, FieldKind>): data is Record<string, unknown> {
  return isRecord(data) && Object.entries(fields).every(([name, kind]) => fieldMatches(data[name], kind));
}

/** Each decoder returns null for a payload the page cannot use, and the message is then ignored. */
export function decodeHello(data: unknown): HelloData | null {
  return hasFields(data, { protocol: 'number', app: 'string', quantum: 'number', stateHz: 'number', phoneUrl: 'string?' })
    ? (data as unknown as HelloData)
    : null;
}

/**
 * The protocol version alone, read even from a greeting `decodeHello` rejects: a server
 * on another version may not carry this version's fields, and the page has to learn the
 * version to say so rather than stay silent.
 */
export function decodeProtocolVersion(data: unknown): number | null {
  return hasFields(data, { protocol: 'number' }) ? (data.protocol as number) : null;
}

export function decodeUpdate(data: unknown): UpdateData | null {
  return hasFields(data, { status: 'string', version: 'string?' })
    ? ({ status: data.status, version: data.version ?? null } as UpdateData)
    : null;
}

export function decodeState(data: unknown): StateData | null {
  if (
    !hasFields(data, {
      source: 'string',
      sourceState: 'string',
      sources: 'array',
      alignment: 'record',
      grid: 'record?',
      light: 'record?',
      diagnostics: 'record',
      preview: 'record?',
      deck: 'record?',
      reopening: 'boolean?',
    })
  ) {
    return null;
  }

  return {
    ...data,
    grid: data.grid ?? null,
    light: data.light ?? null,
    preview: data.preview ?? null,
    reopening: data.reopening ?? false,
    ...(isRecord(data.deck) ? { deck: withReadableDetails(data.deck) } : {}),
  } as unknown as StateData;
}

/** What each of the deck's optional details has to be to be shown. */
const DECK_DETAILS = { bpm: 'number', title: 'string', artist: 'string', key: 'string', fileName: 'string' } as const;

/**
 * The deck with any detail of the wrong kind made unknown. These are only ever shown, so
 * a bad one costs its own reading rather than the whole state frame.
 */
function withReadableDetails(deck: Record<string, unknown>): Record<string, unknown> {
  const readable = { ...deck };
  for (const [name, kind] of Object.entries(DECK_DETAILS)) {
    if (name in readable && typeof readable[name] !== kind) {
      readable[name] = null;
    }
  }

  return readable;
}

export function decodeDevices(data: unknown): DevicesData | null {
  return hasFields(data, { devices: 'array' }) ? (data as unknown as DevicesData) : null;
}

export function decodePhone(data: unknown): PhoneData | null {
  return hasFields(data, { phoneUrl: 'string?' }) ? { phoneUrl: (data.phoneUrl as string | null | undefined) ?? null } : null;
}

export function decodeAudio(data: unknown): AudioData | null {
  return hasFields(data, { sensitivity: 'number' }) ? (data as unknown as AudioData) : null;
}

export function decodeReplay(data: unknown): ReplayData | null {
  return hasFields(data, { position: 'number', duration: 'number', playing: 'boolean' })
    ? (data as unknown as ReplayData)
    : null;
}

export function decodeStage(data: unknown): StageData | null {
  return hasFields(data, {
    layout: 'string',
    shape: 'string',
    color: 'string',
    bands: 'number',
    trailMs: 'number',
    hueSpeed: 'number',
  })
    ? (data as unknown as StageData)
    : null;
}

export function decodeHue(data: unknown): HueData | null {
  return hasFields(data, {
    state: 'string',
    discovered: 'array',
    areas: 'array',
    latencyOffsetMs: 'number',
    engine: 'record',
  })
    ? (data as unknown as HueData)
    : null;
}

export function decodeSpectrum(data: unknown): SpectrumData | null {
  return hasFields(data, { bins: 'array', kick: 'number', mids: 'number', highs: 'number', flux: 'number', beat: 'string' })
    ? (data as unknown as SpectrumData)
    : null;
}

export function decodeBeat(data: unknown): BeatData | null {
  return hasFields(data, { index: 'number', positionInBar: 'number', barAligned: 'boolean', bpm: 'number' })
    ? (data as unknown as BeatData)
    : null;
}

export function decodePong(data: unknown): EchoData | null {
  return hasFields(data, { t: 'number' }) ? (data as unknown as EchoData) : null;
}

export function decodeError(data: unknown): ErrorData | null {
  return hasFields(data, { code: 'string', message: 'string' }) ? (data as unknown as ErrorData) : null;
}
