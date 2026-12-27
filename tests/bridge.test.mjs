import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const bridge = path.join(root, 'app', 'bridge.mjs');
function call(command, input) {
  const result = spawnSync(process.execPath, [bridge], { input: JSON.stringify({ command, input }), encoding: 'utf8', windowsHide: true, timeout: 25000 });
  assert.equal(result.status, 0, result.stderr);
  return JSON.parse(result.stdout);
}
test('native app bridge reports status without starting a helper', () => {
  const reply = call('status');
  assert.equal(reply.ok, true);
  assert.equal(typeof reply.data.running, 'boolean');
  assert.equal(typeof reply.data.count, 'number');
});
test('native app bridge returns validation errors as data, not a crash', () => {
  const reply = call('show', { text: '   ' });
  assert.equal(reply.ok, false);
  assert.match(reply.error, /text must not be empty/);
});
test('native app bridge rejects unknown commands cleanly', () => {
  const reply = call('unknown');
  assert.equal(reply.ok, false);
  assert.match(reply.error, /Unknown desktop command/);
});
