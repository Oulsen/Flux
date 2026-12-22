/**
 * The canvas half of the deck strip: the playhead's easing state and the fills.
 *
 * Which pixel shows which column, and where the beat lines fall, is `waveform.ts`
 * under tests. What stays here is what only a context settles: fill styles, alpha and
 * the one piece of state the easing needs between frames. The component schedules the
 * frames and passes the page's current values in fresh, so nothing in the redraw loop
 * becomes a reactive dependency.
 */

import type { WaveformStyle } from './preferences.ts';
import {
  bandHeight,
  beatMarks,
  type DeckTrack,
  drawsRgb,
  type HeldDeck,
  playheadAt,
  RGB_MAX_COLOR,
  rgbBar,
  settleOffset,
  viewSpanMs,
} from './waveform.ts';

/**
 * rekordbox's 3-band colours as its screen shows them: dark blue lows, amber mids,
 * white highs. Picked by eye, not read from rekordbox, and drawn in order rather than
 * blended, so where low and mid overlap the mid shows: close to rekordbox's screen,
 * not a copy of how it mixes them.
 */
const REKORDBOX_BANDS: [string, number][] = [
  ['#1d4ed8', 1],
  ['#f59e0b', 0.9],
  ['#ffffff', 0.9],
];

/**
 * Every colour an RGB column can be, built once: three bits a channel is 512 colours,
 * and a fresh string per pixel per frame was a quarter of a million a second.
 */
const RGB_STYLES: string[] = Array.from({ length: (RGB_MAX_COLOR + 1) ** 3 }, (_, i) => {
  const levels = RGB_MAX_COLOR + 1;
  const scale = 255 / RGB_MAX_COLOR;
  const r = Math.floor(i / (levels * levels));
  const g = Math.floor(i / levels) % levels;
  const b = i % levels;
  return `rgb(${Math.round(r * scale)} ${Math.round(g * scale)} ${Math.round(b * scale)})`;
});

export interface StripPalette {
  ink: string;
  dim: string;
  faint: string;
  accent: string;
  live: string;
}

/** What one redraw reads from the page, taken fresh each time. */
export interface StripInputs {
  held: HeldDeck;
  track: DeckTrack | null;
  /** Grid beat of one of Flux's bar 1s on this frame; null with nothing to pair. */
  downbeat: number | null;
  quantum: number;
  style: WaveformStyle;
}

/** The pixel geometry of one redraw. */
interface StripView {
  width: number;
  height: number;
  ratio: number;
  centre: number;
  half: number;
  leftMs: number;
  spanMs: number;
  msPerPixel: number;
  perMs: number;
}

export class WaveformPainter {
  /** The correction the playhead is drawn with, and what it was last measured against. */
  private offset = 0;
  private lastHeld: HeldDeck | null = null;
  private lastAt: number;

  /** CSS size, kept current by whoever observes the element. */
  cssWidth: number;
  cssHeight: number;

  private readonly element: HTMLCanvasElement;
  private readonly context: CanvasRenderingContext2D;
  private readonly palette: StripPalette;

  constructor(element: HTMLCanvasElement, context: CanvasRenderingContext2D, palette: StripPalette, now: number) {
    this.element = element;
    this.context = context;
    this.palette = palette;
    this.cssWidth = element.clientWidth;
    this.cssHeight = element.clientHeight;
    this.lastAt = now;
  }

  draw(now: number, inputs: StripInputs): void {
    const ratio = window.devicePixelRatio || 1;
    const width = Math.round(this.cssWidth * ratio);
    const height = Math.round(this.cssHeight * ratio);
    if (this.element.width !== width || this.element.height !== height) {
      this.element.width = width;
      this.element.height = height;
    }

    this.context.clearRect(0, 0, width, height);
    if (width === 0 || height === 0) {
      return;
    }

    const shown = this.playhead(inputs.held, now);
    const spanMs = viewSpanMs(this.cssWidth);
    const centre = height / 2;
    const track = inputs.track;
    const view: StripView = {
      width,
      height,
      ratio,
      centre,
      half: centre - 2 * ratio,
      leftMs: shown - spanMs / 2,
      spanMs,
      msPerPixel: spanMs / width,
      perMs: track === null ? 0 : track.entriesPerSecond / 1000,
    };

    if (track !== null) {
      this.drawWaveform(track, inputs.style, view);
      this.drawBeats(track, inputs, view);
    }

    this.drawPlayhead(view);
  }

