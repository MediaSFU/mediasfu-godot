#!/usr/bin/env node
// Godot host + web guest (mediasfu-reactjs 4.4.2 in headless Chrome), with audio checked both ways:
//   web -> Godot: the guest sends a 523.25 Hz tone; Godot's receive stats must show energy, and a WASAPI loopback
//                 recording of the speakers Godot plays to (Windows' default communications output) must contain it.
//   Godot -> web: Godot's microphone (or AUDIO=test-tone) must reach the guest: its inbound audio energy rises while
//                 Godot's mic is on and stops rising while Godot mutes (MIC_OFF_AT..MIC_ON_AT seconds after joining).
// Video is checked both ways too. Evidence goes to evidence/<run>/. Bundle the guest first: node tools/webclient/build.cjs
//   node tools/web-run.cjs [run]   env: STAY=75 AUDIO=test-tone MIC_DEVICE=<name> EXE=<exported exe> PUPPETEER=<path>
// MIC_DEVICE has the bridge open that microphone (bridges with device choice), so no Windows default changes.
'use strict';
const cp = require('child_process');
const fs = require('fs');
const path = require('path');
const h = require('./harness.cjs');
const { env } = require('./env.cjs');

const RUN = process.argv[2] || 'web1';
const OUT = path.join(h.ROOT, 'evidence', RUN);
const STAY = Number(process.env.STAY || 75);
const MIC_OFF_AT = Number(process.env.MIC_OFF_AT || 40);
const MIC_ON_AT = Number(process.env.MIC_ON_AT || 52);
const PUPPETEER = process.env.PUPPETEER || 'C:/Users/addo1/Projects/Projecte/website/node_modules/puppeteer';
const PROBE = path.join(__dirname, 'audio-probe', 'bin', 'Release', 'net8.0-windows', 'audio-probe.exe');
fs.mkdirSync(OUT, { recursive: true });

function probeLoopback(seconds, file) {
  return new Promise((resolve) => {
    cp.execFile(PROBE, ['loopback', `--seconds=${seconds}`, '--freq=523.25', `--out=${file}`], { env }, (error, stdout) => {
      try { resolve(JSON.parse(stdout.trim())); } catch { resolve({ error: String(error || stdout).slice(0, 300) }); }
    });
  });
}

