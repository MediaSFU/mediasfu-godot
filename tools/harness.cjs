// Shared pieces of the staging test scripts: the local rooms relay, Godot players, log waits, room-gone checks.
// Rooms go through the relay (MediaBack staging test proxy, abcdefgh sandbox, staging only); the relay deletes every
// room it created when it stops, and checkRoomsGone() confirms each one no longer accepts a join.
'use strict';
const cp = require('child_process');
const fs = require('fs');
const path = require('path');
const { ROOT, GODOT, env } = require('./env.cjs');

// Its own port: other sessions run relay copies on 8787, 8797 and 8817.
const RELAY_PORT = Number(process.env.RELAY_PORT || 18797);
const RELAY = path.join(__dirname, 'staging-rooms-relay.cjs');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const read = (f) => { try { return fs.readFileSync(f, 'utf8'); } catch { return ''; } };

async function waitFor(file, re, ms) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const m = read(file).match(re); if (m) return m; await sleep(500); }
  return null;
}

async function startRelay(outDir) {
  const log = path.join(outDir, 'relay.log');
  const relay = cp.spawn(process.execPath, [RELAY], { stdio: ['pipe', 'pipe', 'pipe'], env: { ...process.env, RELAY_PORT: String(RELAY_PORT) } });
  const out = fs.createWriteStream(log, { flags: 'a' });
  relay.stdout.pipe(out); relay.stderr.pipe(out);
  if (!(await waitFor(log, new RegExp(`listening on http://127.0.0.1:${RELAY_PORT}`), 15000))) {
    relay.kill();
    throw new Error(`relay did not start on ${RELAY_PORT}; see ${log}`);
  }
  relay.log = log;
  relay.exited = new Promise((r) => relay.on('exit', r));
  return relay;
}

async function stopRelay(relay) {
  if (!relay || relay.exitCode !== null) return;
  relay.stdin.write('stop\n');
  await Promise.race([relay.exited, sleep(60000)]);
}

function createdRooms(relayLog) {
  return [...new Set(read(relayLog).split(/\r?\n/).map((l) => { try { return JSON.parse(l); } catch { return null; } })
    .filter((e) => e && e.action === 'create' && e.roomName).map((e) => e.roomName))];
}

function checkRoomsGone(rooms) {
  return rooms.map((roomName) => {
    const out = cp.execFileSync(process.execPath, [RELAY, `--check=${roomName}`], { encoding: 'utf8' });
    const line = JSON.parse(out.trim().split(/\r?\n/).pop());
    return { roomName, gone: !line.joinable, status: line.status, error: line.error };
  });
}

/** Starts a Godot player. `exe` defaults to the editor binary running the project; pass an exported .exe instead. */
function player({ tag, outDir, args, x = 20, exe, project = ROOT, engineArgs = [] }) {
  const log = path.join(outDir, `${tag}.log`);
  const fd = fs.openSync(log, 'w');
  const base = exe ? [] : ['--path', project];
  const p = cp.spawn(exe || GODOT, [...base, ...engineArgs, '--resolution', '960x540', '--position', `${x},60`, '--',
    `--mediasfu-base-url=http://127.0.0.1:${RELAY_PORT}`, ...args], { stdio: ['ignore', fd, fd], env });
  return { p, log, tag, exit: new Promise((r) => p.on('exit', (code) => r(code))) };
}

async function finish(pl, ms) {
  const timer = setTimeout(() => pl.p.kill(), ms);
  const code = await pl.exit;
  clearTimeout(timer);
  return code;
}

function summarize(pl, code) {
  const text = read(pl.log);
  return {
    exitCode: code,
    joined: /In room \S+ as/.test(text),
    bridge: (text.match(/Native bridge: ([^.]+\.dll)/) || [])[1] || null,
    remoteVideo: (text.match(/Rendering .*/) || [null])[0],
    screenshotWithVideo: /Saved a screenshot with remote video/.test(text),
    leftCleanly: /Left the call; media engine released/.test(text),
    quit: /Quitting\./.test(text),
    tiles: text.match(/Tile .*frames shown.*/g) || [],
    audio: (text.match(/(Before leave|Audio stats), audio .*/g) || []),
    selfView: text.match(/Self-view.*/g) || [],
    errors: (text.match(/(ERROR|Unhandled|SCRIPT ERROR|Exception)[^\n]*/g) || []).slice(0, 6),
  };
}

module.exports = { ROOT, RELAY_PORT, sleep, read, waitFor, startRelay, stopRelay, createdRooms, checkRoomsGone, player, finish, summarize };
