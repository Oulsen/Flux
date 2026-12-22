import assert from 'node:assert/strict';
import { test, type TestContext } from 'node:test';
import { askAdmission, FluxSocket, socketUrl, type Admission, type ConnectionState } from './socket.ts';
import type { RawMessage } from './protocol.ts';

type Listener = (event: unknown) => void;

/**
 * A WebSocket the test drives by hand: nothing connects until a test says it did, and
 * nothing closes until a test says so, which is the only way to reach the moments a
 * real network produces rarely - a close that never arrives, a close that arrives late.
 */
class FakeWebSocket {
  static readonly OPEN = 1;
  static instances: FakeWebSocket[] = [];

  readonly url: string;
  readyState = 0;
  readonly sent: string[] = [];
  closeCalls = 0;
  readonly #listeners = new Map<string, Listener[]>();

  constructor(url: string) {
    this.url = url;
    FakeWebSocket.instances.push(this);
  }

  addEventListener(type: string, listener: Listener): void {
    this.#listeners.set(type, [...(this.#listeners.get(type) ?? []), listener]);
  }

  send(data: string): void {
    this.sent.push(data);
  }

  close(): void {
    this.closeCalls += 1;
  }

  open(): void {
    this.readyState = FakeWebSocket.OPEN;
    this.#emit('open', {});
  }

  receive(text: string): void {
    this.#emit('message', { data: text });
  }

  drop(): void {
    this.#emit('close', {});
  }

  #emit(type: string, event: unknown): void {
    for (const listener of this.#listeners.get(type) ?? []) {
      listener(event);
    }
  }
}

interface Rig {
  readonly socket: FluxSocket;
  readonly states: ConnectionState[];
  readonly messages: RawMessage[];
  /** The newest connection attempt. */
  readonly latest: () => FakeWebSocket;
  readonly tick: (ms: number) => void;
  /** How often the page asked why it did not get in. */
  readonly asked: () => number;
}

/** Lets an answer that is already there arrive. */
const settle = (): Promise<void> => new Promise((resolve) => setImmediate(resolve));

/**
 * Builds a socket on fake sockets and fake timers. The jitter is pinned to its top, so a
 * retry waits exactly the backoff step, and the real globals come back when the test
 * ends.
 */
function rig(t: TestContext, admission: () => Admission | Promise<Admission> = () => 'unknown'): Rig {
  const real = globalThis.WebSocket;
  FakeWebSocket.instances = [];
  globalThis.WebSocket = FakeWebSocket as unknown as typeof WebSocket;
  t.after(() => {
    globalThis.WebSocket = real;
  });

  t.mock.timers.enable({ apis: ['setTimeout'] });
  t.mock.method(Math, 'random', () => 1);

  const states: ConnectionState[] = [];
  const messages: RawMessage[] = [];
  let asked = 0;
  const socket = new FluxSocket('ws://flux.test/ws', {
    connection: (state) => states.push(state),
    message: (message) => messages.push(message),
  }, async () => {
    asked += 1;
    return admission();
  });
  t.after(() => socket.stop());

  return {
    socket,
    states,
    messages,
    latest: () => FakeWebSocket.instances.at(-1)!,
    tick: (ms) => t.mock.timers.tick(ms),
    asked: () => asked,
  };
}

test('starting opens one connection to the given address and reports connecting', (t) => {
  const { socket, states, latest } = rig(t);

  socket.start();

  assert.equal(FakeWebSocket.instances.length, 1);
  assert.equal(latest().url, 'ws://flux.test/ws');
  assert.deepEqual(states, ['connecting']);
});

test('an established connection is reported open', (t) => {
  const { socket, states, latest } = rig(t);

  socket.start();
  latest().open();

  assert.deepEqual(states, ['connecting', 'open']);
});

test('a dropped connection is reported closed and retried after the first backoff step', (t) => {
  const { socket, states, latest, tick } = rig(t);
  socket.start();
  latest().open();

  latest().drop();
  assert.deepEqual(states, ['connecting', 'open', 'closed']);
  assert.equal(FakeWebSocket.instances.length, 1);

  tick(499);
  assert.equal(FakeWebSocket.instances.length, 1);

  tick(1);
  assert.equal(FakeWebSocket.instances.length, 2);
  assert.deepEqual(states, ['connecting', 'open', 'closed', 'connecting']);
});

