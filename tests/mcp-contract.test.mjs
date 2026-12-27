// Executed: node --test tests\mcp-contract.test.mjs (1/1 passed; combined with validation.test.mjs: 11/11 on 2026-12-28).
// Protocol-only check: does not call overlay tools and does not start the helper.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawn } from 'node:child_process';
import readline from 'node:readline';

const projectRoot = path.resolve(fileURLToPath(new URL('..', import.meta.url)));
const server = path.join(projectRoot, 'dsh-bundle', 'server.js');

test('MCP initialize and tools/list expose four overlay tools', async (t) => {
  const child = spawn(process.execPath, [server, projectRoot], { cwd: path.dirname(server), stdio: ['pipe', 'pipe', 'pipe'] });
  t.after(() => { if (!child.killed) child.kill(); });
  const pending = new Map();
  const lines = readline.createInterface({ input: child.stdout });
  lines.on('line', (line) => {
    const message = JSON.parse(line);
    const entry = pending.get(message.id);
    if (entry) { pending.delete(message.id); entry.resolve(message); }
  });
  const request = (id, method, params) => new Promise((resolve, reject) => {
    const timer = setTimeout(() => { pending.delete(id); reject(new Error('MCP request timeout: ' + method)); }, 5000);
    pending.set(id, { resolve: (message) => { clearTimeout(timer); resolve(message); } });
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });
  const init = await request(1, 'initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'overlay-contract-test', version: '1.0.0' } });
  assert.equal(init.result.serverInfo.name, 'harness-overlay');
  assert.equal(Array.isArray(init.result.capabilities.tools.listChanged), false);
  assert.equal(init.result.protocolVersion, '2025-06-18');
  const list = await request(2, 'tools/list', {});
  assert.deepEqual(list.result.tools.map((tool) => tool.name), ['show', 'clear', 'close', 'status']);
  const show = list.result.tools.find((tool) => tool.name === 'show');
  assert.deepEqual(show.inputSchema.required, ['text']);
  assert.equal(show.inputSchema.properties.text.maxLength, 1500);
  assert.equal(show.inputSchema.properties.target_rect.required.join(','), 'x,y,width,height');
  assert.equal(show.inputSchema.properties.target_rect.properties.width.minimum, 1);
  assert.equal(show.inputSchema.properties.target_rect.additionalProperties, false);
  assert.deepEqual(show.inputSchema.properties.placement.enum, ['auto']);
  assert.match(show.description, /target_rect/);
  assert.match(show.description, /outlines that region in gold/i);
  assert.match(show.description, /action_label/);
  assert.equal(show.inputSchema.properties.action_label.maxLength, 48);
  assert.equal(show.inputSchema.properties.action_text.maxLength, 1500);
  assert.equal(show.inputSchema.properties.action_text.pattern, '^[^\\r\\n]+$');
  child.stdin.end();
  await new Promise((resolve) => { if (child.exitCode !== null) resolve(); else child.once('exit', resolve); });
});
