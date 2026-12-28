// Local IPC client + validation shared by the MCP server and the manual CLI.
// No network and no credentials. Runtime/IPC files live only in the current user's local temp directory.
import { promises as fs, readFileSync, existsSync } from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { spawn } from 'node:child_process';
import { randomBytes, createHash } from 'node:crypto';

const POWERSHELL = 'C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe';
const ANCHORS = new Set(['top-left', 'top-center', 'top-right', 'center', 'bottom-left', 'bottom-center', 'bottom-right']);

// Runtime and IPC live in the current user's local, non-roaming temp directory.
// The hash only keeps separate project copies from sharing one helper.
export function runtimeDirectory(projectRoot) {
  const key = createHash('sha256').update(path.resolve(projectRoot).toLowerCase()).digest('hex').slice(0, 12);
  return path.join(os.tmpdir(), 'HarnessOverlay-' + key);
}

export function paths(projectRoot) {
  const runtimeDir = runtimeDirectory(projectRoot);
  return {
    runtimeDir,
    pidFile: path.join(runtimeDir, 'daemon.pid'),
    logFile: path.join(runtimeDir, 'daemon.log'),
    daemonScript: path.join(projectRoot, 'OverlayDaemon.ps1')
  };
}

function num(value, name, min, max, fallback) {
  if (value === undefined || value === null) return fallback;
  if (typeof value !== 'number' || !Number.isFinite(value)) throw new Error(name + ' must be a finite number');
  if (value < min || value > max) throw new Error(name + ' must be between ' + min + ' and ' + max);
  return value;
}

export function validateShow(input) {
  if (!input || typeof input !== 'object' || Array.isArray(input)) throw new Error('Arguments must be an object');
  if (typeof input.text !== 'string') throw new Error('text is required and must be a string');
  const text = input.text.trim();
  if (!text) throw new Error('text must not be empty');
  if (text.length > 1500) throw new Error('text must be at most 1500 characters');
  const allowed = new Set(['text','id','x','y','anchor','dx','dy','width','font_size','arrow_to_x','arrow_to_y','arrow_from_x','arrow_from_y','target_rect','placement','action_label','action_text']);
  for (const key of Object.keys(input)) if (!allowed.has(key)) throw new Error('Unknown field: ' + key);
  const p = { text };
  const hasLabel = input.action_label !== undefined && input.action_label !== null;
  const hasPrompt = input.action_text !== undefined && input.action_text !== null;
  if (hasLabel !== hasPrompt) throw new Error('action_label and action_text must be provided together');
  if (hasLabel) {
    if (typeof input.action_label !== 'string' || typeof input.action_text !== 'string') throw new Error('action_label and action_text must be strings');
    const label = input.action_label.trim();
    const prompt = input.action_text.trim();
    if (!label || label.length > 48 || /[\r\n]/.test(label)) throw new Error('action_label must be one line of 1 to 48 characters');
    if (!prompt || prompt.length > 1500 || /[\r\n]/.test(prompt)) throw new Error('action_text must be one line of 1 to 1500 characters');
    p.action_label = label;
    p.action_text = prompt;
  }
  if (input.id !== undefined) {
    if (typeof input.id !== 'string' || !/^[A-Za-z0-9_-]{1,32}$/.test(input.id)) throw new Error('id must match [A-Za-z0-9_-]{1,32}');
    p.id = input.id;
  }
  const hasX = input.x !== undefined && input.x !== null;
  const hasY = input.y !== undefined && input.y !== null;
  if (hasX !== hasY) throw new Error('Provide x and y together, or omit both to use an anchor');
  if (hasX) {
    p.x = Math.round(num(input.x, 'x', -100000, 100000));
    p.y = Math.round(num(input.y, 'y', -100000, 100000));
  }
  if (input.anchor !== undefined) {
    if (!ANCHORS.has(input.anchor)) throw new Error('anchor must be one of: ' + [...ANCHORS].join(', '));
    p.anchor = input.anchor;
  }
  p.dx = Math.round(num(input.dx, 'dx', -100000, 100000, 0));
  p.dy = Math.round(num(input.dy, 'dy', -100000, 100000, 0));
  p.width = Math.round(num(input.width, 'width', 260, 900, 440));
  p.font_size = num(input.font_size, 'font_size', 14, 40, 21);
  // target_rect marks a real UI element, not a single point. Its rectangle is in physical desktop pixels.
  // When no manual layout is supplied, the daemon places the caption beside it and points at its frame.
  let hasRect = false;
  if (input.target_rect !== undefined && input.target_rect !== null) {
    const r = input.target_rect;
    if (typeof r !== 'object' || Array.isArray(r)) throw new Error('target_rect must be an object with x, y, width and height');
    const keys = Object.keys(r);
    if (keys.length !== 4 || !['x','y','width','height'].every(k => keys.includes(k))) throw new Error('target_rect must contain exactly x, y, width and height');
    const rx = Math.round(num(r.x, 'target_rect.x', -100000, 100000));
    const ry = Math.round(num(r.y, 'target_rect.y', -100000, 100000));
    const rw = Math.round(num(r.width, 'target_rect.width', 1, 100000));
    const rh = Math.round(num(r.height, 'target_rect.height', 1, 100000));
    p.target_rect = { x: rx, y: ry, width: rw, height: rh };
    hasRect = true;
  }
  if (input.placement !== undefined) {
    if (input.placement !== 'auto') throw new Error('placement must be auto (or omit it and provide explicit anchor/x,y for manual placement)');
    if (!hasRect) throw new Error('placement: auto requires target_rect');
    if (hasX || input.anchor !== undefined) throw new Error('placement: auto cannot be combined with anchor or x,y');
    p.placement = 'auto';
  } else if (hasRect && !hasX && input.anchor === undefined) {
    p.placement = 'auto';
  }
  const hasToX = input.arrow_to_x !== undefined && input.arrow_to_x !== null;
  const hasToY = input.arrow_to_y !== undefined && input.arrow_to_y !== null;
  if (hasToX !== hasToY) throw new Error('Provide arrow_to_x and arrow_to_y together');
  if (hasToX) {
    p.arrow_to_x = num(input.arrow_to_x, 'arrow_to_x', -100000, 100000);
    p.arrow_to_y = num(input.arrow_to_y, 'arrow_to_y', -100000, 100000);
    const hasFromX = input.arrow_from_x !== undefined && input.arrow_from_x !== null;
    const hasFromY = input.arrow_from_y !== undefined && input.arrow_from_y !== null;
    if (hasFromX !== hasFromY) throw new Error('Provide arrow_from_x and arrow_from_y together');
    if (hasFromX) {
      p.arrow_from_x = num(input.arrow_from_x, 'arrow_from_x', -100000, 100000);
      p.arrow_from_y = num(input.arrow_from_y, 'arrow_from_y', -100000, 100000);
    }
  } else {
    const hasFromX = input.arrow_from_x !== undefined && input.arrow_from_x !== null;
    const hasFromY = input.arrow_from_y !== undefined && input.arrow_from_y !== null;
    if (hasFromX !== hasFromY) throw new Error('Provide arrow_from_x and arrow_from_y together');
    if (hasFromX && !hasRect) throw new Error('arrow_from_x/arrow_from_y require arrow_to_x/arrow_to_y or target_rect');
    if (hasFromX) {
      p.arrow_from_x = num(input.arrow_from_x, 'arrow_from_x', -100000, 100000);
      p.arrow_from_y = num(input.arrow_from_y, 'arrow_from_y', -100000, 100000);
    }
  }
  return p;
}