test('the wait doubles with each failed attempt and stops growing at ten seconds', (t) => {
  const { socket, latest, tick } = rig(t);
  socket.start();

  // The attempts never open, so the counter keeps climbing.
  const waits = [500, 1000, 2000, 4000, 8000, 10_000, 10_000];
  for (const [attempt, wait] of waits.entries()) {
    const before = FakeWebSocket.instances.length;
    latest().drop();

    tick(wait - 1);
    assert.equal(FakeWebSocket.instances.length, before, `attempt ${attempt} came early`);

    tick(1);
    assert.equal(FakeWebSocket.instances.length, before + 1, `attempt ${attempt} did not come on time`);
  }
});

test('a connection that opens starts the backoff over', (t) => {
  const { socket, latest, tick } = rig(t);
  socket.start();

  latest().drop();
  tick(500);
  latest().drop();
  tick(1000);
  latest().open();

  latest().drop();
  const before = FakeWebSocket.instances.length;
  tick(500);

  assert.equal(FakeWebSocket.instances.length, before + 1);
});

test('a second close event from the same connection does not schedule a second retry', (t) => {
  const { socket, latest, tick } = rig(t);
  socket.start();
  const first = latest();

  first.drop();
  first.drop();
  tick(10_000);

  assert.equal(FakeWebSocket.instances.length, 2);
});

test('a connection that falls silent for five seconds is declared dead, closed and retried', (t) => {
  const { socket, states, latest, tick } = rig(t);
  socket.start();
  const silent = latest();
  silent.open();

  tick(4_999);
  assert.deepEqual(states, ['connecting', 'open']);

  tick(1);
  assert.deepEqual(states, ['connecting', 'open', 'closed']);
  assert.equal(silent.closeCalls, 1);

  tick(500);
  assert.equal(FakeWebSocket.instances.length, 2);
});

test('every frame that arrives pushes the silence deadline back', (t) => {
  const { socket, states, latest, tick } = rig(t);
  socket.start();
  latest().open();

  for (let frame = 0; frame < 4; frame += 1) {
    tick(4_000);
    latest().receive('{"type":"state","data":{}}');
  }

  assert.deepEqual(states, ['connecting', 'open']);
});

test('an attempt that never produces a frame is declared dead as well', (t) => {
  const { socket, states, tick } = rig(t);
  socket.start();

  tick(5_000);

  assert.deepEqual(states, ['connecting', 'closed']);
});

test('a late close event from a replaced connection does not tear down its replacement', (t) => {
  const { socket, states, latest, tick } = rig(t);
  socket.start();
  const zombie = latest();

  tick(5_000);
  tick(500);
  const replacement = latest();
  replacement.open();
  const before = [...states];

  zombie.drop();
  tick(1_000);

  assert.deepEqual(states, before);
  assert.equal(FakeWebSocket.instances.length, 2);
});

test('stopping cancels a pending retry and closes the connection', (t) => {
  const { socket, latest, tick } = rig(t);
  socket.start();
  const first = latest();
  first.drop();

  socket.stop();
  tick(10_000);

  assert.equal(FakeWebSocket.instances.length, 1);

  socket.start();
  const second = latest();
  second.open();
  socket.stop();
  assert.equal(second.closeCalls, 1);
});

test('starting again after a stop connects afresh', (t) => {
  const { socket, states, tick } = rig(t);
  socket.start();
  socket.stop();

  socket.start();

  assert.equal(FakeWebSocket.instances.length, 2);
  assert.deepEqual(states, ['connecting', 'connecting']);

  tick(1_000);
});

test('frames are passed on as messages and text that is not a message is dropped', (t) => {
  const { socket, messages, latest } = rig(t);
  socket.start();
  latest().open();

  latest().receive('{"type":"state","data":{"a":1}}');
  latest().receive('not json');
  latest().receive('42');
  latest().receive('{"data":1}');

  assert.deepEqual(messages, [{ type: 'state', data: { a: 1 } }]);
});

test('a message is sent as JSON only while the connection is open', (t) => {
  const { socket, latest } = rig(t);
  socket.send({ type: 'tap', data: {} });

  socket.start();
  socket.send({ type: 'tap', data: {} });
  assert.deepEqual(latest().sent, []);

  latest().open();
  socket.send({ type: 'tap', data: {} });
  assert.deepEqual(latest().sent, ['{"type":"tap","data":{}}']);
});

