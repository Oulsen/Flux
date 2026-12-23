/**
 * Everything the page says to the server, and what it records while it waits.
 *
 * Each command that the server confirms by a broadcast sets the matching pending field
 * on the store first, so the control shows what was asked for until a frame says it
 * happened; the rest are fire and forget. Kept apart from the components so the rules
 * that make two phones safe to use at once - a message is always one complete statement,
 * composed from the server's picture with this page's unconfirmed changes over it - are
 * written once and can be tested without a browser.
 */

import type { ClientMessage, HueData, HueEngineData, StageData } from './protocol.ts';

/** The part of the store a command reads and writes. */
export interface CommandState {
  hue: HueData | null;
  stage: StageData;
  pendingSource: string | null;
  pendingDevice: string | null;
  pendingSensitivity: number | null;
  pendingEngine: Partial<HueEngineData>;
  pendingStage: Partial<StageData>;
}

/** Where messages go; null while there is no socket, in which case they are dropped. */
export interface Outbox {
  send(message: ClientMessage): void;
}

export class FluxCommands {
  private readonly state: CommandState;
  private readonly outbox: () => Outbox | null;

  constructor(state: CommandState, outbox: () => Outbox | null) {
    this.state = state;
    this.outbox = outbox;
  }

  private send(message: ClientMessage): void {
    this.outbox()?.send(message);
  }

  ping = (): void => this.send({ type: 'ping', data: { t: Date.now() } });

  subscribe = (spectrum: boolean, deviceLevels: boolean): void =>
    this.send({ type: 'subscribe', data: { spectrum, deviceLevels } });

  selectSource = (source: string): void => {
    this.state.pendingSource = source;
    this.send({ type: 'selectSource', data: { source } });
  };

  tap = (): void => this.send({ type: 'tap', data: {} });

  anchor = (): void => this.send({ type: 'anchor', data: {} });

  shiftBar = (beats: number): void => this.send({ type: 'shiftBar', data: { beats } });

  setBpm = (bpm: number | null): void => this.send({ type: 'setBpm', data: { bpm } });

  selectAudioDevice = (deviceId: string): void => {
    this.state.pendingDevice = deviceId;
    this.send({ type: 'selectAudioDevice', data: { deviceId } });
  };

  setSensitivity = (sensitivity: number): void => {
    this.state.pendingSensitivity = sensitivity;
    this.send({ type: 'setSensitivity', data: { sensitivity } });
  };

  setReplayPlaying = (playing: boolean): void => this.send({ type: 'setReplayPlaying', data: { playing } });

  seekReplay = (position: number): void => this.send({ type: 'seekReplay', data: { position } });

  discoverBridges = (): void => this.send({ type: 'discoverBridges', data: {} });

  pairBridge = (bridgeId: string): void => this.send({ type: 'pairBridge', data: { bridgeId } });

  selectArea = (areaId: string): void => this.send({ type: 'selectArea', data: { areaId } });

  forgetBridge = (): void => this.send({ type: 'forgetBridge', data: {} });

  startStream = (): void => this.send({ type: 'startStream', data: {} });

  stopStream = (): void => this.send({ type: 'stopStream', data: {} });

  setLatencyOffset = (offsetMs: number): void => this.send({ type: 'setLatencyOffset', data: { offsetMs } });

  holdStrobe = (held: boolean): void => this.send({ type: 'strobe', data: { held } });

  checkUpdate = (): void => this.send({ type: 'checkUpdate', data: {} });

  applyUpdate = (): void => this.send({ type: 'applyUpdate', data: {} });

  forgetPhones = (): void => this.send({ type: 'forgetPhones', data: {} });

  /**
   * Sends one complete statement of how the lights should look, from a change to one
   * part of it.
   *
   * The whole record goes on the wire because that is what the message is, but it is
   * composed from the server's picture with this page's own outstanding changes over
   * it. Composed from the server's picture alone, a control carries the other four
   * fields as this page last heard them, so two phones inside one round trip undo each
   * other field by field.
   */
  setLightSettings = (change: Partial<HueEngineData>): void => {
    if (this.state.hue === null) {
      return;
    }

    this.state.pendingEngine = { ...this.state.pendingEngine, ...change };
    this.send({
      type: 'setLightSettings',
      data: { ...this.state.hue.engine, ...this.state.pendingEngine },
    });
  };

  /**
   * Sends one complete statement of how the stage should draw, from a change to one part.
   *
   * Composed exactly as `setLightSettings` is, and for the same reason: built from the
   * server's picture alone, a control would carry the other three fields as this page
   * last heard them, so two phones inside one round trip undo each other field by field.
   */
  setStage = (change: Partial<StageData>): void => {
    this.state.pendingStage = { ...this.state.pendingStage, ...change };
    this.send({
      type: 'setStageSettings',
      data: { ...this.state.stage, ...this.state.pendingStage },
    });
  };
}
