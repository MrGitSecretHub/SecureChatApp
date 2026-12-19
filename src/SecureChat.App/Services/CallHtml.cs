namespace SecureChat.App.Services;

/// <summary>HTML/JS клиент WebRTC-звонка (работает в WebView без внешних библиотек).</summary>
public static class CallHtml
{
    public const string Page = """
<!DOCTYPE html>
<html lang="ru">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,viewport-fit=cover">
<title>SecureChat Call</title>
<style>
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; user-select: none; }
  html, body { margin: 0; width: 100%; height: 100%; overflow: hidden; color: #fff;
    font-family: -apple-system, "Segoe UI", Roboto, "Helvetica Neue", sans-serif;
    background: radial-gradient(circle at 50% 24%, #152a40 0%, #0a111c 48%, #04070c 100%); }
  #remote { position: fixed; inset: 0; width: 100%; height: 100%; object-fit: cover; background: #05080f; display: none; z-index: 0; }
  #shade-top { position: fixed; top: 0; left: 0; right: 0; height: 150px; z-index: 1; pointer-events: none;
    background: linear-gradient(180deg, rgba(0,0,0,.62) 0%, rgba(0,0,0,0) 100%); }
  #shade-bottom { position: fixed; bottom: 0; left: 0; right: 0; height: 190px; z-index: 1; pointer-events: none;
    background: linear-gradient(0deg, rgba(0,0,0,.72) 0%, rgba(0,0,0,0) 100%); }
  #local { position: fixed; top: calc(82px + env(safe-area-inset-top)); right: 14px; width: 28vw;
    max-width: 148px; height: 21vh; max-height: 196px; object-fit: cover; border-radius: 16px;
    border: 1px solid rgba(255,255,255,.28); background: #111827; display: none; z-index: 3;
    box-shadow: 0 8px 24px rgba(0,0,0,.45); transform: scaleX(-1); }
  #topbar { position: fixed; top: 0; left: 0; right: 0; z-index: 4; display: flex; align-items: center;
    gap: 12px; padding: calc(14px + env(safe-area-inset-top)) 18px 10px; }
  #avatarSmall { width: 42px; height: 42px; border-radius: 50%; flex: 0 0 auto; display: flex;
    align-items: center; justify-content: center; font-weight: 700; font-size: 18px;
    background: linear-gradient(135deg, #2f7bf6, #1954c7); box-shadow: 0 2px 10px rgba(0,0,0,.35); }
  #title-box { min-width: 0; flex: 1 1 auto; }
  #name { font-size: 18px; font-weight: 650; white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
    text-shadow: 0 1px 4px rgba(0,0,0,.55); }
  #status { font-size: 12px; opacity: .82; margin-top: 1px; text-shadow: 0 1px 3px rgba(0,0,0,.55); }
  #timer { font-size: 15px; font-weight: 600; font-variant-numeric: tabular-nums; display: none;
    padding: 5px 11px; border-radius: 14px; background: rgba(0,0,0,.32);
    border: 1px solid rgba(255,255,255,.14); backdrop-filter: blur(10px); }

  #placeholder { position: fixed; inset: 0; display: flex; flex-direction: column; align-items: center;
    justify-content: center; gap: 10px; pointer-events: none; z-index: 2; padding: 90px 24px 150px; text-align: center; }
  #avatar { width: 112px; height: 112px; border-radius: 50%; display: flex; align-items: center;
    justify-content: center; font-size: 46px; font-weight: 700; position: relative;
    background: linear-gradient(135deg, #2f7bf6, #1749b8); box-shadow: 0 10px 36px rgba(20,76,190,.45); }
  #avatar::before, #avatar::after { content: ""; position: absolute; inset: -12px; border-radius: 50%;
    border: 2px solid rgba(91,155,255,.34); animation: pulse 2.4s ease-out infinite; }
  #avatar::after { animation-delay: 1.2s; }
  @keyframes pulse {
    0% { transform: scale(.94); opacity: .8; }
    100% { transform: scale(1.28); opacity: 0; }
  }
  #pname { font-size: 22px; font-weight: 650; }
  #pstatus { font-size: 13px; opacity: .76; }

  #controls { position: fixed; left: 50%; bottom: calc(20px + env(safe-area-inset-bottom));
    transform: translateX(-50%); z-index: 6; display: flex; align-items: flex-start; justify-content: center;
    gap: 4px; padding: 8px 8px 7px; border-radius: 24px;
    background: rgba(15, 23, 36, .74); border: 1px solid rgba(255,255,255,.10);
    box-shadow: 0 14px 40px rgba(0,0,0,.5); backdrop-filter: blur(16px); max-width: calc(100vw - 8px); }
  .ctrl { display: flex; flex-direction: column; align-items: center; gap: 4px; border: 0; padding: 0;
    background: transparent; color: #fff; width: 44px; cursor: pointer; font-family: inherit; }
  .ctrl .circle { width: 42px; height: 42px; border-radius: 50%; display: flex; align-items: center;
    justify-content: center; background: rgba(255,255,255,.14); transition: background .15s ease, transform .1s ease;
    color: #fff; }
  .ctrl:active .circle { transform: scale(.94); }
  .ctrl .lbl { font-size: 9px; line-height: 1.1; opacity: .84; max-width: 48px; text-align: center;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .ctrl svg { width: 20px; height: 20px; fill: currentColor; display: block; }
  .ctrl.off .circle { background: #d94646; }
  .ctrl.active .circle { background: #2f855a; }
  .ctrl.end .circle { background: #e53e3e; width: 44px; height: 44px; }
  @media (min-width: 600px) {
    #controls { bottom: calc(24px + env(safe-area-inset-bottom)); gap: 10px; padding: 12px 16px 10px; border-radius: 28px; }
    .ctrl { width: 58px; gap: 6px; }
    .ctrl .circle { width: 50px; height: 50px; }
    .ctrl .lbl { font-size: 10.5px; max-width: 64px; }
    .ctrl svg { width: 24px; height: 24px; }
    .ctrl.end .circle { width: 54px; height: 54px; }
  }
  #reactionPanel { position: fixed; left: 50%; bottom: calc(102px + env(safe-area-inset-bottom));
    transform: translateX(-50%); z-index: 7; display: none; gap: 6px; padding: 8px 10px; border-radius: 24px;
    background: rgba(15, 23, 36, .88); border: 1px solid rgba(255,255,255,.12);
    box-shadow: 0 12px 32px rgba(0,0,0,.5); backdrop-filter: blur(16px); max-width: calc(100vw - 16px); }
  #reactionPanel.open { display: flex; }
  .react-btn { border: 0; background: transparent; font-size: 25px; padding: 4px 5px; cursor: pointer;
    border-radius: 50%; transition: transform .12s ease, background .12s ease; line-height: 1; }
  .react-btn:active { transform: scale(1.25); background: rgba(255,255,255,.12); }
  #reactionsLayer { position: fixed; inset: 0; pointer-events: none; z-index: 5; overflow: hidden; }
  .float-reaction { position: absolute; bottom: 130px; font-size: 38px; filter: drop-shadow(0 4px 8px rgba(0,0,0,.45));
    animation: floatUp 2.6s ease-out forwards; }
  @keyframes floatUp {
    0% { opacity: 0; transform: translateY(24px) scale(.55); }
    14% { opacity: 1; transform: translateY(0) scale(1.15); }
    100% { opacity: 0; transform: translateY(-200px) scale(1.02); }
  }
  audio { display: none; }
</style>
</head>
<body>
<video id="remote" autoplay playsinline></video>
<video id="local" autoplay playsinline muted></video>
<audio id="remoteAudio" autoplay></audio>
<div id="shade-top"></div>
<div id="shade-bottom"></div>

<div id="topbar">
  <div id="avatarSmall"></div>
  <div id="title-box">
    <div id="name"></div>
    <div id="status"></div>
  </div>
  <div id="timer">00:00</div>
</div>

<div id="placeholder">
  <div id="avatar"></div>
  <div id="pname"></div>
  <div id="pstatus"></div>
</div>

<div id="reactionsLayer"></div>
<div id="reactionPanel">
  <button class="react-btn" type="button" data-emoji="❤️">❤️</button>
  <button class="react-btn" type="button" data-emoji="👍">👍</button>
  <button class="react-btn" type="button" data-emoji="😂">😂</button>
  <button class="react-btn" type="button" data-emoji="👏">👏</button>
  <button class="react-btn" type="button" data-emoji="😮">😮</button>
  <button class="react-btn" type="button" data-emoji="🎉">🎉</button>
  <button class="react-btn" type="button" data-emoji="🙏">🙏</button>
</div>

<div id="controls">
  <button class="ctrl" id="muteBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M12 14a3 3 0 0 0 3-3V5a3 3 0 0 0-6 0v6a3 3 0 0 0 3 3zm5-3a5 5 0 0 1-10 0H5a7 7 0 0 0 6 6.92V21h2v-3.08A7 7 0 0 0 19 11h-2z"/></svg></span>
    <span class="lbl" id="muteBtn_lbl"></span>
  </button>
  <button class="ctrl" id="speakerBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M3 9v6h4l5 5V4L7 9H3zm13.5 3A4.5 4.5 0 0 0 14 7.97v8.05A4.5 4.5 0 0 0 16.5 12zM14 3.23v2.06a7 7 0 0 1 0 13.42v2.06a9 9 0 0 0 0-17.54z"/></svg></span>
    <span class="lbl" id="speakerBtn_lbl"></span>
  </button>
  <button class="ctrl" id="camBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M17 10.5V7a1 1 0 0 0-1-1H4a1 1 0 0 0-1 1v10a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-3.5l4 4v-11l-4 4z"/></svg></span>
    <span class="lbl" id="camBtn_lbl"></span>
  </button>
  <button class="ctrl" id="flipBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M7 7h10l-3-3 1.4-1.4L20.8 8l-5.4 5.4L14 12l3-3H7V7zm10 10H7l3 3-1.4 1.4L3.2 16l5.4-5.4L10 12l-3 3h10v2z"/></svg></span>
    <span class="lbl" id="flipBtn_lbl"></span>
  </button>
  <button class="ctrl" id="reactionBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm0 18a8 8 0 1 1 0-16 8 8 0 0 1 0 16zM8.5 11a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3zm7 0a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3zM12 17.5c2.03 0 3.76-1.24 4.5-3h-9c.74 1.76 2.47 3 4.5 3z"/></svg></span>
    <span class="lbl" id="reactionBtn_lbl"></span>
  </button>
  <button class="ctrl" id="pipBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M19 11h-8v6h8v-6zm4 8V4c0-1.1-.9-2-2-2H3c-1.1 0-2 .9-2 2v16c0 1.1.9 2 2 2h18c1.1 0 2-.9 2-2zm-2 .02H3V4.02h18v14.99z"/></svg></span>
    <span class="lbl" id="pipBtn_lbl"></span>
  </button>
  <button class="ctrl end" id="endBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M6.6 10.8c1.4 2.8 3.8 5.1 6.6 6.6l2.2-2.2c.3-.3.7-.4 1-.2 1.1.4 2.3.6 3.6.6.6 0 1 .4 1 1V20c0 .6-.4 1-1 1C10.6 21 3 13.4 3 4c0-.6.4-1 1-1h3.5c.6 0 1 .4 1 1 0 1.2.2 2.4.6 3.6.1.4 0 .8-.2 1L6.6 10.8z"/></svg></span>
    <span class="lbl" id="endBtn_lbl"></span>
  </button>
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
  let speakerOn = true;
  let speakerAvailable = false;
  let facing = 'user';
  let pipActive = false;
  let remoteHasVideo = false;
  let connectedAt = 0;
  let timerHandle = null;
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

  function setStatus(text) {
    text = text || '';
    $('status').textContent = text;
    $('pstatus').textContent = text;
  }

  function setLabel(id, text) {
    const el = $(id + '_lbl');
    if (el) el.textContent = text || '';
  }

  function applyLabels() {
    setLabel('muteBtn', labels.mic || 'Микрофон');
    setLabel('speakerBtn', labels.speaker || 'Динамик');
    setLabel('flipBtn', labels.flip || 'Поворот');
    setLabel('reactionBtn', labels.reaction || 'Реакция');
    setLabel('pipBtn', pipActive ? (labels.restore || 'Развернуть') : (labels.pip || 'В окно'));
    setLabel('endBtn', labels.endShort || 'Завершить');
    updateControls();
  }

  function updateControls() {
    const mute = $('muteBtn');
    mute.classList.toggle('off', muted);
    mute.title = muted ? (labels.unmute || 'Unmute microphone') : (labels.mute || 'Mute microphone');

    const speaker = $('speakerBtn');
    speaker.style.display = speakerAvailable ? '' : 'none';
    speaker.classList.toggle('active', speakerOn);
    speaker.title = labels.speakerTitle || 'Speaker';

    const cam = $('camBtn');
    cam.style.display = '';
    cam.classList.toggle('off', videoCall && camOff);
    setLabel('camBtn', videoCall ? (labels.camera || 'Камера') : (labels.video || 'Видео'));
    cam.title = !videoCall
      ? (labels.video || 'Turn on video')
      : (camOff ? (labels.cameraOn || 'Camera on') : (labels.cameraOff || 'Camera off'));

    const flip = $('flipBtn');
    flip.style.display = videoCall ? '' : 'none';
    flip.title = labels.flip || 'Flip camera';

    const reaction = $('reactionBtn');
    reaction.style.display = '';

    const pip = $('pipBtn');
    pip.classList.toggle('active', pipActive);
    pip.title = pipActive ? (labels.restore || 'Restore') : (labels.pip || 'Picture in picture');

    $('endBtn').title = labels.end || 'End';
    const hasLocalVideo = !!localStream && localStream.getVideoTracks().length > 0 && !camOff;
    $('local').style.display = videoCall && hasLocalVideo ? 'block' : 'none';
    $('placeholder').style.display = remoteHasVideo ? 'none' : 'flex';
    if (!remoteHasVideo) {
      $('remote').style.display = 'none';
    }
  }

  function updateTimer() {
    if (!connectedAt) return;
    const total = Math.max(0, Math.floor((Date.now() - connectedAt) / 1000));
    const mm = String(Math.floor(total / 60)).padStart(2, '0');
    const ss = String(total % 60).padStart(2, '0');
    $('timer').textContent = mm + ':' + ss;
  }

  function startTimer() {
    if (timerHandle) return;
    connectedAt = Date.now();
    $('timer').style.display = '';
    updateTimer();
    timerHandle = setInterval(updateTimer, 1000);
  }

  function stopTimer() {
    if (timerHandle) {
      clearInterval(timerHandle);
      timerHandle = null;
    }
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

  function attachRemoteStream() {
    if (!remoteStream) return;
    if (remoteHasVideo) {
      videoCall = true;
      const remote = $('remote');
      if (remote.srcObject !== remoteStream) {
        remote.srcObject = remoteStream;
        remote.style.display = 'block';
        tryPlay(remote);
      }
      $('remoteAudio').srcObject = null;
      $('placeholder').style.display = 'none';
      updateControls();
    } else {
      const audio = $('remoteAudio');
      if (audio.srcObject !== remoteStream) {
        audio.srcObject = remoteStream;
        tryPlay(audio);
      }
      $('remote').style.display = 'none';
      $('placeholder').style.display = 'flex';
    }
  }

  async function start() {
    try {
      $('name').textContent = config.peerName || '';
      $('pname').textContent = config.peerName || '';
      const initial = (config.peerName || '?').slice(0, 1).toUpperCase();
      $('avatar').textContent = initial;
      $('avatarSmall').textContent = initial;
      setStatus(labels.connecting || 'Connecting...');

      const constraints = { audio: true, video: videoCall ? { facingMode: facing } : false };
      localStream = await navigator.mediaDevices.getUserMedia(constraints);
      if (videoCall) {
        $('local').srcObject = localStream;
        $('local').style.display = 'block';
      }

      pc = new RTCPeerConnection({ iceServers: config.iceServers || [] });
      pc.ontrack = (event) => {
        if (event.track && event.track.kind === 'video') remoteHasVideo = true;
        if (event.streams && event.streams[0]) {
          remoteStream = event.streams[0];
        } else if (event.track) {
          if (!remoteStream) remoteStream = new MediaStream();
          try { remoteStream.addTrack(event.track); } catch (e) { }
        }
        attachRemoteStream();
      };
      pc.onicecandidate = (event) => {
        if (event.candidate) sendToApp({ type: 'ice', candidate: event.candidate.toJSON() });
      };
      pc.onconnectionstatechange = () => {
        const state = pc ? pc.connectionState : 'closed';
        if (state === 'connected') {
          setStatus(labels.connected || 'Connected');
          startTimer();
          sendToApp({ type: 'state', state: state });
        } else if (state === 'failed') {
          setStatus(labels.failed || 'Connection failed');
          stopTimer();
          sendToApp({ type: 'state', state: state });
        } else if (state === 'disconnected') {
          setStatus(labels.reconnecting || 'Reconnecting...');
          sendToApp({ type: 'state', state: state });
        } else if (state === 'closed') {
          stopTimer();
          sendToApp({ type: 'state', state: state });
        }
      };
      localStream.getTracks().forEach(track => pc.addTrack(track, localStream));

      applyLabels();

      if (config.isCaller) {
        const offer = await pc.createOffer({ offerToReceiveAudio: true, offerToReceiveVideo: !!videoCall });
        await pc.setLocalDescription(offer);
        sendToApp({
          type: 'localDescription',
          description: { type: pc.localDescription.type, sdp: pc.localDescription.sdp }
        });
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
      speakerAvailable = !!msg.speakerAvailable;
      speakerOn = !!msg.speaker;
      facing = 'user';
      pipActive = false;
      remoteHasVideo = false;
      connectedAt = 0;
      stopTimer();
      $('timer').textContent = '00:00';
      $('timer').style.display = 'none';
      $('name').textContent = msg.peerName || '';
      $('pname').textContent = msg.peerName || '';
      const initial = (msg.peerName || '?').slice(0, 1).toUpperCase();
      $('avatar').textContent = initial;
      $('avatarSmall').textContent = initial;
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

    if (msg.type === 'pipState') {
      pipActive = !!msg.active;
      applyLabels();
      return;
    }

    if (msg.type === 'reaction') {
      showReaction(msg.emoji);
      return;
    }

    if (msg.type === 'labels') {
      labels = msg.labels || labels;
      applyLabels();
    }
  }

  async function startLocalVideo() {
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: facing }, audio: false });
      const track = stream.getVideoTracks()[0];
      localStream.addTrack(track);
      $('local').srcObject = localStream;
      $('local').style.transform = facing === 'environment' ? 'none' : 'scaleX(-1)';
      videoCall = true;
      camOff = false;
      if (pc) {
        pc.addTrack(track, localStream);
        const offer = await pc.createOffer();
        await pc.setLocalDescription(offer);
        sendToApp({
          type: 'localDescription',
          description: { type: pc.localDescription.type, sdp: pc.localDescription.sdp }
        });
      }
      updateControls();
    } catch (err) {
      sendToApp({ type: 'error', message: String(err && err.message || err) });
    }
  }

  function showReaction(emoji) {
    if (!emoji) return;
    const layer = $('reactionsLayer');
    const span = document.createElement('span');
    span.className = 'float-reaction';
    span.textContent = emoji;
    span.style.left = (36 + Math.random() * 28) + '%';
    layer.appendChild(span);
    setTimeout(() => { try { span.remove(); } catch (e) { } }, 2700);
  }

  function closeMedia() {
    stopTimer();
    try {
      if (pc) {
        pc.ontrack = null;
        pc.onicecandidate = null;
        pc.onconnectionstatechange = null;
        pc.close();
      }
    } catch (e) { }
    pc = null;
    try {
      if (localStream) localStream.getTracks().forEach(t => t.stop());
    } catch (e) { }
    localStream = null;
  }

  $('muteBtn').addEventListener('click', () => {
    if (!localStream) return;
    muted = !muted;
    localStream.getAudioTracks().forEach(t => { t.enabled = !muted; });
    updateControls();
  });

  $('speakerBtn').addEventListener('click', () => {
    speakerOn = !speakerOn;
    updateControls();
    sendToApp({ type: 'speaker', enabled: speakerOn });
  });

  $('camBtn').addEventListener('click', async () => {
    if (!localStream) return;
    if (!videoCall) {
      await startLocalVideo();
      return;
    }

    camOff = !camOff;
    localStream.getVideoTracks().forEach(t => { t.enabled = !camOff; });
    updateControls();
  });

  $('flipBtn').addEventListener('click', async () => {
    if (!localStream || !videoCall || !pc) return;
    const next = facing === 'user' ? 'environment' : 'user';
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: next }, audio: false });
      const newTrack = stream.getVideoTracks()[0];
      const sender = pc.getSenders().find(s => s.track && s.track.kind === 'video');
      if (sender) await sender.replaceTrack(newTrack);
      const oldTrack = localStream.getVideoTracks()[0];
      if (oldTrack) {
        localStream.removeTrack(oldTrack);
        oldTrack.stop();
      }
      localStream.addTrack(newTrack);
      newTrack.enabled = !camOff;
      $('local').srcObject = localStream;
      facing = next;
      $('local').style.transform = facing === 'environment' ? 'none' : 'scaleX(-1)';
    } catch (e) {
      // Второй камеры может не быть.
    }
  });

  $('reactionBtn').addEventListener('click', () => {
    $('reactionPanel').classList.toggle('open');
  });

  document.querySelectorAll('.react-btn').forEach(btn => {
    btn.addEventListener('click', () => {
      const emoji = btn.getAttribute('data-emoji') || '';
      $('reactionPanel').classList.remove('open');
      if (!emoji) return;
      showReaction(emoji);
      sendToApp({ type: 'reaction', emoji: emoji });
    });
  });

  document.addEventListener('pointerdown', (e) => {
    const target = e.target;
    if (!(target instanceof Element)) return;
    if (!target.closest('#reactionPanel') && !target.closest('#reactionBtn')) {
      $('reactionPanel').classList.remove('open');
    }
  });

  $('pipBtn').addEventListener('click', () => {
    sendToApp({ type: 'pip', action: pipActive ? 'exit' : 'enter' });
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
    applyLabels();
    sendToApp({ type: 'ready' });
  });
})();
</script>
</body>
</html>
""";
}
