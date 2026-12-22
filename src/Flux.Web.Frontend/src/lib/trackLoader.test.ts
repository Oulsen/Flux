import assert from 'node:assert/strict';
import { test } from 'node:test';
import { followTrack, sharing } from './trackLoader.ts';
import type { DeckTrack } from './waveform.ts';

const track: DeckTrack = {
  entriesPerSecond: 0,
  lowMidHigh: new Uint8Array(0),
  heightRgb: new Uint8Array(0),
  beatTimesMs: [],
  beatsInBar: [],
};

const settled = (): Promise<void> => new Promise((resolve) => setTimeout(resolve, 20));

test('two askers for one track make one request', async () => {
  let asked = 0;
  const request = sharing(() => {
    asked++;
    return Promise.resolve(track);
  });

  assert.deepEqual(await Promise.all([request('a'), request('a')]), [track, track]);
  await request('b');
  assert.equal(asked, 2);
});

test('a request that failed is made again', async () => {
  let asked = 0;
  const request = sharing(() => (++asked === 1 ? Promise.reject(new Error('gone')) : Promise.resolve(track)));

  assert.equal(await request('a'), null);
  assert.equal(await request('a'), track);
});

test('a track not yet to be had is asked for until it arrives', async () => {
  let asked = 0;
  const arrived: DeckTrack[] = [];

  followTrack('a', (got) => arrived.push(got), () => Promise.resolve(++asked < 3 ? null : track), 1);
  await settled();

  assert.equal(asked, 3);
  assert.deepEqual(arrived, [track]);
});

test('nothing arrives after the asker has stopped', async () => {
  const arrived: DeckTrack[] = [];

  const stop = followTrack('a', (got) => arrived.push(got), () => Promise.resolve(track));
  stop();
  await settled();

  assert.deepEqual(arrived, []);
});
