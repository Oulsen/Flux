import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  barRect,
  barThickness,
  lightAt,
  pixelCapRects,
  sectionOf,
  upwardBarRect,
  upwardPixelCapRect,
  upwardSectionOf,
} from './scene.ts';
import { planBars, planSmooth, quadrantTransform, QUADRANTS, SIDES, type BarPlanInput } from './stageDraw.ts';

const size = { width: 640, height: 360 };

function input(overrides: Partial<BarPlanInput>): BarPlanInput {
  return {
    levels: [0.5, 0, 1, 0.25],
    size,
    shape: 'bars',
    layout: 'upward',
    sections: 2,
    placements: [],
    lit: false,
    ...overrides,
  };
}

test('upward skips silent columns and places the rest exactly as the scene does', () => {
  const plan = planBars(input({}));
  const thickness = barThickness('bars', 'upward');

  assert.equal(plan.length, 3);
  assert.deepEqual(plan[0]?.rects, [upwardBarRect(0, 0.5, size, 4, thickness)]);
  assert.deepEqual(plan[1]?.rects, [upwardBarRect(2, 1, size, 4, thickness)]);
  assert.equal(plan[0]?.section, upwardSectionOf(0, 4, 2));
  assert.equal(plan[1]?.side, 'right');
});

test('pixel keeps its silent columns, because the caps are the picture baseline', () => {
  const plan = planBars(input({ shape: 'pixel' }));

  assert.equal(plan.length, 4);
  assert.deepEqual(plan[1]?.rects, [upwardPixelCapRect(1, 0, size, 4)]);
});

test('mirrored draws each column once per side, right first', () => {
  const plan = planBars(input({ layout: 'mirrored', levels: [0.5, 0.5] }));
  const thickness = barThickness('bars', 'mirrored');

  assert.deepEqual(SIDES, ['right', 'left']);
  assert.deepEqual(plan.map((op) => op.side), ['right', 'left', 'right', 'left']);
  assert.deepEqual(plan[1]?.rects, [barRect(0, 0.5, size, 2, thickness, 'left')]);
  assert.equal(plan[1]?.section, sectionOf(0, 2, 2, 'left'));
});

test('mirrored pixel columns carry both caps', () => {
  const plan = planBars(input({ layout: 'mirrored', shape: 'pixel', levels: [0.5] }));

  assert.deepEqual(plan[0]?.rects, pixelCapRects(0, 0.5, size, 1, 'right'));
  assert.equal(plan[0]?.rects.length, 2);
});

test('with lights, a column takes the light that owns the centre of its span', () => {
  const placements = [0, 0.5, 1];
  const plan = planBars(input({ lit: true, placements, levels: [1, 1, 1, 1] }));

  assert.deepEqual(
    plan.map((op) => op.section),
    [0, 1, 2, 3].map((index) => lightAt(placements, (index + 0.5) / 4)),
  );
});

test('with lights, both mirrored sides share the column light', () => {
  const plan = planBars(input({ layout: 'mirrored', lit: true, placements: [0, 1], levels: [1] }));

  assert.equal(plan[0]?.section, plan[1]?.section);
});

test('an empty frame plans nothing', () => {
  assert.deepEqual(planBars(input({ levels: [] })), []);
});

test('smooth outlines follow the layout', () => {
  const upward = planSmooth([0.5, 1], size, 'smooth', 'upward');
  const mirrored = planSmooth([0.5, 1], size, 'smooth', 'mirrored');

  assert.ok(upward.length > 0);
  assert.notDeepEqual(upward, mirrored);
});

test('each quadrant flips about the canvas centre back onto the canvas', () => {
  assert.equal(QUADRANTS.length, 4);
  assert.deepEqual(quadrantTransform({ x: 1, y: 1 }, size), { scaleX: 1, scaleY: 1, translateX: 0, translateY: 0 });
  assert.deepEqual(quadrantTransform({ x: -1, y: -1 }, size), {
    scaleX: -1,
    scaleY: -1,
    translateX: -640,
    translateY: -360,
  });
});
