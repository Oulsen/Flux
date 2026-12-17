import assert from 'node:assert/strict';
import { test } from 'node:test';
import { readableAddress } from './phoneAddress.ts';

test('the shown address drops the scheme and the trailing slash', () => {
  assert.equal(readableAddress('http://192.168.1.163:5050/'), '192.168.1.163:5050');
});

test('the page key never appears in the shown address', () => {
  assert.equal(readableAddress('http://192.168.1.163:5050/?key=abc_DEF-123'), '192.168.1.163:5050');
});

test('a path before the query is kept', () => {
  assert.equal(readableAddress('http://192.168.1.163:5050/remote?key=abc'), '192.168.1.163:5050/remote');
});