(async () => {
  if (!fs.existsSync(path.join(__dirname, 'webclient', 'bundle.js'))) throw Error('bundle the web guest first: node tools/webclient/build.cjs');
  if (!fs.existsSync(PROBE)) throw Error('build the audio probe first: dotnet build -c Release tools/audio-probe');
  const devices = cp.execFileSync(PROBE, ['devices'], { encoding: 'utf8', env });
  fs.writeFileSync(path.join(OUT, 'audio-devices.txt'), devices);
  const relay = await h.startRelay(OUT);
  const puppeteer = require(PUPPETEER);
  let browser;
  let a;
  const result = { run: RUN, devices: devices.trim().split(/\r?\n/), web: { samples: [] } };
  try {
    a = h.player({ tag: 'godot-A', outDir: OUT, exe: process.env.EXE, args: [
      '--mediasfu-create', '--mediasfu-name=godothost', '--mediasfu-video-source=test-pattern', '--mediasfu-self-view=off',
      ...(process.env.AUDIO === 'test-tone' ? ['--mediasfu-audio-source=test-tone'] : []),
      ...(process.env.MIC_DEVICE ? [`--mediasfu-mic-device=${process.env.MIC_DEVICE}`] : []),
      `--mediasfu-leave-after=${STAY}`, '--mediasfu-quit-after-leave', '--mediasfu-stats-every=10',
      `--mediasfu-mic-off-at=${MIC_OFF_AT}`, `--mediasfu-mic-on-at=${MIC_ON_AT}`,
      `--mediasfu-screenshot=${path.join(OUT, 'godot-A.png')}`] });
    const m = await h.waitFor(a.log, /In room (\S+) as/, 90000);
    if (!m) throw Error('Godot never joined: ' + h.read(a.log).slice(-1500));
    result.room = m[1];
    const joinedAt = Date.now();

    browser = await puppeteer.launch({ headless: true, args: ['--autoplay-policy=no-user-gesture-required', '--use-fake-ui-for-media-stream'] });
    const page = await browser.newPage();
    await page.setViewport({ width: 1100, height: 700 });
    const console_ = fs.createWriteStream(path.join(OUT, 'web-console.log'));
    page.on('console', (msg) => console_.write(`[${msg.type()}] ${msg.text()}\n`));
    await page.goto(`http://127.0.0.1:${h.RELAY_PORT}/web/index.html?room=${result.room}`);
    const joined = await page.waitForFunction(() => window.__state && window.__state() && window.__state().roomName, { timeout: 60000 }).then(() => true, () => false);
    result.web.state = await page.evaluate(() => (window.__state ? window.__state() : null)).catch((e) => ({ error: e.message }));
    result.web.paramKeys = await page.evaluate(() => (window.__paramKeys ? window.__paramKeys() : null)).catch(() => null);
    if (!joined) throw Error('the web guest did not join: ' + JSON.stringify(result.web.state));
    await new Promise((r) => setTimeout(r, 3000));
    result.web.turnOn = await page.evaluate(() => window.__turnOn());

    // Speaker check once Godot is consuming the guest's audio.
    const heard = await h.waitFor(a.log, /Remote audio from webguest/, 30000);
    const probe = heard ? probeLoopback(20, path.join(OUT, 'loopback.json')) : Promise.resolve({ error: 'Godot never got the guest audio' });

    const t0 = Date.now();
    while (a.p.exitCode === null && Date.now() - joinedAt < (STAY - 3) * 1000) {
      await page.evaluate(() => window.__listenRemoteAudio()).catch(() => 0);
      const stats = await page.evaluate(() => window.__mediaStats()).catch((e) => ({ error: e.message }));
      result.web.samples.push({ t: Math.round((Date.now() - joinedAt) / 1000), ...stats });
      if (Date.now() - t0 > 15000 && !result.web.screenshot) {
        result.web.remoteVideosShown = await page.evaluate(() => window.__showRemoteVideo());
        await new Promise((r) => setTimeout(r, 2000));
        result.web.screenshot = path.join(OUT, 'web-guest-sees-godot.png');
        await page.screenshot({ path: result.web.screenshot });
      }
      await new Promise((r) => setTimeout(r, 3000));
    }

    result.loopback = await probe;
    result.godot = h.summarize(a, await h.finish(a, 120000));
  } finally {
    if (browser) await browser.close().catch(() => {});
    if (a && a.p.exitCode === null) { a.p.kill(); await a.exit; }
    await h.stopRelay(relay);
    result.rooms = h.checkRoomsGone(h.createdRooms(relay.log));
    fs.writeFileSync(path.join(OUT, 'results.json'), JSON.stringify(result, null, 2));
  }

  // Godot -> web: the guest's inbound audio energy, before / during / after Godot's mute.
  const audioIn = result.web.samples.map((s) => ({ t: s.t,
    energy: (s.inbound || []).filter((x) => x.kind === 'audio').reduce((sum, x) => sum + (x.totalAudioEnergy || 0), 0),
    packets: (s.inbound || []).filter((x) => x.kind === 'audio').reduce((sum, x) => sum + (x.packetsReceived || 0), 0),
    rms: Math.max(0, ...(s.remoteAudioRms || []).map((x) => x.rms)),
    videoFrames: (s.inbound || []).filter((x) => x.kind === 'video').reduce((sum, x) => sum + (x.framesDecoded || 0), 0),
    sentAudio: (s.outbound || []).filter((x) => x.kind === 'audio').reduce((sum, x) => sum + (x.packetsSent || 0), 0) }));
  const loop = result.loopback || {};
  console.log(JSON.stringify({
    room: result.room,
    rooms: result.rooms,
    godot: { joined: result.godot?.joined, left: result.godot?.leftCleanly, exit: result.godot?.exitCode, video: result.godot?.remoteVideo,
      audio: result.godot?.audio?.slice(-3), errors: result.godot?.errors },
    speakers: { device: loop.device, toneSeconds: loop.toneSeconds, seconds: loop.seconds, error: loop.error },
    webFromGodot: audioIn,
  }, null, 1));
})().catch((e) => { console.error(e); process.exitCode = 1; });
