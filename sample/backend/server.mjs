// A small backend for the Godot sample. It keeps your MediaSFU API key out of the game and decides how long and how
// large a room may be. Needs Node.js 18 or later, no packages:
//   MEDIASFU_API_USERNAME=... MEDIASFU_API_KEY=... node server.mjs
import http from 'node:http';

const { MEDIASFU_API_USERNAME: user, MEDIASFU_API_KEY: key, PORT = 8080 } = process.env;
if (!user || !key) throw new Error('Set MEDIASFU_API_USERNAME and MEDIASFU_API_KEY first.');

function roomRequest({ action, userName, meetingID, rejoinSecret }) {
  if (!/^[A-Za-z0-9]{2,10}$/.test(userName ?? '')) return null;
  // Your limits, not the player's.
  if (action === 'create') {
    return {
      action, userName, duration: 30, capacity: 10, eventType: 'conference',
      supportSIP: false, // no phone callers: a room with phone access has up to 5 places
    };
  }
  if (action === 'join' && typeof meetingID === 'string') {
    return { action, userName, meetingID, ...(typeof rejoinSecret === 'string' && { rejoinSecret }) };
  }
  return null;
}

http.createServer(async (req, res) => {
  const reply = (status, body) => {
    res.writeHead(status, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify(body));
  };
  if (req.method !== 'POST' || !/^\/v1\/rooms\/?$/.test(req.url)) return reply(404, { error: 'Not found.' });

  // In your game, check here that the player is signed in.
  try {
    let text = '';
    for await (const chunk of req) {
      text += chunk;
      if (text.length > 10_000) return reply(413, { error: 'Too large.' });
    }
    let room = null;
    try { room = roomRequest(JSON.parse(text)); } catch { /* not a room request */ }
    if (!room) return reply(400, { error: 'Send create or join, with a userName of 2 to 10 letters or digits.' });

    const upstream = await fetch('https://mediasfu.com/v1/rooms/', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${user}:${key}` },
      body: JSON.stringify(room),
    });
    reply(upstream.status, await upstream.json());
  } catch {
    reply(502, { error: 'The room service did not answer.' });
  }
}).listen(PORT, '127.0.0.1', () => console.log(`Sample backend on http://127.0.0.1:${PORT}`));
