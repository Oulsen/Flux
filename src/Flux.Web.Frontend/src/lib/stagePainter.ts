/**
 * The canvas half of the stage: a context, its fill styles and the colour on screen.
 *
 * Where a rectangle goes is `stageDraw.ts` and how tall a bar is lives in
 * `spectrum.ts`, both under tests. What stays here is what only a canvas can settle:
 * gradients are objects a context has to make, and a fill style is state worth not
 * reassigning. The component schedules the frames and hands the props in fresh each
 * time, so nothing here is reactive and nothing in the redraw loop becomes a dependency.
 *
 * The picture lags the room slightly and by construction: the bridge gets 50 frames a
 * second and this gets the 20 Hz state feed. `approachColor` is what keeps that from
 * reading as a staircase, and the residual offset is a property of the design rather
 * than a fault to be chased.
 */

import type { LightChannelData, LightColorData, SpectrumData, StageData } from './protocol.ts';
import {
  type Afterimage,
  advanceHue,
  afterimageAlpha,
  approachColor,
  approachLights,
  dampPulse,
  hueCss,
  isSmooth,
  keepAfterimages,
  NEUTRAL_COLOR,
  rainbowStops,
  rgbCss,
  type SceneColor,
  sectionColor,
  type Side,
  type StageSize,
  STATIC_STOPS,
  WAVE_PHASE_TURNS,
} from './scene.ts';
import { advanceVisual, emptyVisual, receiveFrame, type SpectrumVisual } from './spectrum.ts';
import { planBars, planSmooth, QUADRANTS, quadrantTransform, SIDES } from './stageDraw.ts';

/** Below this the flash is already invisible and not worth the draw call. */
const FLASH_FLOOR = 0.01;

/** How tall the beat marker is drawn along the top edge, in CSS pixels. */
const FLASH_RIM_PX = 3;

/** What one redraw reads from the page, taken fresh each time. */
export interface StageInputs {
  /** The newest analyzer frame, or null while none has arrived. */
  frame: SpectrumData | null;
  /** The colour the bridge was last sent, or null while Flux is not streaming. */
  color: LightColorData | null;
  /** What each light was sent, or empty while Flux is not streaming. */
  lights: LightChannelData[];
  stateHz: number;
  stage: StageData;
}

/** The palette lives in `app.css` and a canvas cannot read a custom property, so it is resolved once. */
export interface StagePalette {
  live: string;
  accent: string;
  surface: string;
}

export class StagePainter {
  private visual: SpectrumVisual = emptyVisual(0);

  /**
   * Which frame has already been taken, compared by identity and never by contents.
   *
   * Frames arrive at 30 Hz and the screen redraws at roughly twice that, so most
   * redraws see a frame they have seen before. Taking one twice would re-trigger its
   * flash on every redraw and the flash would never decay at all. Identity is the
   * right test because two frames carrying the same numbers are still two separate
   * statements about the music.
   */
  private taken: SpectrumData | null = null;

  /** The colour on screen, which is behind the wire by up to one feed interval. */
  private shown: SceneColor = NEUTRAL_COLOR;

  /** Each light's colour on screen, smoothed the same way and separately. */
  private shownLights: SceneColor[] = [];
  private afterimages: Afterimage[] = [];

  /** Where each light listens, which the wire repeats every frame and only changes with the room. */
  private placements: number[] = [];

  // Where the cycling hue has got to, advanced once per frame at the speed in force, so
  // moving the speed changes how fast the colour travels without moving it.
  private hueTurns = 0;
  private hueAtMs: number | null = null;

  /*
   * The fill style is only assigned when it changes, and that is worth the two lines.
   * With one colour section every bar on both sides is the same paint, so the
   * straightforward version reassigns it a hundred and twenty-eight times a frame on
   * a phone that is already filling the whole canvas twice.
   */
  private painted: string | CanvasGradient | null = null;

  private previous: number;

