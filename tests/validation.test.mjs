// Executed: node --test tests\validation.test.mjs (5/5 passed before the MCP contract test was added).
// Pure validation checks: this file does not start the overlay helper or write IPC files.
import test from 'node:test';
import assert from 'node:assert/strict';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { validateShow, runtimeDirectory, paths } from '../dsh-bundle/overlay-core.mjs';

const projectRoot = path.resolve(fileURLToPath(new URL('..', import.meta.url)));

test('defaults and trimming', () => {
  assert.deepEqual(validateShow({ text: '  Hello  ' }), { text: 'Hello', dx: 0, dy: 0, width: 440, font_size: 21 });
});

test('explicit placement, rounding, and arrow', () => {
  const parsed = validateShow({ text: 'Step 1', id: 'step_1', x: 120.4, y: 110.6, width: 441.2, font_size: 23.5, arrow_to_x: 620, arrow_to_y: 350, arrow_from_x: 560, arrow_from_y: 260 });
  assert.equal(parsed.text, 'Step 1');
  assert.equal(parsed.id, 'step_1');
  assert.equal(parsed.x, 120);
  assert.equal(parsed.y, 111);
  assert.equal(parsed.width, 441);
  assert.equal(parsed.font_size, 23.5);
  assert.equal(parsed.arrow_to_x, 620);
  assert.equal(parsed.arrow_from_y, 260);
});

test('anchor mode requires no coordinates', () => {
  const parsed = validateShow({ text: 'Hello', anchor: 'bottom-right', dx: -4, dy: -8 });
  assert.equal(parsed.anchor, 'bottom-right');
  assert.equal('x' in parsed, false);
});

test('invalid inputs are rejected without echoing caption text', () => {
  const secret = 'caption-must-not-appear-in-errors';
  const bad = [
    null, [], {}, { text: '   ' }, { text: 'x'.repeat(1501) },
    { text: secret, unknown: true }, { text: 'ok', id: 'bad id' }, { text: 'ok', x: 1 },
    { text: 'ok', y: 1 }, { text: 'ok', anchor: 'middle' }, { text: 'ok', width: 259 },
    { text: 'ok', width: 901 }, { text: 'ok', font_size: 13 }, { text: secret, arrow_to_x: 10 },
    { text: 'ok', arrow_to_y: 10 }, { text: 'ok', arrow_from_x: 1 }, { text: 'ok', arrow_from_y: 1 },
    { text: 'ok', arrow_to_x: 10, arrow_to_y: 20, arrow_from_x: 1 }, { text: 'ok', x: Number.NaN, y: 10 },
    { text: 'ok', x: 1, y: Number.POSITIVE_INFINITY }, { text: 'ok', x: '10', y: 10 }
  ];
  for (const input of bad) {
    assert.throws(() => validateShow(input), (error) => {
      assert.equal(error instanceof Error, true);
      assert.equal(error.message.includes(secret), false);
      return true;
    });
  }
});

test('runtime directory is local temp, not the synced project', () => {
  const p = paths(projectRoot);
  assert.equal(p.runtimeDir, runtimeDirectory(projectRoot));
  assert.equal(path.basename(p.runtimeDir).startsWith('HarnessOverlay-'), true);
  assert.match(path.basename(p.runtimeDir), /^HarnessOverlay-[0-9a-f]{12}$/);
  assert.equal(p.runtimeDir.startsWith(path.resolve(os.tmpdir())), true);
  assert.equal(p.runtimeDir.toLowerCase().startsWith(projectRoot.toLowerCase()), false);
  assert.equal(p.daemonScript, path.join(projectRoot, 'OverlayDaemon.ps1'));
});
