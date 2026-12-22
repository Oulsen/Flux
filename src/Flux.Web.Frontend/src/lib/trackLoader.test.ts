import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { test, type TestContext } from 'node:test';
import { followTrack, requestTrack, sharing } from './trackLoader.ts';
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

/** Flux's answer in ten pieces, `gapMs` apart, of which only the first `sent` are sent. */
async function serveTrack(t: TestContext, gapMs: number, sent: number): Promise<void> {
  const body = JSON.stringify({ ...track, threeBand: null, rgb: null, beatTimesMs: [1, 2, 3], beatsInBar: [1, 2, 3] });
  const size = Math.ceil(body.length / 10);
  const server = createServer((_request, response) => {
    let piece = 0;
    const next = (): void => {
      if (piece === 10) {
        response.end();
      } else if (piece < sent) {
        response.write(body.slice(piece * size, ++piece * size));
        setTimeout(next, gapMs);
      }
    };
    next();
  });

  await new Promise<void>((ready) => server.listen(0, '127.0.0.1', ready));
  const { port } = server.address() as AddressInfo;
  const direct = globalThis.fetch;
  t.mock.method(globalThis, 'fetch', (path: string, init?: RequestInit) => direct(`http://127.0.0.1:${port}${path}`, init));
  t.after(() => {
    server.closeAllConnections();
    server.close();
  });
}

test('a request whose connection dies halfway is given up on', { timeout: 5000 }, async (t) => {
  await serveTrack(t, 10, 5);

  await assert.rejects(requestTrack('a', 200));
});

test('a slow connection gets the time it needs', { timeout: 5000 }, async (t) => {
  await serveTrack(t, 60, 10);

  // 600 ms in all, three times what may pass without anything arriving.
  assert.deepEqual((await requestTrack('a', 200))?.beatTimesMs, [1, 2, 3]);
});

test('nothing arrives after the asker has stopped', async () => {
  const arrived: DeckTrack[] = [];

  const stop = followTrack('a', (got) => arrived.push(got), () => Promise.resolve(track));
  stop();
  await settled();

  assert.deepEqual(arrived, []);
});
