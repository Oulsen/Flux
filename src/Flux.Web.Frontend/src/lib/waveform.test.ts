import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  bandHeight,
  beatAt,
  beatMarks,
  decodeTrack,
  type DeckTrack,
  drawsRgb,
  fluxDownbeat,
  isFluxDownbeat,
  peakOver,
  playheadAt,
  rgbBar,
  rgbOver,
  settleOffset,
  SteadyPlayhead,
  SETTLE_MS,
  SNAP_MS,
  viewSpanMs,
} from './waveform.ts';

const deck = { number: 2, track: 'abc', positionMs: 1000, rate: 1.05, playing: true };

test('a playing deck carries on at its own rate between frames', () => {
  assert.equal(playheadAt({ deck, receivedAt: 500 }, 600), 1000 + 100 * 1.05);
});

test('a stopped deck stays where it stopped', () => {
  assert.equal(playheadAt({ deck: { ...deck, playing: false }, receivedAt: 500 }, 900), 1000);
});

test('a frame from the future does not run the playhead backwards', () => {
  assert.equal(playheadAt({ deck, receivedAt: 600 }, 500), 1000);
});

test('a jitter is absorbed and fades, and a seek is taken at once', () => {
  // A frame 40 ms behind the one before: drawn where it was, then fading.
  const absorbed = settleOffset(0, 40, 0);
  assert.equal(absorbed, 40);
  assert.ok(Math.abs(settleOffset(absorbed, 0, SETTLE_MS) - 40 / Math.E) < 1e-9);
  assert.equal(settleOffset(0, SNAP_MS + 1, 0), 0);
});

test('with no new frame there is no correction, so a steady deck is drawn where it is', () => {
  // The old easing trailed a moving target by a share of each frame's motion; an offset
  // with nothing to absorb stays at zero whatever the frame rate.
  let offset = 0;
  for (let frame = 0; frame < 120; frame++) {
    offset = settleOffset(offset, 0, 1000 / 60);
  }

  assert.equal(offset, 0);
});

test('the grid beat at a moment counts from 0 and on past both ends', () => {
  const beats = [100, 600, 1100, 1600];
  assert.equal(beatAt(beats, 100), 0);
  assert.equal(beatAt(beats, 850), 1.5);
  assert.equal(beatAt(beats, 1600), 3);
  assert.equal(beatAt(beats, 2100), 4);
  assert.equal(beatAt(beats, -400), -1);
});

test("Flux's bar 1 is found on the grid from the same frame", () => {
  // The playhead on grid beat 6.02, Flux on beat 2 of its bar at beat 1033.03: Flux's
  // beat 1033 is grid beat 6, so its bar 1 is grid beat 5.
  assert.equal(fluxDownbeat(6.02, 1033.03, 2), 5);
  assert.ok(isFluxDownbeat(9, 5, 4));
  assert.ok(isFluxDownbeat(1, 5, 4));
  assert.ok(!isFluxDownbeat(6, 5, 4));
});

test('a few milliseconds either side of a beat pair the same two beats', () => {
  // The same moment read either side of a beat: the deck just past grid beat 6 while
  // Flux is just short of its beat 1034 (bar 1 on 1033), or the other way round. Both
  // put Flux's bar 1 on grid beat 5.
  assert.equal(fluxDownbeat(6.01, 1033.99, 1), 5);
  assert.equal(fluxDownbeat(5.99, 1034.01, 2), 5);
});

test('a pixel covering several columns shows the peak of each band among them', () => {
  const heights = new Uint8Array([1, 2, 3, 9, 0, 1, 4, 8, 0]);
  assert.deepEqual(peakOver(heights, 0, 3), [9, 8, 3]);
  assert.deepEqual(peakOver(heights, 1.2, 1.4), [9, 0, 1]);
  assert.deepEqual(peakOver(heights, 5, 9), [0, 0, 0]);
  assert.deepEqual(peakOver(heights, -40, -39), [0, 0, 0]);
});

test('a track decodes both waveforms from base64, and has none where one is null', () => {
  const track = decodeTrack({
    entriesPerSecond: 150,
    threeBand: btoa('\x1e\x0a\x14'),
    rgb: null,
    beatTimesMs: [0],
    beatsInBar: [1],
  });
  assert.deepEqual([...track.lowMidHigh], [30, 10, 20]);
  assert.equal(track.heightRgb.length, 0);
});

test('a track answered before a waveform field existed reads as having none of it', () => {
  const old = { entriesPerSecond: 150, waveform: btoa(''), beatTimesMs: [0, 500], beatsInBar: [1, 2] };
  const track = decodeTrack(old as unknown as Parameters<typeof decodeTrack>[0]);
  assert.equal(track.heightRgb.length, 0);
  assert.equal(track.lowMidHigh.length, 0);
  assert.deepEqual(track.beatTimesMs, [0, 500]);
});

