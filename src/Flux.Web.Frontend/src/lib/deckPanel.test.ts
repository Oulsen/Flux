import assert from 'node:assert/strict';
import { test } from 'node:test';
import { beatInBar, formatTimeLeft, showsDeck, timeLeftMs, trackLengthMs, trackName } from './deckPanel.ts';
import type { DeckData } from './protocol.ts';
import type { DeckTrack } from './waveform.ts';

const deck: DeckData = { number: 1, track: 't', positionMs: 0, rate: 1, playing: true };

// Ten seconds of waveform and a grid of six beats, half a second apart, starting on beat 3.
const track: DeckTrack = {
  entriesPerSecond: 150,
  lowMidHigh: new Uint8Array(1500 * 3),
  heightRgb: new Uint8Array(0),
  beatTimesMs: [100, 600, 1100, 1600, 2100, 2600],
  beatsInBar: [3, 4, 1, 2, 3, 4],
};

test('a track is called by its title, and by its file only when the title is not known', () => {
  assert.deepEqual(trackName({ ...deck, title: 'Invented', fileName: 'a file' }), { text: 'Invented', kind: 'title' });
  assert.deepEqual(trackName({ ...deck, title: null, fileName: 'a file' }), { text: 'a file', kind: 'file' });
  assert.equal(trackName(deck).kind, 'none');
});

test('the length comes from whichever waveform the track has', () => {
  assert.equal(trackLengthMs(track), 10_000);
  assert.equal(trackLengthMs({ ...track, lowMidHigh: new Uint8Array(0), heightRgb: new Uint8Array(300 * 4) }), 2000);
  assert.equal(trackLengthMs({ ...track, lowMidHigh: new Uint8Array(0) }), null);
  assert.equal(trackLengthMs({ ...track, entriesPerSecond: 0 }), null);
});

test('the time left runs from the whole track down to nothing', () => {
  assert.equal(timeLeftMs(track, -20), 10_000);
  assert.equal(timeLeftMs(track, 4000), 6000);
  assert.equal(timeLeftMs(track, 12_000), 0);
  assert.equal(timeLeftMs({ ...track, entriesPerSecond: 0 }, 0), null);
});

test('the beat in the bar is the grid\'s, and counts on past the grid', () => {
  assert.equal(beatInBar(track, 0), null);
  assert.equal(beatInBar(track, 100), 3);
  assert.equal(beatInBar(track, 1150), 1);
  assert.equal(beatInBar(track, 2650), 4);
  assert.equal(beatInBar(track, 3150), 1);
  assert.equal(beatInBar({ ...track, beatTimesMs: [], beatsInBar: [] }, 100), null);
});

test('the time left reads as minutes and seconds, rounded up', () => {
  assert.equal(formatTimeLeft(187_000), '3:07');
  assert.equal(formatTimeLeft(59_001), '1:00');
  assert.equal(formatTimeLeft(0), '0:00');
  assert.equal(formatTimeLeft(null), '--');
});

test('the beat keeps its pace past a grid whose last beats share one time', () => {
  const piled = { ...track, beatTimesMs: [1000, 1200, 1200, 1200], beatsInBar: [1, 2, 3, 4] };
  assert.equal(beatInBar(piled, 1201), 4);
  assert.equal(beatInBar(piled, 1204), 4);
  assert.equal(beatInBar(piled, 1401), 1);
});

test('the deck is only shown while the beat can be the one rekordbox plays', () => {
  assert.deepEqual(['rekordbox', 'link', 'audio', 'manual', null].map(showsDeck), [true, true, false, false, false]);
});
