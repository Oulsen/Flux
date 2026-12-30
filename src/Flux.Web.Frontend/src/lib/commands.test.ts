import assert from 'node:assert/strict';
import { test } from 'node:test';
import { type CommandState, FluxCommands } from './commands.ts';
import type { ClientMessage, HueData, StageData } from './protocol.ts';

const stage: StageData = { layout: 'upward', shape: 'bars', color: 'static', bands: 64, trailMs: 0, hueSpeed: 20 };

const engine = {
  palette: 'random',
  colorChangeBars: 4,
  pulseMs: 240,
  brightness: 100,
  pulseDepth: 50,
  colorCount: 1,
  colorLayout: 'radial',
  strobe: false,
  strobeCycle: 50,
  followPhrases: true,
  movement: 'calm',
} as const;

function setup(hue: boolean) {
  const sent: ClientMessage[] = [];
  const state: CommandState = {
    hue: hue ? ({ engine } as unknown as HueData) : null,
    stage,
    pendingSource: null,
    pendingDevice: null,
    pendingSensitivity: null,
    pendingEngine: {},
    pendingStage: {},
  };

  return { sent, state, commands: new FluxCommands(state, () => ({ send: (message) => sent.push(message) })) };
}

test('a source selection is pending until a snapshot says it happened, and goes on the wire', () => {
  const { sent, state, commands } = setup(false);
  commands.selectSource('audio');

  assert.equal(state.pendingSource, 'audio');
  assert.deepEqual(sent, [{ type: 'selectSource', data: { source: 'audio' } }]);
});

test('a light change carries every other field, with unconfirmed changes over the server picture', () => {
  const { sent, state, commands } = setup(true);
  commands.setLightSettings({ palette: 'neon' });
  commands.setLightSettings({ brightness: 40 });

  assert.deepEqual(state.pendingEngine, { palette: 'neon', brightness: 40 });
  assert.deepEqual(sent[1], { type: 'setLightSettings', data: { ...engine, palette: 'neon', brightness: 40 } });
});

test('a light change with no bridge picture sends nothing and records nothing', () => {
  const { sent, state, commands } = setup(false);
  commands.setLightSettings({ palette: 'neon' });

  assert.deepEqual(sent, []);
  assert.deepEqual(state.pendingEngine, {});
});

test('a stage change is one complete statement built over the pending changes', () => {
  const { sent, commands } = setup(false);
  commands.setStage({ shape: 'pixel' });
  commands.setStage({ bands: 32 });

  assert.deepEqual(sent[1], { type: 'setStageSettings', data: { ...stage, shape: 'pixel', bands: 32 } });
});

test('device and sensitivity requests are pending too', () => {
  const { state, commands } = setup(false);
  commands.selectAudioDevice('d1');
  commands.setSensitivity(70);

  assert.equal(state.pendingDevice, 'd1');
  assert.equal(state.pendingSensitivity, 70);
});

test('with no socket a command is dropped but its pending record stands', () => {
  const state: CommandState = { ...setup(false).state };
  const commands = new FluxCommands(state, () => null);
  commands.selectSource('link');
  commands.tap();

  assert.equal(state.pendingSource, 'link');
});

test('fire and forget commands send their documented messages', () => {
  const { sent, commands } = setup(false);
  commands.tap();
  commands.shiftBar(-1);
  commands.setBpm(null);
  commands.holdStrobe(true);
  commands.subscribe(true, false);

  assert.deepEqual(sent, [
    { type: 'tap', data: {} },
    { type: 'shiftBar', data: { beats: -1 } },
    { type: 'setBpm', data: { bpm: null } },
    { type: 'strobe', data: { held: true } },
    { type: 'subscribe', data: { spectrum: true, deviceLevels: false } },
  ]);
});

test('the replay controls go on the wire and wait for the replay frame', () => {
  const { sent, commands } = setup(false);
  commands.setReplayPlaying(true);
  commands.seekReplay(754);

  assert.deepEqual(sent, [
    { type: 'setReplayPlaying', data: { playing: true } },
    { type: 'seekReplay', data: { position: 754 } },
  ]);
});
