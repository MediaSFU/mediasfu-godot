#!/usr/bin/env node
// Two Godot players on this PC: A creates a room, B joins; both send a test pattern and render each other, then leave.
// Evidence (logs, screenshots, results.json) goes to evidence/<run>/.
//   node tools/run-pair.cjs [run]   env: CYCLES=1 LEAVE_AFTER=40 SWIZZLE=shader|cpu AUDIO=test-tone VERBOSE=1 EXE_A=<exported exe> EXE_B=<exported exe>
'use strict';
const fs = require('fs');
const path = require('path');
const h = require('./harness.cjs');

const RUN = process.argv[2] || 'pair1';
const OUT = path.join(h.ROOT, 'evidence', RUN);
const CYCLES = Number(process.env.CYCLES || 1);
const LEAVE_AFTER = Number(process.env.LEAVE_AFTER || 40);
const extra = [...(process.env.SWIZZLE === 'cpu' ? ['--mediasfu-swizzle=cpu'] : []), '--mediasfu-self-view=off',
  ...(process.env.AUDIO === 'test-tone' ? ['--mediasfu-audio-source=test-tone'] : []), ...(process.env.VERBOSE ? ['--mediasfu-verbose'] : [])];
const engineArgs = process.env.RENDERER ? ['--rendering-method', process.env.RENDERER] : [];
fs.mkdirSync(OUT, { recursive: true });

async function cycle(n) {
  const common = ['--mediasfu-quit-after-leave', '--mediasfu-video-source=test-pattern', '--mediasfu-stats-every=15', ...extra];
  const a = h.player({ tag: `cycle${n}-A`, outDir: OUT, x: 20, exe: process.env.EXE_A, engineArgs,
    args: [...common, '--mediasfu-create', '--mediasfu-name=godothost', `--mediasfu-leave-after=${LEAVE_AFTER + 20}`,
      `--mediasfu-screenshot=${path.join(OUT, `cycle${n}-A.png`)}`] });
  const m = await h.waitFor(a.log, /In room (\S+) as/, 90000);
  if (!m) { a.p.kill(); await a.exit; return { n, error: 'A never joined', tail: h.read(a.log).slice(-1500) }; }
  const room = m[1];
  const b = h.player({ tag: `cycle${n}-B`, outDir: OUT, x: 990, exe: process.env.EXE_B, engineArgs,
    args: [...common, '--mediasfu-join', `--mediasfu-room=${room}`, '--mediasfu-name=godotguest', `--mediasfu-leave-after=${LEAVE_AFTER}`,
      `--mediasfu-screenshot=${path.join(OUT, `cycle${n}-B.png`)}`] });
  const result = { n, room };
  for (const pl of [b, a]) {
    const code = await h.finish(pl, (LEAVE_AFTER + 150) * 1000);
    result[pl.tag.endsWith('A') ? 'A' : 'B'] = h.summarize(pl, code);
  }
  return result;
}

(async () => {
  const relay = await h.startRelay(OUT);
  const results = [];
  try {
    for (let n = 1; n <= CYCLES; n++) {
      const r = await cycle(n);
      console.log(JSON.stringify(r, null, 1));
      results.push(r);
    }
  } finally {
    await h.stopRelay(relay);
    const rooms = h.checkRoomsGone(h.createdRooms(relay.log));
    console.log('rooms after the run:', JSON.stringify(rooms));
    fs.writeFileSync(path.join(OUT, 'results.json'), JSON.stringify({ results, rooms }, null, 2));
  }
})();
