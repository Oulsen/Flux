import assert from 'node:assert/strict';
import { test } from 'node:test';
import { formatTimestamp, parseTimestamp } from './replay.ts';

test('a typed time is read as minutes and seconds, or hours, minutes and seconds', () => {
  assert.equal(parseTimestamp('12:34'), 754);
  assert.equal(parseTimestamp('1:02:03'), 3723);
  assert.equal(parseTimestamp(' 0:05 '), 5);
  assert.equal(parseTimestamp('75:00'), 4500);
  assert.equal(parseTimestamp('90'), 90);
});

test('anything that is not a time is refused rather than guessed at', () => {
  for (const text of ['', ':', '1:', ':30', '1:75', '1:5', '1:2:3:4', '-1', '1.5', '12m']) {
    assert.equal(parseTimestamp(text), null, text);
  }
});

test('a position is shown in whole seconds, with hours only once there are any', () => {
  assert.equal(formatTimestamp(0), '0:00');
  assert.equal(formatTimestamp(754.9), '12:34');
  assert.equal(formatTimestamp(3723), '1:02:03');
});
