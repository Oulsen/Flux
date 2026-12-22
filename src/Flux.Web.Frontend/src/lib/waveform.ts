/*
 * The deck strip's arithmetic: where the playhead is between state frames, which beat
 * of the track's grid a moment falls on, and where Flux's own bar 1 lands on that grid.
 *
 * Kept out of the component for the reason `scene.ts` is: these are the parts that can
 * be wrong without looking wrong. A strip whose playhead runs a few percent fast still
 * scrolls smoothly, and a bar mark one beat off is drawn as confidently as a right one,
 * which is exactly the mistake the strip exists to make visible.
 */

import type { DeckData, TrackData } from './protocol.ts';

/** A track as the strip draws it: waveforms decoded, grid as two arrays of one length. */
export interface DeckTrack {
  /** Waveform columns per second of track at normal speed, for both waveforms; 0 with neither. */
  entriesPerSecond: number;
  /** The 3-band waveform: three heights per column, low, mid, high, each 0 to 127; empty without one. */
  lowMidHigh: Uint8Array;
  /** The RGB waveform: four bytes per column, height 0 to 31 then red, green, blue each 0 to 7; empty without one. */
  heightRgb: Uint8Array;
  beatTimesMs: number[];
  beatsInBar: number[];
}

/** The tallest a band of the 3-band waveform is on disk. */
export const MAX_HEIGHT = 127;

/** The tallest a column of the RGB waveform is, and the most of each colour. */
export const RGB_MAX_HEIGHT = 31;
export const RGB_MAX_COLOR = 7;

/** Decodes the body of `/api/track/{track}`. */
export function decodeTrack(data: TrackData): DeckTrack {
  return {
    entriesPerSecond: data.entriesPerSecond,
    lowMidHigh: fromBase64(data.threeBand),
    heightRgb: fromBase64(data.rgb),
    beatTimesMs: data.beatTimesMs,
    beatsInBar: data.beatsInBar,
  };
}

/** A byte of a waveform, read only at indices the callers have already bounded by its length. */
function byteAt(bytes: Uint8Array, index: number): number {
  return bytes[index] ?? 0;
}

/** A beat's time, read only at indices the callers have already bounded by the grid's length. */
function timeAt(beatTimesMs: number[], index: number): number {
  return beatTimesMs[index] ?? 0;
}

function fromBase64(text: string | null | undefined): Uint8Array {
  // Undefined as well as null: an answer from a build before the field existed has none.
  if (text === null || text === undefined) {
    return new Uint8Array(0);
  }

  const binary = atob(text);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }

  return bytes;
}

/**
 * The RGB column a pixel shows over columns `from` up to `to`: the tallest among them,
 * in that column's own colour, so a peak keeps the colour of the sound that made it.
 * Null outside the waveform.
 */
export function rgbOver(heightRgb: Uint8Array, from: number, to: number): [number, number, number, number] | null {
  // Before the track there is nothing, not its first column stretched back.
  if (to <= 0) {
    return null;
  }

  const count = heightRgb.length / 4;
  const start = Math.max(0, Math.floor(from));
  const end = Math.min(count, Math.max(start + 1, Math.ceil(to)));
  let best = -1;
  for (let i = start; i < end; i++) {
    if (best < 0 || byteAt(heightRgb, i * 4) > byteAt(heightRgb, best * 4)) {
      best = i;
    }
  }

  return best < 0
    ? null
    : [byteAt(heightRgb, best * 4), byteAt(heightRgb, best * 4 + 1), byteAt(heightRgb, best * 4 + 2), byteAt(heightRgb, best * 4 + 3)];
}

/** A deck frame and when, on this page's clock, it arrived. */
export interface HeldDeck {
  deck: DeckData;
  receivedAt: number;
}

/**
 * Where the playhead is at `now`, in track milliseconds: the frame's position carried
 * on at the deck's own rate while it plays, held where it is while it does not.
 */
export function playheadAt(held: HeldDeck, now: number): number {
  const { deck, receivedAt } = held;
  return deck.playing ? deck.positionMs + Math.max(0, now - receivedAt) * deck.rate : deck.positionMs;
}

/**
 * How far a new frame may move the playhead before it jumps rather than glides. Flux's
 * own number, reasoned: a frame arrives every 50 ms with up to a few tens of
 * milliseconds of jitter, so anything under a quarter of a second is that jitter and is
 * eased away, and anything over it is a seek, a loop or a new track, which should be
 * where it is at once.
 */
export const SNAP_MS = 250;