  /** CSS size, kept current by whoever observes the element. */
  cssWidth: number;
  cssHeight: number;

  private readonly element: HTMLCanvasElement;
  private readonly context: CanvasRenderingContext2D;
  private readonly palette: StagePalette;

  constructor(element: HTMLCanvasElement, context: CanvasRenderingContext2D, palette: StagePalette, now: number) {
    this.element = element;
    this.context = context;
    this.palette = palette;
    this.cssWidth = element.clientWidth;
    this.cssHeight = element.clientHeight;
    this.previous = now;
  }

  /** Advances the animation to `now` and paints one picture from the page's current inputs. */
  step(now: number, inputs: StageInputs): void {
    const elapsed = now - this.previous;
    this.previous = now;

    const arrived = inputs.frame;
    if (arrived !== null && arrived !== this.taken) {
      this.taken = arrived;
      this.visual = receiveFrame(this.visual, arrived);
    }

    this.visual = advanceVisual(this.visual, elapsed);

    const interval = 1000 / Math.max(1, inputs.stateHz);
    this.shown = approachColor(this.shown, inputs.color ?? NEUTRAL_COLOR, elapsed, interval);

    // Rebuilt from the frame every pass rather than kept in sync by hand. The array
    // is a handful of entries at 60 Hz, and the alternative is a second piece of
    // state that has to be invalidated whenever a stream opens against another room.
    this.shownLights = approachLights(this.shownLights, inputs.lights, elapsed, interval);
    this.placements = inputs.lights.map((light) => light.at);

    // Emptied by the helper when the trail is off, so turning it back on starts from
    // the picture as it is rather than from one minutes old.
    this.afterimages = keepAfterimages(this.afterimages, this.visual.levels, now, inputs.stage.trailMs);

    this.resize();
    this.draw(now, inputs.stage);
  }

  /** Matches the backing store to the CSS size at the current pixel ratio. */
  private resize(): void {
    const ratio = window.devicePixelRatio || 1;
    const backingWidth = Math.max(0, Math.round(this.cssWidth * ratio));
    const backingHeight = Math.max(0, Math.round(this.cssHeight * ratio));

    if (this.element.width === backingWidth && this.element.height === backingHeight) {
      return;
    }

    this.element.width = backingWidth;
    this.element.height = backingHeight;

    // Checked every redraw rather than only when the observer fires, because
    // dragging the window to a second monitor changes the pixel ratio while
    // the CSS size stays exactly the same, and the observer never fires for
    // it. Assigning either dimension also resets the context, so the
    // transform that lets everything below draw in CSS pixels belongs here
    // and only here.
    this.context.setTransform(ratio, 0, 0, ratio, 0, 0);
  }

  private paintWith(paint: string | CanvasGradient): void {
    if (paint !== this.painted) {
      this.context.fillStyle = paint;
      this.painted = paint;
    }
  }

  private hueAt(now: number, stage: StageData): number {
    if (this.hueAtMs !== null && now > this.hueAtMs) {
      this.hueTurns = advanceHue(this.hueTurns, now - this.hueAtMs, stage.hueSpeed);
    }

    this.hueAtMs = now;
    return this.hueTurns;
  }

  /**
   * A gradient along the frequency axis, whichever way the picture is built.
   *
   * Upward spans the width once and shows every stop. Mirrored runs from the centre
   * outward over twice the half it covers, which is the scene's arrangement and is
   * load-bearing rather than incidental: only the first half of the stops is ever
   * visible, so eleven stops covering two turns of the wheel show one turn across
   * each half. Either way the window ends up with the same two turns across it, which
   * is what keeps switching layout from also changing how busy the colour is.
   */
  private axisGradient(side: Side, stage: StageData): CanvasGradient {
    if (stage.layout === 'upward') {
      return this.context.createLinearGradient(0, 0, this.cssWidth, 0);
    }

    const centre = this.cssWidth / 2;
    const far = side === 'right' ? centre + this.cssWidth : centre - this.cssWidth;

    return this.context.createLinearGradient(centre, 0, far, 0);
  }

