namespace SecureChat.App.Services;

/// <summary>HTML/JS клиент WebRTC-звонка ( работает в WebView без внешних библиотек ).</summary>
public static class CallHtml
{
    public const string Page = """
<!DOCTYPE html>
<html lang="ru">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<title>SecureChat Call</title>
<style>
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  html, body { margin: 0; width: 100%; height: 100%; overflow: hidden; background: #05080f; color: #fff;
    font-family: -apple-system, "Segoe UI", Roboto, sans-serif; }
  #remote { position: fixed; inset: 0; width: 100%; height: 100%; object-fit: cover; background: #05080f; display: none; }
  #local { position: fixed; top: 14px; right: 14px; width: 30vw; max-width: 170px; max-height: 32vh;
    object-fit: cover; border-radius: 14px; border: 1px solid rgba(255,255,255,.3); background: #111; display: none; z-index: 3; }
  #placeholder { position: fixed; inset: 0; display: flex; flex-direction: column; align-items: center;
    justify-content: center; gap: 12px; pointer-events: none; }
  #avatar { width: 104px; height: 104px; border-radius: 50%; background: #2563eb; display: flex;
    align-items: center; justify-content: center; font-size: 42px; font-weight: 700; }
  #name { font-size: 22px; font-weight: 600; padding: 0 20px; text-align: center; }
  #status { font-size: 14px; opacity: .78; }
  #controls { position: fixed; bottom: calc(24px + env(safe-area-inset-bottom)); left: 0; right: 0;
    display: flex; justify-content: center; align-items: center; gap: 16px; z-index: 5; }
  button { border: 0; border-radius: 50%; width: 58px; height: 58px; font-size: 22px; color: #fff;
    background: rgba(255,255,255,.18); cursor: pointer; backdrop-filter: blur(8px); }
  button.off { background: rgba(255,255,255,.42); }
  button.end { background: #e53e3e; width: 66px; height: 66px; }
  audio { display: none; }
</style>
</head>
<body>
<video id="remote" autoplay playsinline></video>
<video id="local" autoplay playsinline muted></video>
<audio id="remoteAudio" autoplay></audio>
<div id="placeholder">
  <div id="avatar"></div>
  <div id="name"></div>
  <div id="status"></div>
</div>
<div id="controls">
  <button id="muteBtn" type="button">🎤</button>
  <button id="camBtn" type="button">📷</button>
  <button id="endBtn" class="end" type="button">📞</button>
</div>
<script>
(() => {
  let pc = null;
  let localStream = null;
  let remoteStream = null;
  let config = null;
  let labels = {};
  let videoCall = false;
  let ready = false;
  let muted = false;
  let camOff = false;
  const pending = [];

  const $ = (id) => document.getElementById(id);

  function sendToApp(obj) {
    try {
      const text = JSON.stringify(obj);
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage(text);
      } else if (window.SecureChatCall && window.SecureChatCall.postMessage) {
        window.SecureChatCall.postMessage(text);
      }
    } catch (e) { }
  }

  function setStatus(text) { $('status').textContent = text || ''; }

  function applyLabels() {
    $('endBtn').title = labels.end || 'End';
    $('muteBtn').title = muted ? (labels.unmute || 'Unmute') : (labels.mute || 'Mute');
    $('camBtn').title = camOff ? (labels.cameraOn || 'Camera on') : (labels.cameraOff || 'Camera off');
  }

  function tryPlay(element) {
    try {
      const promise = element.play();
      if (promise && promise.catch) {
        promise.catch(() => {
          document.body.addEventListener('pointerdown', () => { element.play().catch(() => { }); }, { once: true });
        });
      }
    } catch (e) { }
  }

  function swapVideoToAudioTarget() {
    if (!remoteStream) return;
    const target = videoCall ? $('remote') : $('remoteAudio');
    target.srcObject = remoteStream;
    if (videoCall) $('placeholder').style.display = 'none';
    tryPlay(target);
  }

  async function start() {
    try {
      const constraints = { audio: true, video: !!videoCall };
      localStream = await navigator.mediaDevices.getUserMedia(constraints);
      if (videoCall) {
        $('local').srcObject = localStream;
        $('local').style.display = 'block';
      }
      $('camBtn').style.display = videoCall ? '' : 'none';

      pc = new RTCPeerConnection({ iceServers: config.iceServers || [] });
      const remote = new MediaStream();
      remoteStream = remote;
      pc.ontrack = (event) => {
        if (event.track) {
          try { remote.addTrack(event.track); } catch (e) { }
        }
        if (event.streams && event.streams[0]) {
          remoteStream = event.streams[0];
        }
        swapVideoToAudioTarget();
      };
      pc.onicecandidate = (event) => {
        if (event.candidate) sendToApp({ type: 'ice', candidate: event.candidate.toJSON() });
      };
      pc.onconnectionstatechange = () => {
        const state = pc ? pc.connectionState : 'closed';
        if (state === 'connected') {
          setStatus(labels.connected || 'Connected');
          sendToApp({ type: 'state', state: state });
        } else if (state === 'failed') {
          setStatus(labels.failed || 'Connection failed');
          sendToApp({ type: 'state', state: state });
        } else if (state === 'disconnected') {
          sendToApp({ type: 'state', state: state });
        } else if (state === 'closed') {
          sendToApp({ type: 'state', state: state });
        }
      };
      localStream.getTracks().forEach(track => pc.addTrack(track, localStream));

      if (config.isCaller) {
        const offer = await pc.createOffer({ offerToReceiveAudio: true, offerToReceiveVideo: !!videoCall });
        await pc.setLocalDescription(offer);
        sendToApp({
          type: 'localDescription',
          description: { type: pc.localDescription.type, sdp: pc.localDescription.sdp }
        });
      } else {
        setStatus(labels.connecting || 'Connecting...');
      }
      ready = true;
      const queued = pending.splice(0, pending.length);
      for (const msg of queued) await handleMessage(msg);
    } catch (err) {
      sendToApp({ type: 'error', message: String(err && err.message || err) });
    }
  }

  async function handleMessage(message) {
    let msg = message;
    if (typeof msg === 'string') {
      try { msg = JSON.parse(msg); } catch (e) { return; }
    }
    if (!msg || !msg.type) return;

    if (msg.type === 'init') {
      config = msg;
      videoCall = !!msg.video;
      labels = msg.labels || {};
      $('name').textContent = msg.peerName || '';
      $('avatar').textContent = (msg.peerName || '?').slice(0, 1).toUpperCase();
      setStatus(labels.connecting || '');
      applyLabels();
      await start();
      return;
    }

    if (msg.type === 'remoteOffer' || msg.type === 'remoteAnswer' || msg.type === 'remoteIce') {
      if (!pc || !ready) {
        pending.push(msg);
        return;
      }
      if (msg.type === 'remoteOffer') {
        try {
          await pc.setRemoteDescription(msg.sdp);
          const answer = await pc.createAnswer();
          await pc.setLocalDescription(answer);
          sendToApp({
            type: 'localDescription',
            description: { type: pc.localDescription.type, sdp: pc.localDescription.sdp }
          });
        } catch (err) {
          sendToApp({ type: 'error', message: String(err && err.message || err) });
        }
      } else if (msg.type === 'remoteAnswer') {
        try {
          if (pc.signalingState !== 'stable') await pc.setRemoteDescription(msg.sdp);
        } catch (err) {
          sendToApp({ type: 'error', message: String(err && err.message || err) });
        }
      } else if (msg.type === 'remoteIce') {
        try { await pc.addIceCandidate(msg.candidate); } catch (e) { }
      }
      return;
    }

    if (msg.type === 'hangup') {
      closeMedia();
      return;
    }

    if (msg.type === 'labels') {
      labels = msg.labels || labels;
      applyLabels();
    }
  }

  function closeMedia() {
    try { if (pc) { pc.ontrack = null; pc.onicecandidate = null; pc.onconnectionstatechange = null; pc.close(); } } catch (e) { }
    pc = null;
    try { if (localStream) localStream.getTracks().forEach(t => t.stop()); } catch (e) { }
    localStream = null;
  }

  $('muteBtn').addEventListener('click', () => {
    if (!localStream) return;
    muted = !muted;
    localStream.getAudioTracks().forEach(t => { t.enabled = !muted; });
    $('muteBtn').classList.toggle('off', muted);
    applyLabels();
  });

  $('camBtn').addEventListener('click', () => {
    if (!localStream || !videoCall) return;
    camOff = !camOff;
    localStream.getVideoTracks().forEach(t => { t.enabled = !camOff; });
    $('camBtn').classList.toggle('off', camOff);
    $('local').style.display = camOff ? 'none' : 'block';
    applyLabels();
  });

  $('endBtn').addEventListener('click', () => {
    closeMedia();
    sendToApp({ type: 'hangup' });
  });

  window.callBridge = handleMessage;
  window.addEventListener('load', () => {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.addEventListener('message', (event) => handleMessage(event.data));
    }
    sendToApp({ type: 'ready' });
  });
})();
</script>
</body>
</html>
""";
}
