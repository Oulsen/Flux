/**
 * Where the stage's rectangles and outlines go, with no canvas anywhere near it.
 *
 * `StagePainter` owns what only a context can do: gradients, fill styles, the
 * redraw loop. Which columns draw, in which order, under which colour section and
 * as which rectangles is arithmetic, and it is here so a test can settle it. The
 * order of the plan is the order of the draw calls, which is what keeps a
 * repaint-on-change fill style correct: two neighbours sharing a paint cost one
 * assignment.
 */

import {
  barRect,
  barThickness,
  lightAt,
  pixelCapRects,
  sectionOf,
  smoothPoints,
  smoothStride,
  upwardBarRect,
  upwardPixelCapRect,
  upwardSectionOf,
  upwardSmoothPoints,
  type Point,
  type Rect,
  type Side,
  type StageSize,
} from './scene.ts';
import type { StageLayout, StageShape } from './protocol.ts';

/** Both halves of the mirrored picture, in the order they are drawn. */
export const SIDES: readonly Side[] = ['right', 'left'];

/**
 * The four quadrants a smooth outline is filled into, as sign pairs.
 *
 * One path filled four times under mirroring transforms rather than four paths, which
 * is both cheaper and the only arrangement in which the quadrants cannot disagree
 * about where a bar tip was.
 */
export const QUADRANTS: readonly { x: number; y: number }[] = [
  { x: 1, y: 1 },
  { x: 1, y: -1 },
  { x: -1, y: 1 },
  { x: -1, y: -1 },
];

/** One fill: the side it paints (always `right` upward), its colour section and its rectangles. */
export interface BarOp {
  side: Side;
  section: number;
  rects: Rect[];
}

export interface BarPlanInput {
  levels: readonly number[];
  size: StageSize;
  shape: StageShape;
  layout: StageLayout;
  /** How many colours the picture is split into, which is at least one. */
  sections: number;
  /** Where each light listens; consulted only when `lit`. */
  placements: readonly number[];
  /** Whether there are lights to take a column's colour from, rather than the scene's own sections. */
  lit: boolean;
}

/**
 * Which light paints a column, or null when the room is one colour.
 *
 * The column's centre and not its left edge: a column covers a span of the spectrum,
 * and asking about its edge biases every one of them downward by half a column.
 */
function columnLight(input: BarPlanInput, index: number, columns: number): number | null {
  return input.lit ? lightAt(input.placements, (index + 0.5) / Math.max(1, columns)) : null;
}

/**
 * The fills for one picture of bars, in draw order.
 *
 * A silent column is skipped under the bar styles, where a zero-height rectangle is a
 * wasted call. `pixel` is the exception: its caps sit on the axis and are the baseline
 * of the picture.
 */
export function planBars(input: BarPlanInput): BarOp[] {
  const columns = input.levels.length;
  const pixel = input.shape === 'pixel';
  const thickness = barThickness(input.shape, input.layout);
  const ops: BarOp[] = [];

  for (let index = 0; index < columns; index++) {
    const level = input.levels[index] ?? 0;

    if (level <= 0 && !pixel) {
      continue;
    }

    const light = columnLight(input, index, columns);

    if (input.layout === 'upward') {
      const section = light ?? upwardSectionOf(index, columns, input.sections);
      const rect = pixel
        ? upwardPixelCapRect(index, level, input.size, columns)
        : upwardBarRect(index, level, input.size, columns, thickness);

      ops.push({ side: 'right', section, rects: [rect] });
      continue;
    }

    // Mirrored, both halves show the same light for a column, where the scene's
    // sections deliberately offset the left half by half of them. The scene was
    // colouring a strip by position and Flux is previewing a frequency: the picture
    // is mirrored about the centre, so the same column is the same part of the
    // spectrum on both sides and therefore the same light.
    for (const side of SIDES) {
      const section = light ?? sectionOf(index, columns, input.sections, side);
      const rects = pixel
        ? pixelCapRects(index, level, input.size, columns, side)
        : [barRect(index, level, input.size, columns, thickness, side)];

      ops.push({ side, section, rects });
    }
  }

  return ops;
}

/** The outline through the bar tips for the smooth shapes, in the layout's own arrangement. */
export function planSmooth(
  levels: readonly number[],
  size: StageSize,
  shape: StageShape,
  layout: StageLayout,
): Point[] {
  const columns = levels.length;
  const stride = smoothStride(shape);

  return layout === 'upward'
    ? upwardSmoothPoints(levels, size, columns, stride)
    : smoothPoints(levels, size, columns, stride);
}

/**
 * The scale and translation that bring one quadrant's copy of a mirrored outline back
 * over the canvas.
 *
 * Applied after the scale and therefore in the flipped space, which is what brings the
 * mirrored copy back over the canvas instead of off the edge of it.
 */
export function quadrantTransform(
  quadrant: { x: number; y: number },
  size: StageSize,
): { scaleX: number; scaleY: number; translateX: number; translateY: number } {
  return {
    scaleX: quadrant.x,
    scaleY: quadrant.y,
    translateX: quadrant.x < 0 ? -size.width : 0,
    translateY: quadrant.y < 0 ? -size.height : 0,
  };
}