/**
 * How quickly a correction fades, as a time constant: after this long a third of it is
 * left. Flux's own number: quick enough that a jitter is gone within a beat, slow enough
 * that it reads as a glide rather than a twitch.
 */
export const SETTLE_MS = 80;

/**
 * The correction to draw the playhead with, as an offset from where the newest frame
 * puts it. `jump` is how far a frame that just arrived moved the playhead (where the
 * frame before would have put it now, minus where this one does); the offset absorbs it
 * so the strip does not leap, then fades over `elapsedMs` of real time.
 *
 * An offset that fades, rather than the shown position eased towards a moving target:
 * that version trailed the music by a fixed share of each frame's motion for as long as
 * it played, a sixth of a beat at 60 frames a second and more at fewer.
 */
export function settleOffset(offset: number, jump: number, elapsedMs: number): number {
  const total = offset + jump;
  if (Math.abs(total) > SNAP_MS) {
    return 0;
  }

  return total * Math.exp(-Math.max(0, elapsedMs) / SETTLE_MS);
}

/**
 * Where to show the playhead from one drawn frame to the next. A new state frame moves it
 * by however far it disagrees with the one before; the offset takes that up, so what is
 * shown neither leaps nor steps back over a beat it had just passed, and fades away.
 * Between state frames there is nothing to correct, so a steady deck is shown exactly
 * where it is. One per thing drawn, since it remembers when it was last asked.
 */
export class SteadyPlayhead {
  private offset = 0;
  private lastAt = 0;
  private lastHeld: HeldDeck | null = null;

  at(held: HeldDeck, now: number): number {
    const last = this.lastHeld;
    const jump = last !== null && last !== held && last.deck.track === held.deck.track
      ? playheadAt(last, now) - playheadAt(held, now)
      : 0;
    this.offset = settleOffset(this.offset, jump, now - this.lastAt);
    this.lastHeld = held;
    this.lastAt = now;

    return playheadAt(held, now) + this.offset;
  }
}

/**
 * The fractional beat of the grid at `ms`: 2.5 is halfway from the third beat to the
 * fourth, counting from 0. Before the first beat and past the last it counts on at the
 * nearest interval, since a track's beats do not stop where its grid does.
 */
export function beatAt(beatTimesMs: number[], ms: number): number {
  const count = beatTimesMs.length;
  if (count === 0) {
    return 0;
  }

  if (count === 1) {
    return 0;
  }

  if (ms < timeAt(beatTimesMs, 0)) {
    return (ms - timeAt(beatTimesMs, 0)) / interval(beatTimesMs, 0);
  }

  // The last beat at or before ms.
  let lo = 0;
  let hi = count - 1;
  while (lo < hi) {
    const mid = (lo + hi + 1) >> 1;
    if (timeAt(beatTimesMs, mid) <= ms) {
      lo = mid;
    } else {
      hi = mid - 1;
    }
  }

  return lo + (ms - timeAt(beatTimesMs, lo)) / interval(beatTimesMs, lo);
}

/** What a grid with no two beats apart is counted at, so that it cannot divide by zero: 120 BPM. */
const FALLBACK_INTERVAL_MS = 500;

/**
 * The time to the next beat from beat `at`. At the end of the grid it is the last interval
 * there was, looking back past beats that share one time: a grid that runs on past the
 * audio piles its last beats up on the same millisecond.
 */
function interval(beatTimesMs: number[], at: number): number {
  for (let i = Math.min(at, beatTimesMs.length - 2); i >= 0; i--) {
    const apart = timeAt(beatTimesMs, i + 1) - timeAt(beatTimesMs, i);
    if (apart > 0) {
      return apart;
    }
  }

  return FALLBACK_INTERVAL_MS;
}

/**
 * Which of the grid's beats Flux counts as bar 1, given where the playhead was in the
 * grid (`gridBeat`) and where Flux's grid was (`fluxBeat`, `positionInBar`) on the same
 * state frame. Answers the grid beat index of one of Flux's downbeats; every bar's
 * worth of beats from it is another.
 *
 * The two are paired by their fractional parts rather than by flooring each: the deck
 * and Flux's grid agree on the phase to a few milliseconds, but a few milliseconds
 * either side of a beat floors them to neighbouring beats, and the mark would flicker a
 * beat back and forth on every beat.
 */
export function fluxDownbeat(gridBeat: number, fluxBeat: number, positionInBar: number): number {
  const fluxFraction = fluxBeat - Math.floor(fluxBeat);
  const onBeat = Math.round(gridBeat - fluxFraction);
  return onBeat - (positionInBar - 1);
}

