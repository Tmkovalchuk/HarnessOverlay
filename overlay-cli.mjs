#!/usr/bin/env node
// Manual CLI: same local temp IPC and rendering engine as the MCP server.
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { show, clear, close, status, ambient, cursor } from './dsh-bundle/overlay-core.mjs';

const projectRoot = path.dirname(fileURLToPath(import.meta.url));
function usage() {
  return [
    'Harness Overlay manual CLI',
    '  node overlay-cli.mjs show --text "Текст подсказки" [options]',
    '      --x N --y N              card top-left in desktop pixels (omit for anchor)',
    '      --anchor top-center      top-left|top-center|top-right|center|bottom-left|bottom-center|bottom-right',
    '      --dx N --dy N            offset after placement',
    '      --width N                card width, 260..900 (default 440)',
    '      --font-size N            14..40 (default 21)',
    '      --id NAME                update an existing hint',
    '      --arrow-to-x N --arrow-to-y N      draw arrow with tip at this point',
    '      --arrow-from-x N --arrow-from-y N  optional explicit arrow tail',
    '      --target-rect X,Y,W,H    outline a real UI region in gold and point an arrow at its frame; hints without anchor/x,y are placed beside it automatically',
    '      --placement auto         explicit automatic placement beside target_rect (already the default); anchor/x,y override it manually',
    '      --action-label "Далее"   optional local Next button beside the caption (never opens Harness)',
    '      --action-text "..."      single-line local caption pages revealed on click; separate pages with " ||| " (requires --action-label)',
    '  node overlay-cli.mjs clear     remove hints, keep helper running',
    '  node overlay-cli.mjs status    read state (never starts helper)',
    '  node overlay-cli.mjs close     remove hints and stop helper',
    '  Tip: wrap text in double quotes; inside PowerShell escape a literal quote as `" or use single quotes around the whole argument.'
  ].join('\n');
}
function parseFlags(argv) {
  const result = {};
  const numeric = new Set(['x','y','dx','dy','width','font-size','arrow-to-x','arrow-to-y','arrow-from-x','arrow-from-y']);
  for (let i = 0; i < argv.length; i++) {
    const token = argv[i];
    if (!token.startsWith('--')) throw new Error('Unexpected argument: ' + token);
    const key = token.slice(2);
    if (key === 'help') { result.help = true; continue; }
    if (i + 1 >= argv.length) throw new Error('Missing value for --' + key);
    const value = argv[++i];
    const jsKey = key.replace(/-/g, '_');
    if (numeric.has(key)) {
      if (value.trim() === '' || !Number.isFinite(Number(value))) throw new Error('--' + key + ' expects a number');
      result[jsKey] = Number(value);
    } else if (key === 'target-rect') {
      const parts = value.split(',').map(part => part.trim());
      if (parts.length !== 4 || parts.some(part => part === '' || !Number.isFinite(Number(part)))) throw new Error('--target-rect expects X,Y,W,H as four numbers');
      result.target_rect = { x: Number(parts[0]), y: Number(parts[1]), width: Number(parts[2]), height: Number(parts[3]) };
    } else if (key === 'text' || key === 'id' || key === 'anchor' || key === 'placement' || key === 'action-label' || key === 'action-text' || key === 'mode' || key === 'label') {
      result[jsKey] = value;
    } else if (key === 'active' || key === 'visible' || key === 'ripple') {
      result[jsKey] = value !== 'false' && value !== '0';
    } else throw new Error('Unknown option --' + key);
  }
  return result;
}
async function main() {
  const [command, ...rest] = process.argv.slice(2);
  let result;
  if (command === 'show') {
    const input = parseFlags(rest);
    if (input.help) { console.log(usage()); return; }
    result = await show(projectRoot, input);
  } else if (command === 'ambient') result = await ambient(projectRoot, parseFlags(rest));
  else if (command === 'cursor') result = await cursor(projectRoot, parseFlags(rest));
  else if (command === 'clear') result = await clear(projectRoot);
  else if (command === 'close') result = await close(projectRoot);
  else if (command === 'status') result = await status(projectRoot);
  else { console.error(usage()); process.exitCode = 2; return; }
  console.log(JSON.stringify(result, null, 2));
}
main().catch((error) => { console.error('overlay: ' + (error && error.message ? error.message : String(error))); process.exitCode = 1; });