  private waveGradient(side: Side, now: number, stage: StageData): CanvasGradient {
    const phase = this.hueAt(now, stage) * WAVE_PHASE_TURNS;
    const gradient = this.axisGradient(side, stage);

    for (const stop of rainbowStops(phase)) {
      gradient.addColorStop(stop.offset, hueCss(stop.hue));
    }

    return gradient;
  }

  /** The same rainbow down the picture instead of across it, and not mirrored. */
  private verticalWaveGradient(now: number, stage: StageData): CanvasGradient {
    const phase = this.hueAt(now, stage) * WAVE_PHASE_TURNS;
    const gradient = this.context.createLinearGradient(0, 0, 0, this.cssHeight);

    for (const stop of rainbowStops(phase)) {
      gradient.addColorStop(stop.offset, hueCss(stop.hue));
    }

    return gradient;
  }

  private staticGradient(side: Side, stage: StageData): CanvasGradient {
    const gradient = this.axisGradient(side, stage);

    for (const stop of STATIC_STOPS) {
      gradient.addColorStop(stop.offset, stop.first ? this.palette.live : this.palette.accent);
    }

    return gradient;
  }

  /**
   * What one side is painted with, for the four styles the room has no equivalent of.
   *
   * `randomBeat` is painted per column, because a column is what knows which colour
   * section it belongs to; it is only answered here for the smooth outline, which has
   * no columns.
   */
  private sidePaint(side: Side, now: number, stage: StageData): string | CanvasGradient {
    switch (stage.color) {
      case 'hueCycle':
        return hueCss(this.hueAt(now, stage));
      case 'hueWave':
        return this.waveGradient(side, now, stage);
      case 'hueWaveVert':
        return this.verticalWaveGradient(now, stage);
      case 'static':
        return this.staticGradient(side, stage);
      case 'randomBeat':
        return rgbCss(this.shown);
    }
  }

  private draw(now: number, stage: StageData): void {
    const size: StageSize = { width: this.cssWidth, height: this.cssHeight };
    const context = this.context;

    // Filled rather than cleared, so the canvas is opaque over whatever the page puts
    // behind it. Always fully, trail or no trail: the reference scene repainted at
    // partial opacity here to smear the picture, and the afterimage below replaces
    // that - an 8-bit canvas cannot quite fade a faint smear out, and a trail drawn from
    // the spectrum is simply not drawn once it has run out.
    this.painted = null;
    context.fillStyle = this.palette.surface;
    context.fillRect(0, 0, size.width, size.height);

    // However many the frame carries, which is the count the analyzer was asked for.
    // Read from the array rather than from `stage.bands` because a frame already in
    // flight when the setting changed carries the old count, and the array is the
    // thing being drawn.
    const columns = this.visual.levels.length;
    if (columns === 0 || size.width <= 0 || size.height <= 0) {
      return;
    }

    // The trail, drawn under the live picture in its own paint, oldest first so each
    // fresher copy lands over the one before it. A copy from before the column count
    // changed is skipped rather than stretched onto columns it does not belong to.
    for (const copy of this.afterimages) {
      if (copy.levels.length === columns) {
        context.globalAlpha = afterimageAlpha(now - copy.atMs, stage.trailMs);
        this.drawShape(copy.levels, size, now, stage);
      }
    }

    context.globalAlpha = 1;

    this.drawShape(this.visual.levels, size, now, stage);
    this.drawFlash(size);
  }

  /**
   * Intensity is the whole distinction between a beat and a strong one: `flashFor`
   * hands them 0.5 and 1, and both then fall on the same curve. Drawn as an edge rather
   * than a wash over the picture, because the picture is the evidence the marker is
   * meant to be judged against.
   */
  private drawFlash(size: StageSize): void {
    if (this.visual.flash <= FLASH_FLOOR) {
      return;
    }

    this.context.globalAlpha = Math.min(1, this.visual.flash);
    this.context.fillStyle = this.palette.accent;
    this.context.fillRect(0, 0, size.width, FLASH_RIM_PX);
    this.context.globalAlpha = 1;
    this.painted = null;
  }