function readPid(projectRoot) {
  const p = paths(projectRoot);
  if (!existsSync(p.pidFile)) return null;
  const pid = Number.parseInt(readFileSync(p.pidFile, 'utf8').trim(), 10);
  return Number.isInteger(pid) && pid > 0 ? pid : null;
}

export function isRunning(projectRoot) {
  const pid = readPid(projectRoot);
  if (!pid) return false;
  try { process.kill(pid, 0); return true; } catch { return false; }
}

function ensureDaemon(projectRoot) {
  if (isRunning(projectRoot)) return Promise.resolve();
  const p = paths(projectRoot);
  if (!existsSync(p.daemonScript)) return Promise.reject(new Error('OverlayDaemon.ps1 is missing at ' + p.daemonScript));
  return new Promise((resolve, reject) => {
    let settled = false;
    let child;
    try {
      // 'start' creates a new independent helper. A directly spawned PowerShell would be tied to this
      // short-lived client and could exit when the client's redirected stdout closes.
      // No embedded quotes here: libuv's cmd quoting would make START treat the executable as a title.
      // The pipes let the hidden launcher complete; we release our ends below so Node can exit freely.
      // Bypass applies only to this helper process; saved Windows policies are unchanged.
      const launch = 'start /b ' + POWERSHELL + ' -NoProfile -NonInteractive -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File OverlayDaemon.ps1';
      child = spawn('cmd.exe', ['/d', '/s', '/c', launch], {
        cwd: projectRoot, detached: false, stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true
      });
    } catch (error) {
      reject(new Error('Cannot start overlay helper: ' + (error.code || error.message)));
      return;
    }
    child.once('error', (error) => {
      if (settled) return;
      settled = true;
      reject(new Error('Cannot start overlay helper: ' + (error.code || error.message)));
    });
    child.once('spawn', () => {
      if (settled) return;
      settled = true;
      child.stdout.destroy();
      child.stderr.destroy();
      child.unref();
      resolve();
    });
  });
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function waitUntilStopped(projectRoot, ms) {
  const deadline = Date.now() + ms;
  while (Date.now() < deadline) {
    if (!isRunning(projectRoot)) return true;
    await sleep(40);
  }
  return !isRunning(projectRoot);
}

async function lastLogLines(p) {
  try { return (await fs.readFile(p.logFile, 'utf8')).trim().split(/\r?\n/).slice(-4).join(' | '); } catch { return ''; }
}

export async function sendCommand(projectRoot, command, options = {}) {
  const p = paths(projectRoot);
  const timeoutMs = options.timeoutMs ?? 15000;
  const autostart = options.autostart !== false;
  if (!autostart && !isRunning(projectRoot)) return null;
  await fs.mkdir(p.runtimeDir, { recursive: true });
  if (autostart) {
    try { await ensureDaemon(projectRoot); }
    catch (error) {
      // A failed launch must not leave a newly created empty runtime directory behind.
      // Cleanup touches only names owned by this helper and never a confirmed-running daemon.
      if (!isRunning(projectRoot)) await cleanupOwnRuntime(projectRoot);
      throw error;
    }
  }
  const stem = Date.now().toString(36) + '-' + randomBytes(5).toString('hex');
  const cmdPath = path.join(p.runtimeDir, stem + '.cmd.json');
  const tmpPath = cmdPath + '.tmp';
  const rspPath = path.join(p.runtimeDir, stem + '.rsp.json');
  await fs.writeFile(tmpPath, JSON.stringify(command), 'utf8');
  await fs.rename(tmpPath, cmdPath);
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const raw = await fs.readFile(rspPath, 'utf8');
      await fs.unlink(rspPath).catch(() => {});
      const response = JSON.parse(raw);
      if (!response.ok) throw new Error(response.error || 'Overlay command failed');
      return response;
    } catch (error) {
      if (error && error.code !== 'ENOENT') {
        if (error instanceof SyntaxError) { await sleep(15); continue; }
        throw error;
      }
    }
    if (!isRunning(projectRoot) && Date.now() - deadline + timeoutMs > 5000) {
      await fs.unlink(cmdPath).catch(() => {});
      const log = await lastLogLines(p);
      throw new Error('Overlay helper stopped before answering.' + (log ? ' Log: ' + log : ' See ' + p.logFile));
    }
    await sleep(20);
  }
  await fs.unlink(cmdPath).catch(() => {});
  const log = await lastLogLines(p);
  throw new Error('Overlay helper did not answer within ' + timeoutMs + ' ms.' + (log ? ' Log: ' + log : ' See ' + p.logFile));
}

