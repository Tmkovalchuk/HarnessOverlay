// Minimal MCP stdio server (newline-delimited JSON-RPC 2.0), no external packages.
import readline from 'node:readline';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { show, clear, close, status } from './overlay-core.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const projectRoot = process.argv[2] ? path.resolve(process.argv[2]) : path.resolve(here, '..');
const SUPPORTED_PROTOCOLS = ['2025-06-18', '2025-03-26', '2024-11-05'];
const SERVER_INFO = { name: 'harness-overlay', title: 'Harness Overlay', version: '1.0.0' };

const point = (name, description) => ({ type: 'number', description, minimum: -100000, maximum: 100000 });
const TOOLS = [
  {
    name: 'show',
    title: 'Show teaching overlay',
    description: 'Show or update an always-on-top teaching caption with a dark backing card, optional arrow and optional glowing region outline over Windows applications. The caption itself is click-through and never takes focus. Optionally provide action_label and action_text to add one real interactive button beside the caption; clicking it advances that same caption locally through the preloaded text pages in action_text (separate pages with " ||| "). It never opens, focuses, or types into Harness chat and is not an arbitrary command executor. Coordinates are physical desktop pixels (the same global bounds reported by window tools); x,y is the card top-left. For a button, field or any referenced UI region, pass target_rect: the daemon outlines that region in gold and draws an arrow at its frame. With target_rect and no x,y/anchor, the caption automatically sits beside the target on the first side with enough room instead of covering it. Omit target_rect and use arrow_to for a plain point arrow. The tool returns actual card bounds, the target rectangle, placement and the arrow tip, so read them if position matters. Multiple hints can coexist; use clear or close when finished.',
    inputSchema: {
      type: 'object', additionalProperties: false, required: ['text'],
      properties: {
        text: { type: 'string', minLength: 1, maxLength: 1500, description: 'Caption text shown on the card. Plain text; line breaks are allowed.' },
        id: { type: 'string', pattern: '^[A-Za-z0-9_-]{1,32}$', description: 'Optional stable hint id to update an existing hint in place. Omit to create a new one.' },
        x: point('x', 'Card left edge in physical desktop pixels. Must be paired with y; omit both to use anchor.'),
        y: point('y', 'Card top edge in physical desktop pixels. Must be paired with x; omit both to use anchor.'),
        anchor: { type: 'string', enum: ['top-left','top-center','top-right','center','bottom-left','bottom-center','bottom-right'], description: 'Placement when x,y are omitted. Default top-center.' },
        dx: point('dx', 'Horizontal offset added after anchoring or x,y placement. Default 0.'),
        dy: point('dy', 'Vertical offset added after anchoring or x,y placement. Default 0.'),
        width: { type: 'number', minimum: 260, maximum: 900, description: 'Card width in pixels. Default 440.' },
        font_size: { type: 'number', minimum: 14, maximum: 40, description: 'Caption font size in pixels. Default 21.' },
        arrow_to_x: point('arrow_to_x', 'Arrow tip X coordinate (the UI control to point at). Pair with arrow_to_y. Omit for no arrow.'),
        arrow_to_y: point('arrow_to_y', 'Arrow tip Y coordinate. Pair with arrow_to_x.'),
        arrow_from_x: point('arrow_from_x', 'Optional explicit arrow tail X. By default the arrow starts on the card edge nearest the target.'),
        arrow_from_y: point('arrow_from_y', 'Optional explicit arrow tail Y; pair with arrow_from_x.'),
        target_rect: {
          type: 'object', additionalProperties: false, required: ['x','y','width','height'],
          description: 'Visible UI element bounds in physical desktop pixels, e.g. the control bounds reported by a window tool. Draws a gold glowing outline around it and, unless arrow_to_x/y is supplied, an arrow ending at its frame. When x,y/anchor are omitted the caption is automatically placed beside this region.',
          properties: { x: point('x', 'Region left edge.'), y: point('y', 'Region top edge.'), width: { type: 'number', minimum: 1, maximum: 100000, description: 'Region width in pixels.' }, height: { type: 'number', minimum: 1, maximum: 100000, description: 'Region height in pixels.' } }
        },
        placement: { type: 'string', enum: ['auto'], description: 'Optional explicit automatic placement beside target_rect. It is already the default for target_rect without anchor/x,y; omit to use automatic placement. Supply anchor or x,y instead for a manual caption position.' },
        action_label: { type: 'string', minLength: 1, maxLength: 48, pattern: '^[^\\r\\n]+$', description: 'Optional single-line label of a local reveal/Next button placed beside the caption. Requires action_text. Clicking replaces the caption text in-place with the next preloaded page; it never activates Harness or sends chat messages.' },
        action_text: { type: 'string', minLength: 1, maxLength: 1500, pattern: '^[^\\r\\n]+$', description: 'Single-line local lesson pages for successive button clicks, separated by " ||| ". The first click replaces the caption with page 1 while keeping focus in the target app. Requires action_label. Nothing is sent to Harness.' }
      }
    }
  },
  { name: 'clear', title: 'Clear overlays', description: 'Remove every teaching caption and arrow immediately. The overlay helper stays ready for a later show call.', inputSchema: { type: 'object', properties: {}, additionalProperties: false } },
  { name: 'close', title: 'Close overlay helper', description: 'Remove every overlay and stop the background overlay helper. Call when the lesson is over or the user asks to close overlays. A later show call starts it again.', inputSchema: { type: 'object', properties: {}, additionalProperties: false } },
  { name: 'status', title: 'Overlay status', description: 'Report whether the overlay helper is running, whether it is visible, and the ids of active hints. Read-only; never starts the helper.', inputSchema: { type: 'object', properties: {}, additionalProperties: false } }
];

