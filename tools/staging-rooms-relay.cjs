#!/usr/bin/env node
// Local "your backend" for staging test runs of the Godot sample (from the Unity live check, Nov 27 2026). The player calls
// http://127.0.0.1:<port>/v1/rooms with no API key; this relay sends create/join to MediaBack's staging test
// proxy as the staging test account, so no account key is ever on this PC. Staging only. Rooms it created are
// deleted on exit (Ctrl+C) or with: node staging-rooms-relay.cjs --delete=<roomName>
'use strict';
const fs = require('fs');
const http = require('http');
const os = require('os');
const path = require('path');

const ENV_FILE = process.env.STAGING_TEST_PROXY_ENV || path.join(os.homedir(), '.mediasfu', 'staging-test-proxy.env');
const env = Object.fromEntries(fs.readFileSync(ENV_FILE, 'utf8').split(/\r?\n/).filter((l) => /^[A-Z_]+=/.test(l))
  .map((l) => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1).trim()]));
if (new URL(env.STAGING_TEST_PROXY_URL).host !== 'staging.mediasfu.com') throw Error('staging only');

const ACCOUNT = process.env.RELAY_ACCOUNT || 'abcdefgh';
const PORT = Number(process.env.RELAY_PORT || 18797);
const created = new Set();
const redact = (s) => String(s || '').replace(/[A-Za-z0-9_-]{32,}/g, '[redacted]').slice(0, 200);

async function proxy(body) {
  const r = await fetch(env.STAGING_TEST_PROXY_URL, {
    method: 'POST',
    headers: { 'x-staging-test-token': env.STAGING_TEST_PROXY_TOKEN, 'Content-Type': 'application/json' },
    body: JSON.stringify({ account: ACCOUNT, keyType: 'sandbox', method: 'POST', path: '/v1/rooms/', body }),
    signal: AbortSignal.timeout(45000),
  });
  const text = await r.text();
  let json = null;
  try { json = JSON.parse(text); } catch { json = { success: false, error: 'non-JSON reply' }; }
  return { status: r.status, json };
}

async function deleteRoom(roomName) {
  const { status, json } = await proxy({ action: 'delete', meetingID: roomName });
  console.log(JSON.stringify({ at: new Date().toISOString(), action: 'delete', roomName, status, success: !!json?.success }));
}

async function main() {
  const del = process.argv.find((a) => a.startsWith('--delete='));
  if (del) return deleteRoom(del.slice('--delete='.length));
  // --check=<room>: after a run, a deleted room must answer with an error to a join.
  const check = process.argv.find((a) => a.startsWith('--check='));
  if (check) {
    const roomName = check.slice('--check='.length);
    const { status, json } = await proxy({ action: 'join', meetingID: roomName, userName: 'check' });
    console.log(JSON.stringify({ action: 'check', roomName, status, joinable: !!json?.secret, error: redact(json?.error) }));
    return;
  }

  const server = http.createServer((req, res) => {
    let raw = '';
    req.on('data', (d) => { raw += d; if (raw.length > 64 * 1024) req.destroy(); });
    req.on('end', async () => {
      const send = (status, obj) => { res.writeHead(status, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(obj)); };
      // GET /web/<file>: the web guest page (webclient/), served same-origin with the rooms route.
      if (req.method === 'GET' && req.url.startsWith('/web/')) {
        const name = path.basename(req.url.slice(5).split('?')[0] || 'index.html') || 'index.html';
        const file = path.join(__dirname, 'webclient', name);
        if (!fs.existsSync(file)) return send(404, { error: 'not found' });
        const type = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css' }[path.extname(file)] || 'application/octet-stream';
        res.writeHead(200, { 'Content-Type': type }); return res.end(fs.readFileSync(file));
      }
      if (req.method !== 'POST' || !/^\/v1\/rooms\/?$/.test(req.url)) return send(404, { error: 'not found' });
      let body;
      try { body = JSON.parse(raw || '{}'); } catch { return send(400, { error: 'invalid JSON' }); }
      if (!['create', 'join'].includes(body.action)) return send(403, { error: 'only create and join' });
      try {
        // The staging test account's saved defaults may turn AI notes on; these test rooms never need them.
        if (body.action === 'create') { body.enableAiNotes = false; body.aiNotesOnly = false; }
        const { status, json } = await proxy(body);
        if (body.action === 'create' && json?.roomName) created.add(json.roomName);
        console.log(JSON.stringify({ at: new Date().toISOString(), action: body.action, userName: body.userName,
          meetingID: body.meetingID, status, roomName: json?.roomName, linkHost: (() => { try { return new URL(json?.link).host; } catch { return undefined; } })(), error: status >= 400 ? redact(json?.error) : undefined }));
        send(status, json);
      } catch (error) {
        console.log(JSON.stringify({ at: new Date().toISOString(), action: body.action, error: redact(error.message) }));
        send(502, { error: 'relay failed' });
      }
    });
  });
  server.listen(PORT, '127.0.0.1', () => console.log(`relay listening on http://127.0.0.1:${PORT} as ${ACCOUNT}`));

  const stop = async () => {
    for (const roomName of created) { try { await deleteRoom(roomName); } catch (e) { console.log('delete failed', roomName, redact(e.message)); } }
    process.exit(0);
  };
  process.on('SIGINT', stop);
  process.on('SIGTERM', stop);
  // A plain "stop" on stdin also cleans up (useful when signals do not reach node on Windows).
  process.stdin.on('data', (d) => { if (String(d).trim() === 'stop') stop(); });
}

main().catch((e) => { console.error(redact(e.message)); process.exit(1); });