export async function show(projectRoot, input) {
  const params = validateShow(input);
  return await sendCommand(projectRoot, { action: 'show', ...params }, { timeoutMs: 18000, autostart: true });
}

export async function ambient(projectRoot, input = {}) {
  const active = Boolean(input && input.active);
  const mode = (input && typeof input.mode === 'string') ? input.mode : (active ? 'listening' : 'idle');
  return await sendCommand(projectRoot, { action: 'ambient', active, mode }, { timeoutMs: 10000, autostart: active });
}

export async function cursor(projectRoot, input = {}) {
  const visible = input && input.visible !== undefined ? Boolean(input.visible) : true;
  const cmd = { action: 'cursor', visible };
  if (visible) {
    if (typeof input.x === 'number' && Number.isFinite(input.x)) cmd.x = Math.round(input.x);
    if (typeof input.y === 'number' && Number.isFinite(input.y)) cmd.y = Math.round(input.y);
    if (typeof input.label === 'string' && input.label.trim()) cmd.label = input.label.trim().slice(0, 28);
    if (typeof input.mode === 'string') cmd.mode = input.mode;
    if (input.ripple) cmd.ripple = true;
  }
  return await sendCommand(projectRoot, cmd, { timeoutMs: 10000, autostart: visible });
}

export async function clear(projectRoot) {
  const result = await sendCommand(projectRoot, { action: 'clear' }, { timeoutMs: 5000, autostart: false });
  return result || { ok: true, action: 'clear', count: 0, running: false };
}

async function cleanupOwnRuntime(projectRoot) {
  const p = paths(projectRoot);
  let entries = [];
  try { entries = await fs.readdir(p.runtimeDir, { withFileTypes: true }); } catch { return; }
  for (const entry of entries) {
    if (entry.isFile() && (entry.name === 'daemon.log' || entry.name === 'daemon.pid' || /\.(cmd|rsp)\.json(\.tmp)?$/.test(entry.name) || entry.name === 'daemon.pid.tmp')) {
      await fs.unlink(path.join(p.runtimeDir, entry.name)).catch(() => {});
    }
  }
  try { await fs.rmdir(p.runtimeDir); } catch { /* keep it if something not ours remains */ }
}

export async function close(projectRoot) {
  const wasRunning = isRunning(projectRoot);
  const result = await sendCommand(projectRoot, { action: 'close' }, { timeoutMs: 5000, autostart: false });
  if (result) await waitUntilStopped(projectRoot, 4000);
  const running = isRunning(projectRoot);
  if (!running) await cleanupOwnRuntime(projectRoot);
  if (!result) return { ok: true, action: 'close', stopped: false, running: false, count: 0, was_running: wasRunning };
  return { ...result, was_running: wasRunning, stopped: !running, running };
}

export async function status(projectRoot) {
  const result = await sendCommand(projectRoot, { action: 'status' }, { timeoutMs: 6000, autostart: false });
  return result || { ok: true, action: 'status', running: false, visible: false, count: 0, ids: [] };
}