test('the socket address follows the page: secure pages get wss and the same host', (t) => {
  const real = globalThis.window;
  t.after(() => {
    globalThis.window = real;
  });

  globalThis.window = { location: { protocol: 'https:', host: 'flux.local:5050' } } as unknown as typeof window;
  assert.equal(socketUrl(), 'wss://flux.local:5050/ws');

  globalThis.window = { location: { protocol: 'http:', host: '192.168.1.20:5050' } } as unknown as typeof window;
  assert.equal(socketUrl(), 'ws://192.168.1.20:5050/ws');
});

test('an attempt Flux turns away is reported refused, once, while the page keeps trying', async (t) => {
  const { socket, states, latest, tick } = rig(t, () => 'refused');
  socket.start();
  latest().drop();
  await settle();
  assert.deepEqual(states, ['connecting', 'closed', 'refused']);

  tick(10_000);
  assert.equal(FakeWebSocket.instances.length, 2);
  latest().drop();
  await settle();
  assert.deepEqual(states, ['connecting', 'closed', 'refused']);
});

test('a refused page that is let in again opens by itself', async (t) => {
  const { socket, states, latest, tick } = rig(t, () => 'refused');
  socket.start();
  latest().drop();
  await settle();

  tick(10_000);
  latest().open();
  assert.equal(states.at(-1), 'open');

  latest().drop();
  assert.equal(states.at(-1), 'closed');
});

test('an attempt that finds nobody home keeps saying it is reconnecting', async (t) => {
  const { socket, states, latest, asked } = rig(t, () => 'unknown');
  socket.start();
  latest().drop();
  await settle();

  assert.equal(asked(), 1);
  assert.deepEqual(states, ['connecting', 'closed']);
});

test('a refused page stays refused while Flux is away, and stops once its key is good', async (t) => {
  let admission: Admission = 'refused';
  const { socket, states, latest, tick } = rig(t, () => admission);
  socket.start();
  latest().drop();
  await settle();

  admission = 'unknown';
  tick(10_000);
  latest().drop();
  await settle();
  assert.equal(states.at(-1), 'refused');

  admission = 'allowed';
  tick(10_000);
  latest().drop();
  await settle();
  assert.equal(states.at(-1), 'closed');
});

test('a connection that was open is not questioned when it drops', async (t) => {
  const { socket, latest, asked } = rig(t, () => 'refused');
  socket.start();
  latest().open();
  latest().drop();
  await settle();

  assert.equal(asked(), 0);
});

test('an answer that arrives after the connection opened or stopped is ignored', async (t) => {
  let answer: (admission: Admission) => void = () => {};
  const { socket, states, latest, tick } = rig(t, () => new Promise((resolve) => (answer = resolve)));
  socket.start();
  latest().drop();
  await settle();
  tick(10_000);
  latest().open();
  answer('refused');
  await settle();
  assert.equal(states.at(-1), 'open');

  latest().drop();
  tick(10_000);
  latest().drop();
  await settle();
  socket.stop();
  const before = states.length;
  answer('refused');
  await settle();
  assert.equal(states.length, before);
});

test('an answer from before a connection stays ignored once that connection has dropped', async (t) => {
  let answer: (admission: Admission) => void = () => {};
  const { socket, states, latest, tick } = rig(t, () => new Promise((resolve) => (answer = resolve)));
  socket.start();
  latest().drop();
  await settle();
  tick(10_000);
  latest().open();
  latest().drop();
  answer('refused');
  await settle();

  assert.equal(states.at(-1), 'closed');
});

test('only a 403 on the page itself reads as refused', async (t) => {
  const answers: (() => Promise<Response>)[] = [
    () => Promise.resolve(new Response('', { status: 403 })),
    () => Promise.resolve(new Response('', { status: 200 })),
    () => Promise.resolve(new Response('', { status: 421 })),
    () => Promise.reject(new TypeError('no network')),
  ];
  const requests: unknown[][] = [];
  t.mock.method(globalThis, 'fetch', (...request: unknown[]) => {
    requests.push(request);
    return answers[requests.length - 1]!();
  });

  assert.equal(await askAdmission(), 'refused');
  assert.equal(await askAdmission(), 'allowed');
  assert.equal(await askAdmission(), 'allowed');
  assert.equal(await askAdmission(), 'unknown');
  assert.equal(requests[0]?.[0], '/');
  assert.equal((requests[0]?.[1] as RequestInit).cache, 'no-store');
});
