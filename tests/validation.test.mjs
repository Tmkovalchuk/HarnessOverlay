// Acceptance: 10/10 together with mcp-contract (11/11 total) on 2026-12-28.
// Executed: node --test tests\validation.test.mjs (pure, no helper process or IPC files).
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

test('optional action button trims label and fixed prompt without changing caption behavior', () => {
  const parsed = validateShow({ text: 'Step 3', action_label: '  Далее →  ', action_text: '  дальше  ' });
  assert.equal(parsed.action_label, 'Далее →');
  assert.equal(parsed.action_text, 'дальше');
  assert.equal(validateShow({ text: 'Plain' }).action_label, undefined);
});

test('action button fields reject incomplete or unsafe input without echoing the prompt', () => {
  const secret = 'do-not-repeat-this-prompt';
  const bad = [
    { text: 'ok', action_label: 'Next' }, { text: 'ok', action_text: 'next' },
    { text: 'ok', action_label: 42, action_text: secret }, { text: 'ok', action_label: 'Next', action_text: ['x'] },
    { text: 'ok', action_label: '   ', action_text: 'next' }, { text: 'ok', action_label: 'Next', action_text: '   ' },
    { text: 'ok', action_label: 'x'.repeat(49), action_text: 'next' }, { text: 'ok', action_label: 'Next', action_text: 'x'.repeat(1501) },
    { text: 'ok', action_label: 'Next', action_text: secret + '\nsecond line' }, { text: 'ok', action_label: 'Next\rHidden', action_text: secret }
  ];
  for (const input of bad) {
    assert.throws(() => validateShow(input), (error) => error instanceof Error && !error.message.includes(secret));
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

test('target rectangle implies a real element and automatic placement', () => {
  const parsed = validateShow({ text: 'Click Next', target_rect: { x: 100.4, y: 200.6, width: 179.6, height: 59.2 } });
  assert.deepEqual(parsed.target_rect, { x: 100, y: 201, width: 180, height: 59 });
  assert.equal(parsed.placement, 'auto');
  assert.equal('anchor' in parsed, false);
  assert.equal('x' in parsed, false);
  assert.equal('arrow_to_x' in parsed, false);
});

test('target rectangle also allows explicit layout and explicit arrow controls', () => {
  const manual = validateShow({ text: 'Click Next', target_rect: { x: 10, y: 20, width: 30, height: 40 }, x: 300, y: 90 });
  assert.equal('placement' in manual, false);
  assert.equal(manual.x, 300);
  const anchored = validateShow({ text: 'Click Next', target_rect: { x: 10, y: 20, width: 30, height: 40 }, anchor: 'top-left' });
  assert.equal('placement' in anchored, false);
  const explicit = validateShow({ text: 'Click here', target_rect: { x: 10, y: 20, width: 30, height: 40 }, arrow_to_x: 25, arrow_to_y: 30, arrow_from_x: 100, arrow_from_y: 40 });
  assert.equal(explicit.placement, 'auto');
  assert.equal(explicit.arrow_to_x, 25);
  assert.equal(explicit.arrow_from_x, 100);
});

test('invalid target rectangles and placement combinations are rejected', () => {
  const rect = { x: 10, y: 20, width: 30, height: 40 };
  const bad = [
    { text: 'ok', target_rect: null, placement: 'auto' }, { text: 'ok', target_rect: [] },
    { text: 'ok', target_rect: {} }, { text: 'ok', target_rect: { x: 1, y: 2, width: 3 } },
    { text: 'ok', target_rect: { ...rect, radius: 4 } }, { text: 'ok', target_rect: { ...rect, width: 0 } },
    { text: 'ok', target_rect: { ...rect, height: -1 } }, { text: 'ok', target_rect: { ...rect, width: 100001 } },
    { text: 'ok', target_rect: { ...rect, x: '10' } }, { text: 'ok', target_rect: { ...rect, y: NaN } },
    { text: 'ok', target_rect: { ...rect, width: Infinity } }, { text: 'ok', placement: 'auto' },
    { text: 'ok', target_rect: rect, placement: 'left' }, { text: 'ok', target_rect: rect, placement: 'auto', anchor: 'center' },
    { text: 'ok', target_rect: rect, placement: 'auto', x: 1, y: 2 },
    { text: 'ok', target_rect: rect, arrow_from_x: 1 }, { text: 'ok', target_rect: rect, arrow_from_y: 1 }
  ];
  for (const input of bad) assert.throws(() => validateShow(input), Error, JSON.stringify(input));
});