function send(message) { process.stdout.write(JSON.stringify(message) + '\n'); }
function ok(id, result) { send({ jsonrpc: '2.0', id, result }); }
function fail(id, code, message) { send({ jsonrpc: '2.0', id, error: { code, message } }); }

async function callTool(name, args) {
  if (name === 'show') return await show(projectRoot, args || {});
  if (name === 'clear') return await clear(projectRoot);
  if (name === 'close') return await close(projectRoot);
  if (name === 'status') return await status(projectRoot);
  throw new Error('Unknown tool: ' + name);
}

function summarize(name, result) {
  if (name === 'show') {
    const arrow = result.arrow ? '; arrow ' + result.arrow.from_x + ',' + result.arrow.from_y + ' -> ' + result.arrow.to_x + ',' + result.arrow.to_y : '';
    const region = result.target_rect ? '; outlined region ' + result.target_rect.x + ',' + result.target_rect.y + ' ' + result.target_rect.width + 'x' + result.target_rect.height : '';
    const btn = result.action_button ? '; button "' + result.action_button.label + '" at ' + result.action_button.x + ',' + result.action_button.y + ' size ' + result.action_button.width + 'x' + result.action_button.height + ' (' + result.action_button.side + '); local Next button reveals preloaded caption pages without opening Harness' : '';
    return 'Shown hint ' + result.id + ' at x=' + result.x + ', y=' + result.y + ', size=' + result.width + 'x' + result.height + region + arrow + btn + '; active hints: ' + result.count + '. Positioning: ' + (result.positioning || 'absolute') + '.';
  }
  if (name === 'clear') return result.running ? 'Cleared ' + result.count + ' overlay hint(s); overlay helper is ready.' : 'No overlays to clear; overlay helper is not running.';
  if (name === 'close') return result.running ? 'Overlay helper is still stopping.' : (result.stopped ? 'Overlays cleared and overlay helper stopped.' : 'Overlay helper is not running.');
  const button = result.action_button ? '; button "' + result.action_button.label + '" active=' + result.action_button.active + ' sent=' + result.action_button.sent : '';
  return 'Overlay helper running=' + result.running + ', visible=' + result.visible + ', active hints=' + result.count + (result.ids && result.ids.length ? ' [' + result.ids.join(', ') + ']' : '') + button + '.';
}

async function handle(message) {
  if (!message || typeof message !== 'object' || message.jsonrpc !== '2.0' || typeof message.method !== 'string') {
    if (message && message.id !== undefined) fail(message.id, -32600, 'Invalid Request');
    return;
  }
  const { id, method, params } = message;
  const isNotification = id === undefined || id === null;
  try {
    if (method === 'initialize') {
      const requested = params && typeof params.protocolVersion === 'string' ? params.protocolVersion : '';
      const protocolVersion = SUPPORTED_PROTOCOLS.includes(requested) ? requested : SUPPORTED_PROTOCOLS[0];
      ok(id, { protocolVersion, capabilities: { tools: { listChanged: false } }, serverInfo: SERVER_INFO, instructions: 'Local Windows teaching overlays. Use show to point at controls, clear between steps, close when finished.' });
    } else if (method.startsWith('notifications/')) {
      return;
    } else if (method === 'ping') {
      if (!isNotification) ok(id, {});
    } else if (method === 'tools/list') {
      ok(id, { tools: TOOLS });
    } else if (method === 'tools/call') {
      const name = params && params.name;
      const args = (params && params.arguments) || {};
      if (!TOOLS.some((tool) => tool.name === name)) { fail(id, -32602, 'Unknown tool: ' + String(name)); return; }
      try {
        const result = await callTool(name, args);
        ok(id, { content: [{ type: 'text', text: summarize(name, result) + '\n' + JSON.stringify(result) }], structuredContent: result, isError: false });
      } catch (error) {
        ok(id, { content: [{ type: 'text', text: 'Overlay error: ' + (error && error.message ? error.message : String(error)) }], isError: true });
      }
    } else if (method === 'resources/list') {
      ok(id, { resources: [] });
    } else if (method === 'prompts/list') {
      ok(id, { prompts: [] });
    } else if (!isNotification) {
      fail(id, -32601, 'Method not found: ' + method);
    }
  } catch (error) {
    if (!isNotification) fail(id, -32603, error && error.message ? error.message : String(error));
  }
}

const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
let queue = Promise.resolve();
rl.on('line', (line) => {
  const trimmed = line.trim();
  if (!trimmed) return;
  queue = queue.then(async () => {
    let message;
    try { message = JSON.parse(trimmed); } catch { fail(null, -32700, 'Parse error'); return; }
    await handle(message);
  }).catch((error) => { process.stderr.write(String(error && error.stack ? error.stack : error) + '\n'); });
});
rl.on('close', () => { queue.finally(() => process.exit(0)); });