  private drawShape(levels: readonly number[], size: StageSize, now: number, stage: StageData): void {
    if (isSmooth(stage.shape)) {
      this.drawSmooth(levels, size, now, stage);
    } else {
      this.drawBars(levels, size, now, stage);
    }
  }

  private drawBars(levels: readonly number[], size: StageSize, now: number, stage: StageData): void {
    // One colour per light, or the room's one colour where there are no lights to
    // draw - a stream that is not running, or one that has not sent its first frame.
    // The engine sends each light a place on the frequency axis rather than a section
    // index, so a column asks which light owns its frequency instead of which section
    // it falls in. Resolved to strings once a frame rather than per bar, because that
    // is a hundred and twenty-eight allocations a frame for a handful of values.
    //
    // Damped on the way in, so that everything downstream - the section mapping, the
    // per-column lookup, the smooth and pixel paths - draws the same range without
    // each having to remember to. What it costs is one small array a frame, against a
    // whole-screen strobe at fifty frames a second, which is what the room's own
    // pulse depth looks like on a monitor a metre away.
    const lit = this.shownLights.length > 0;
    const colors: SceneColor[] = (lit ? this.shownLights : [this.shown]).map((light) => dampPulse(light));
    const sectionPaints = colors.map((_, index) => rgbCss(sectionColor(colors, index)));

    // The paint per side, resolved once a frame, or null where a column decides it.
    // Only `randomBeat` is per column, because only it has sections: the other four
    // are one colour or one gradient across a whole side, and rebuilding a gradient
    // inside the column loop would make a hundred and twenty-eight of them a frame.
    const sidePaints = new Map<Side, string | CanvasGradient | null>(
      SIDES.map((side) => [side, stage.color === 'randomBeat' ? null : this.sidePaint(side, now, stage)]),
    );

    const plan = planBars({
      levels,
      size,
      shape: stage.shape,
      layout: stage.layout,
      sections: colors.length,
      placements: this.placements,
      lit,
    });

    for (const op of plan) {
      this.paintWith(sidePaints.get(op.side) ?? sectionPaints[op.section] ?? this.palette.live);

      for (const rect of op.rects) {
        this.context.fillRect(rect.x, rect.y, rect.width, rect.height);
      }
    }
  }

  /**
   * One outline through the bar tips, filled once upward or into four quadrants
   * mirrored.
   *
   * Mirrored, the paint is the right-hand one in every quadrant: the transform is
   * what puts a gradient on the left rather than a second gradient built backwards,
   * and two of them would be two chances to disagree.
   */
  private drawSmooth(levels: readonly number[], size: StageSize, now: number, stage: StageData): void {
    const points = planSmooth(levels, size, stage.shape, stage.layout);

    const first = points[0];
    if (first === undefined) {
      return;
    }

    const path = new Path2D();
    path.moveTo(first.x, first.y);

    for (const point of points.slice(1)) {
      path.lineTo(point.x, point.y);
    }

    path.closePath();

    const paint = this.sidePaint('right', now, stage);

    // Nothing to mirror, so one fill and no transform bookkeeping at all.
    if (stage.layout === 'upward') {
      this.paintWith(paint);
      this.context.fill(path);

      return;
    }

    for (const quadrant of QUADRANTS) {
      const transform = quadrantTransform(quadrant, size);

      this.context.save();
      this.context.scale(transform.scaleX, transform.scaleY);
      this.context.translate(transform.translateX, transform.translateY);
      this.context.fillStyle = paint;
      this.context.fill(path);
      this.context.restore();
    }

    // The saves restored a transform, not a fill style.
    this.painted = null;
  }
}
