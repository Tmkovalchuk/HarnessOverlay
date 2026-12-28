// Desktop companion bridge: one JSON request on stdin, one JSON response on stdout.
// Keeps the GUI free of shell quoting and shares the validated MCP core.
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { show, clear, close, status, ambient, cursor } from '../dsh-bundle/overlay-core.mjs';

const projectRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const chunks = [];
for await (const chunk of process.stdin) chunks.push(chunk);
try {
  const request = JSON.parse(Buffer.concat(chunks).toString('utf8'));
  let data;
  if (request.command === 'show') data = await show(projectRoot, request.input || {});
  else if (request.command === 'ambient') data = await ambient(projectRoot, request.input || {});
  else if (request.command === 'cursor') data = await cursor(projectRoot, request.input || {});
  else if (request.command === 'clear') data = await clear(projectRoot);
  else if (request.command === 'close') data = await close(projectRoot);
  else if (request.command === 'status') data = await status(projectRoot);
  else throw new Error('Unknown desktop command: ' + String(request.command));
  process.stdout.write(JSON.stringify({ ok: true, data }));
} catch (error) {
  process.stdout.write(JSON.stringify({ ok: false, error: error && error.message ? error.message : String(error) }));
}