test('an RGB pixel shows the tallest column under it in that column\'s colour', () => {
  const columns = new Uint8Array([4, 7, 0, 0, 20, 0, 0, 7, 9, 0, 7, 0]);
  assert.deepEqual(rgbOver(columns, 0, 3), [20, 0, 0, 7]);
  assert.deepEqual(rgbOver(columns, 2, 2.5), [9, 0, 7, 0]);
  assert.equal(rgbOver(columns, 5, 8), null);
  assert.equal(rgbOver(columns, -40, -39), null);
});

const barTrack: DeckTrack = {
  entriesPerSecond: 100,
  lowMidHigh: new Uint8Array(0),
  heightRgb: new Uint8Array(0),
  beatTimesMs: [0, 500, 1000, 1500],
  beatsInBar: [1, 2, 3, 4],
};

test('the strip shows four seconds on a phone and twelve on a wide screen', () => {
  assert.equal(viewSpanMs(100), 4000);
  assert.equal(viewSpanMs(900), 6000);
  assert.equal(viewSpanMs(5000), 12000);
});

test('the RGB waveform is drawn when asked for, or when it is the only one', () => {
  const both = { ...barTrack, heightRgb: new Uint8Array(4), lowMidHigh: new Uint8Array(3) };

  assert.equal(drawsRgb(both, 'rgb'), true);
  assert.equal(drawsRgb(both, '3-band'), false);
  assert.equal(drawsRgb({ ...both, lowMidHigh: new Uint8Array(0) }, '3-band'), true);
  assert.equal(drawsRgb({ ...both, heightRgb: new Uint8Array(0) }, 'rgb'), false);
});

test('an RGB column draws at its share of the half height in its own colour index', () => {
  const column = new Uint8Array([31, 7, 0, 3]);

  assert.deepEqual(rgbBar(column, 0, 1, 40), { height: 40, style: (7 * 8 + 0) * 8 + 3 });
  assert.equal(rgbBar(new Uint8Array([0, 7, 7, 7]), 0, 1, 40), null);
  assert.equal(rgbBar(column, -3, 0, 40), null);
});

test('a band column draws at its share of the half height, and nothing before the track', () => {
  const bands = new Uint8Array([127, 64, 0]);

  assert.equal(bandHeight(bands, 0, 1, 0, 50), 50);
  assert.equal(bandHeight(bands, 0, 1, 2, 50), 0);
  assert.equal(bandHeight(bands, -5, -1, 0, 50), 0);
});

test('beat marks cover the visible span, the track downbeats and Flux bar 1', () => {
  const marks = beatMarks(barTrack, 250, 1000, 10, 0, 4);

  assert.deepEqual(marks.map((mark) => mark.x), [-25, 25, 75, 125]);
  assert.deepEqual(marks.map((mark) => mark.trackDownbeat), [true, false, false, false]);
  assert.deepEqual(marks.map((mark) => mark.fluxDownbeat), [true, false, false, false]);
});

test('beat marks with no Flux bar 1 mark none, and a track with no grid has no marks', () => {
  assert.ok(beatMarks(barTrack, 0, 2000, 10, null, 4).every((mark) => !mark.fluxDownbeat));
  assert.deepEqual(beatMarks({ ...barTrack, beatTimesMs: [], beatsInBar: [] }, 0, 2000, 10, null, 4), []);
});

test('a late frame does not turn the shown playhead back', () => {
  const playhead = new SteadyPlayhead();
  const steady = { ...deck, rate: 1 };
  playhead.at({ deck: steady, receivedAt: 0 }, 0);
  const before = playhead.at({ deck: steady, receivedAt: 0 }, 60);

  // Says 1050 at a moment the page had already carried on to 1080.
  const late = { deck: { ...steady, positionMs: 1050 }, receivedAt: 80 };
  let shown = before;
  for (let now = 80; now <= 1000; now += 16) {
    const next = playhead.at(late, now);
    assert.ok(next >= shown, `stepped back from ${shown} to ${next} at ${now}`);
    shown = next;
  }

  assert.ok(Math.abs(shown - playheadAt(late, 992)) < 1);
});

test('a seek and another track are shown where they are at once', () => {
  const playhead = new SteadyPlayhead();
  playhead.at({ deck, receivedAt: 0 }, 0);

  assert.equal(playhead.at({ deck: { ...deck, positionMs: 60_000 }, receivedAt: 50 }, 50), 60_000);
  assert.equal(playhead.at({ deck: { ...deck, track: 'other', positionMs: 59_900 }, receivedAt: 60 }, 60), 59_900);
});

test('a grid whose last beats share one time counts on at the last interval it had', () => {
  assert.equal(beatAt([1000, 1200, 1200, 1200], 1300), 3.5);
  assert.equal(beatAt([1000, 1000], 1250), 1.5);
});
