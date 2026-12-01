// Web guest for the Godot interop check: the published mediasfu-reactjs SDK (4.4.2), joined through the local relay.
// window.__turnOn() switches the microphone and camera on through the SDK's own handlers.
import React from 'react';
import { createRoot } from 'react-dom/client';
import { MediasfuGeneric, PreJoinPage, clickAudio, clickVideo } from 'mediasfu-reactjs';

const room = new URLSearchParams(location.search).get('room');
let params = null;
const joinViaRelay = async () => {
  const r = await fetch('/v1/rooms', { method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ action: 'join', meetingID: room, userName: 'webguest' }) });
  const data = await r.json();
  window.__joinStatus = r.status;
  return { data, success: r.ok && !!data.secret };
};
window.__turnOn = async () => {
  if (!params) return 'no parameters yet';
  const p = params.getUpdatedAllParams ? params.getUpdatedAllParams() : params;
  if (!p.audioAlreadyOn) await clickAudio({ parameters: p });
  await new Promise((r) => setTimeout(r, 1500));
  const q = params.getUpdatedAllParams ? params.getUpdatedAllParams() : params;
  if (!q.videoAlreadyOn) await clickVideo({ parameters: q });
  return 'ok';
};
window.__showRemoteVideo = () => {
  let box = document.getElementById('remote');
  if (!box) { box = document.createElement('div'); box.id = 'remote'; box.style.cssText = 'position:fixed;inset:0;background:#111;display:flex;flex-wrap:wrap;gap:8px;padding:8px'; document.body.appendChild(box); }
  let shown = 0;
  for (const pc of window.__pcs) for (const r of pc.getReceivers()) {
    if (!r.track || r.track.kind !== 'video' || r.track.readyState !== 'live' || document.getElementById('v-' + r.track.id)) continue;
    const v = document.createElement('video'); v.id = 'v-' + r.track.id; v.autoplay = true; v.muted = true; v.playsInline = true;
    v.style.cssText = 'width:640px;height:360px;background:#000'; v.srcObject = new MediaStream([r.track]); box.appendChild(v); shown++;
  }
  return shown;
};
window.__paramKeys = () => (params ? Object.keys(params).length + ' keys; has getUpdatedAllParams=' + !!params.getUpdatedAllParams : 'none');
window.__state = () => {
  const p = params && params.getUpdatedAllParams ? params.getUpdatedAllParams() : params;
  return p ? { validated: p.validated, roomName: p.roomName, audioAlreadyOn: p.audioAlreadyOn, videoAlreadyOn: p.videoAlreadyOn,
    participants: (p.participants || []).map((x) => x.name) } : null;
};
createRoot(document.getElementById('root')).render(React.createElement(MediasfuGeneric, {
  credentials: { apiUserName: 'abcdefgh', apiKey: 'a'.repeat(64) },
  // returnUI:false is what makes the SDK join on its own with noUIPreJoinOptions; the page then shows the received
  // video itself (window.__showRemoteVideo) so a screenshot can show what the guest gets.
  returnUI: false,
  PrejoinPage: PreJoinPage, // the default is the welcome page, which ignores noUIPreJoinOptions
  noUIPreJoinOptions: { action: 'join', meetingID: room, userName: 'webguest' },
  joinMediaSFURoom: joinViaRelay,
  createMediaSFURoom: async () => ({ data: { error: 'create disabled' }, success: false }),
  updateSourceParameters: (p) => { params = p; },
}));