/** Whether grid beat `beat` is one of Flux's downbeats, given one of them. */
export function isFluxDownbeat(beat: number, downbeat: number, quantum: number): boolean {
  return (((beat - downbeat) % quantum) + quantum) % quantum === 0;
}

/**
 * The tallest of each band over waveform columns `from` up to `to`, so a pixel that
 * covers several columns shows the peak among them rather than whichever one it landed
 * on, which would flicker as the strip scrolls. Zeros outside the waveform.
 */
export function peakOver(lowMidHigh: Uint8Array, from: number, to: number): [number, number, number] {
  if (to <= 0) {
    return [0, 0, 0];
  }

  const count = lowMidHigh.length / 3;
  const start = Math.max(0, Math.floor(from));
  const end = Math.min(count, Math.max(start + 1, Math.ceil(to)));
  let low = 0;
  let mid = 0;
  let high = 0;
  for (let i = start; i < end; i++) {
    low = Math.max(low, byteAt(lowMidHigh, i * 3));
    mid = Math.max(mid, byteAt(lowMidHigh, i * 3 + 1));
    high = Math.max(high, byteAt(lowMidHigh, i * 3 + 2));
  }

  return [low, mid, high];
}

/**
 * How many seconds of track the strip shows, by its width. Flux's own numbers: a
 * second for every 150 pixels keeps a beat at 120 BPM about 75 pixels wide, as rekordbox's
 * own detail view roughly is, within four seconds on a phone and twelve on a wide screen.
 */
export const PIXELS_PER_SECOND = 150;
export const MIN_SECONDS = 4;
export const MAX_SECONDS = 12;

/** The span of track the strip shows, in milliseconds, for a canvas `cssWidth` wide. */
export function viewSpanMs(cssWidth: number): number {
  return Math.min(MAX_SECONDS, Math.max(MIN_SECONDS, cssWidth / PIXELS_PER_SECOND)) * 1000;
}

/** Whether the strip draws the track's RGB waveform: asked for, or the only one it has. */
export function drawsRgb(track: DeckTrack, style: string): boolean {
  return track.heightRgb.length > 0 && (style === 'rgb' || track.lowMidHigh.length === 0);
}

/** One pixel column of the RGB waveform: its half-height in pixels and which of the 512 colours it is. */
export interface RgbBar {
  height: number;
  style: number;
}

/** The RGB column a pixel draws, or null where there is nothing to draw. */
export function rgbBar(heightRgb: Uint8Array, from: number, to: number, half: number): RgbBar | null {
  const column = rgbOver(heightRgb, from, to);
  if (column === null || column[0] === 0) {
    return null;
  }

  const levels = RGB_MAX_COLOR + 1;

  return {
    height: (column[0] / RGB_MAX_HEIGHT) * half,
    style: (column[1] * levels + column[2]) * levels + column[3],
  };
}

/** The half-height in pixels of one band of the 3-band waveform over columns `from` up to `to`. */
export function bandHeight(lowMidHigh: Uint8Array, from: number, to: number, band: number, half: number): number {
  const peak = peakOver(lowMidHigh, from, to)[band] ?? 0;

  return (peak / MAX_HEIGHT) * half;
}

/** One of the track's beats as the strip draws it. */
export interface BeatMark {
  /** Pixel column of the beat line. */
  x: number;
  /** Whether the track's own grid says this is a bar's first beat. */
  trackDownbeat: boolean;
  /** Whether Flux counts this beat as its bar 1. */
  fluxDownbeat: boolean;
}

/**
 * The beats of the track's grid visible in the span, with where each falls on screen.
 * `downbeat` is one of Flux's bar 1s on the grid, or null with none to mark.
 */
export function beatMarks(
  track: DeckTrack,
  leftMs: number,
  spanMs: number,
  msPerPixel: number,
  downbeat: number | null,
  quantum: number,
): BeatMark[] {
  if (track.beatTimesMs.length === 0) {
    return [];
  }

  const first = Math.max(0, Math.floor(beatAt(track.beatTimesMs, leftMs)));
  const last = Math.min(track.beatTimesMs.length - 1, Math.ceil(beatAt(track.beatTimesMs, leftMs + spanMs)));
  const marks: BeatMark[] = [];

  for (let beat = first; beat <= last; beat++) {
    marks.push({
      x: Math.round(((track.beatTimesMs[beat] ?? 0) - leftMs) / msPerPixel),
      trackDownbeat: track.beatsInBar[beat] === 1,
      fluxDownbeat: downbeat !== null && isFluxDownbeat(beat, downbeat, quantum),
    });
  }

  return marks;
}