  /**
   * Where the playhead is drawn. A new frame moves it by however far it disagrees with
   * the one before; the offset takes that up so the strip does not leap, and fades away.
   * Between frames there is nothing to correct, so a steady deck is drawn exactly where
   * it is.
   */
  private playhead(held: HeldDeck, now: number): number {
    const last = this.lastHeld;
    const jump = last !== null && last !== held && last.deck.track === held.deck.track
      ? playheadAt(last, now) - playheadAt(held, now)
      : 0;
    this.offset = settleOffset(this.offset, jump, now - this.lastAt);
    this.lastHeld = held;
    this.lastAt = now;

    return playheadAt(held, now) + this.offset;
  }

  private drawWaveform(track: DeckTrack, style: WaveformStyle, view: StripView): void {
    if (drawsRgb(track, style)) {
      this.drawRgb(track, view);
    } else if (track.lowMidHigh.length > 0) {
      this.drawBands(track, style, view);
    }
  }

  /** Each column in its own colour, so one fill per pixel: the colour is the column's and changes from one to the next. */
  private drawRgb(track: DeckTrack, view: StripView): void {
    for (let x = 0; x < view.width; x++) {
      const from = (view.leftMs + x * view.msPerPixel) * view.perMs;
      const bar = rgbBar(track.heightRgb, from, from + view.msPerPixel * view.perMs, view.half);
      if (bar === null) {
        continue;
      }

      this.context.fillStyle = RGB_STYLES[bar.style] ?? '';
      this.context.fillRect(x, view.centre - bar.height, 1, 2 * bar.height);
    }
  }

  private drawBands(track: DeckTrack, style: WaveformStyle, view: StripView): void {
    const palette: [string, number][] =
      style === '3-band'
        ? REKORDBOX_BANDS
        : [
            [this.palette.accent, 0.35],
            [this.palette.accent, 0.75],
            [this.palette.ink, 0.85],
          ];

    for (const [band, [colour, alpha]] of palette.entries()) {
      this.context.globalAlpha = alpha;
      this.context.fillStyle = colour;
      for (let x = 0; x < view.width; x++) {
        const from = (view.leftMs + x * view.msPerPixel) * view.perMs;
        if (from + view.msPerPixel * view.perMs < 0) {
          continue;
        }

        const h = bandHeight(track.lowMidHigh, from, from + view.msPerPixel * view.perMs, band, view.half);
        if (h > 0) {
          this.context.fillRect(x, view.centre - h, 1, 2 * h);
        }
      }
    }

    this.context.globalAlpha = 1;
  }

  private drawBeats(track: DeckTrack, inputs: StripInputs, view: StripView): void {
    const { context, palette } = this;

    for (const mark of beatMarks(track, view.leftMs, view.spanMs, view.msPerPixel, inputs.downbeat, inputs.quantum)) {
      context.fillStyle = mark.trackDownbeat ? palette.dim : palette.faint;
      context.globalAlpha = mark.trackDownbeat ? 0.9 : 0.5;
      context.fillRect(mark.x, 0, Math.max(1, Math.round((mark.trackDownbeat ? 2 : 1) * view.ratio)), view.height);
      context.globalAlpha = 1;

      if (mark.fluxDownbeat) {
        const line = Math.max(2, Math.round(2 * view.ratio));
        context.fillStyle = palette.live;
        context.fillRect(mark.x - Math.floor(line / 2), 0, line, view.height);
        context.font = `600 ${Math.round(11 * view.ratio)}px system-ui, sans-serif`;
        context.textBaseline = 'top';
        context.fillText('1', mark.x + 3 * view.ratio, 2 * view.ratio);
      }
    }
  }

  private drawPlayhead(view: StripView): void {
    this.context.fillStyle = this.palette.ink;
    this.context.fillRect(
      Math.round(view.width / 2) - Math.round(view.ratio),
      0,
      Math.max(1, Math.round(2 * view.ratio)),
      view.height,
    );
  }
}
