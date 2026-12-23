import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  decodeAudio,
  decodeBeat,
  decodeDevices,
  decodeError,
  decodeHello,
  decodeHue,
  decodePhone,
  decodePong,
  decodeReplay,
  decodeProtocolVersion,
  decodeSpectrum,
  decodeStage,
  decodeState,
  decodeUpdate,
} from './protocol.ts';

const state = {
  source: 'link',
  sourceState: 'live',
  sources: [],
  alignment: { aligned: false, method: null },
  grid: null,
  light: null,
  diagnostics: { reanchorMaxBeats: 0 },
  preview: null,
};

test('a hello without a phone address reads as one from an older server', () => {
  const hello = decodeHello({ protocol: 2, app: '0.6.0', quantum: 4, stateHz: 20 });
  assert.equal(hello?.protocol, 2);
  assert.equal(hello?.phoneUrl ?? null, null);
});

test('a hello missing a field the store reads is rejected', () => {
  assert.equal(decodeHello({ protocol: 2, app: '0.6.0', quantum: 4 }), null);
  assert.equal(decodeHello({ protocol: '2', app: '0.6.0', quantum: 4, stateHz: 20 }), null);
});

test('the version still reads from a hello another protocol version shaped differently', () => {
  const fromElsewhere = { protocol: 3, app: '0.9.0' };
  assert.equal(decodeHello(fromElsewhere), null);
  assert.equal(decodeProtocolVersion(fromElsewhere), 3);
  assert.equal(decodeProtocolVersion({ protocol: '3' }), null);
  assert.equal(decodeProtocolVersion(null), null);
});

test('no decoder accepts a payload that is not an object', () => {
  const decoders = [
    decodeHello, decodeUpdate, decodeState, decodeDevices, decodePhone, decodeAudio,
    decodeReplay, decodeStage, decodeHue, decodeSpectrum, decodeBeat, decodePong, decodeError,
  ];
  for (const decode of decoders) {
    for (const bad of [undefined, null, 'x', 4, [], [1]]) {
      assert.equal(decode(bad), null);
    }
  }
});

test('a state absent its optional frames reads them as null', () => {
  const { preview, ...bare } = state;
  assert.equal(preview, null);
  const decoded = decodeState({ ...bare, grid: undefined });
  assert.equal(decoded?.grid, null);
  assert.equal(decoded?.light, null);
  assert.equal(decoded?.preview, null);
});

test('a state says whether a dropped stream is being reopened, and an older server never does', () => {
  assert.equal(decodeState(state)?.reopening, false);
  assert.equal(decodeState({ ...state, reopening: true })?.reopening, true);
  assert.equal(decodeState({ ...state, reopening: 'yes' }), null);
});

test('a state whose sources are not a list is rejected', () => {
  assert.equal(decodeState({ ...state, sources: 'link' }), null);
  assert.equal(decodeState({ ...state, diagnostics: null }), null);
});

test('a state keeps a deck and fields it was not told about', () => {
  const deck = { number: 1, track: 't', positionMs: 0, rate: 1, playing: true };
  const decoded = decodeState({ ...state, deck, extra: 1 });
  assert.deepEqual(decoded?.deck, deck);
});

test('a deck detail of the wrong kind is unknown rather than the end of the frame', () => {
  const deck = { number: 1, track: 't', positionMs: 0, rate: 1, playing: true };
  const decoded = decodeState({ ...state, deck: { ...deck, bpm: '128', title: 4, artist: null, key: '8A' } });
  assert.deepEqual(decoded?.deck, { ...deck, bpm: null, title: null, artist: null, key: '8A' });
});

test('an update with no version reads it as null', () => {
  assert.deepEqual(decodeUpdate({ status: 'current' }), { status: 'current', version: null });
  assert.equal(decodeUpdate({ version: '1.0.0' }), null);
});

test('a phone frame with a null address is accepted and a missing one reads as null', () => {
  assert.deepEqual(decodePhone({ phoneUrl: null }), { phoneUrl: null });
  assert.deepEqual(decodePhone({}), { phoneUrl: null });
  assert.equal(decodePhone({ phoneUrl: 5 }), null);
});

test('a devices frame needs its list', () => {
  assert.deepEqual(decodeDevices({ devices: [] }), { devices: [] });
  assert.equal(decodeDevices({ devices: null }), null);
});

test('an audio frame needs a numeric sensitivity', () => {
  assert.deepEqual(decodeAudio({ sensitivity: 50 }), { sensitivity: 50 });
  assert.equal(decodeAudio({ sensitivity: '50' }), null);
});

test('a stage frame needs every field it replaces the stage with', () => {
  const stage = { layout: 'upward', shape: 'bars', color: 'static', bands: 64, trailMs: 0, hueSpeed: 20 };
  assert.deepEqual(decodeStage(stage), stage);
  assert.equal(decodeStage({ ...stage, hueSpeed: undefined }), null);
});

test('a hue frame needs its engine and lists', () => {
  const hue = { state: 'ready', bridge: null, discovered: [], areas: [], selectedAreaId: null, latencyOffsetMs: 0, engine: {} };
  assert.deepEqual(decodeHue(hue), hue);
  assert.equal(decodeHue({ ...hue, engine: null }), null);
  assert.equal(decodeHue({ ...hue, areas: {} }), null);
});

test('a spectrum frame keeps its identity so the visualizer can tell frames apart', () => {
  const frame = { bins: [1, 2], kick: 0, mids: 0, highs: 0, flux: 0, beat: 'none' };
  assert.equal(decodeSpectrum(frame), frame);
  assert.equal(decodeSpectrum({ ...frame, bins: 'x' }), null);
});

test('a beat frame needs all four of its fields', () => {
  const beat = { index: 1, positionInBar: 1, barAligned: true, bpm: 120 };
  assert.equal(decodeBeat(beat), beat);
  assert.equal(decodeBeat({ index: 1 }), null);
});

test('a pong needs its echoed time', () => {
  assert.deepEqual(decodePong({ t: 5 }), { t: 5 });
  assert.equal(decodePong({}), null);
});

test('an error needs a code and a message', () => {
  assert.deepEqual(decodeError({ code: 'x', message: 'y' }), { code: 'x', message: 'y' });
  assert.equal(decodeError({ code: 'x' }), null);
});

test('a replay frame needs its position, its length and whether it plays', () => {
  const frame = { position: 1.5, duration: 90, playing: false };

  assert.deepEqual(decodeReplay(frame), frame);
  assert.equal(decodeReplay({ position: 1.5, duration: 90 }), null);
});
