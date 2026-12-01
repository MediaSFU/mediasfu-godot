#!/usr/bin/env node
// One Godot player joins with the camera on and shows a self view: the bridge's copy of the sent camera track where the
// bridge has one (Windows), else Godot's CameraServer.   node tools/self-view-check.cjs [run]   env: CAMERA="Integrated Camera"
// SOURCE=test-pattern sends the test pattern and saves a screenshot of the self view; with a real camera none is taken.
'use strict';
const fs = require('fs');
const path = require('path');
const h = require('./harness.cjs');

const RUN = process.argv[2] || 'selfview1';
const OUT = path.join(h.ROOT, 'evidence', RUN);
fs.mkdirSync(OUT, { recursive: true });

(async () => {
  const relay = await h.startRelay(OUT);
  let a;
  const result = { run: RUN };
  try {
    const pattern = process.env.SOURCE === 'test-pattern';
    a = h.player({ tag: 'self', outDir: OUT, exe: process.env.EXE, args: ['--mediasfu-create', '--mediasfu-name=selfview',
      `--mediasfu-self-view=${process.env.CAMERA || 'Integrated Camera'}`, '--mediasfu-leave-after=20', '--mediasfu-quit-after-leave',
      ...(pattern ? ['--mediasfu-video-source=test-pattern', '--mediasfu-audio-source=test-tone', `--mediasfu-screenshot=${path.join(OUT, 'self.png')}`] : [])] });
    result.godot = h.summarize(a, await h.finish(a, 150000));
  } finally {
    if (a && a.p.exitCode === null) { a.p.kill(); await a.exit; }
    await h.stopRelay(relay);
    result.rooms = h.checkRoomsGone(h.createdRooms(relay.log));
    fs.writeFileSync(path.join(OUT, 'results.json'), JSON.stringify(result, null, 2));
  }
  console.log(JSON.stringify({ selfView: result.godot.selfView, devices: (h.read(a.log).match(/Devices: .*/) || [])[0], joined: result.godot.joined, left: result.godot.leftCleanly,
    errors: result.godot.errors, rooms: result.rooms }, null, 1));
})().catch((e) => { console.error(e); process.exitCode = 1; });
