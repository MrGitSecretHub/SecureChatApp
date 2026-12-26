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
  #remote { position: fixed; inset: 0; width: 100%; height: 100%; object-fit: contain; background: #05080f; display: none; z-index: 0; }
  #shade-top { position: fixed; top: 0; left: 0; right: 0; height: 150px; z-index: 1; pointer-events: none;
    background: linear-gradient(180deg, rgba(0,0,0,.62) 0%, rgba(0,0,0,0) 100%); }
  #shade-bottom { position: fixed; bottom: 0; left: 0; right: 0; height: 190px; z-index: 1; pointer-events: none;
    background: linear-gradient(0deg, rgba(0,0,0,.72) 0%, rgba(0,0,0,0) 100%); }
  #local { position: fixed; top: calc(82px + env(safe-area-inset-top)); right: 14px; width: 28vw;
    max-width: 148px; height: 21vh; max-height: 196px; object-fit: cover; border-radius: 16px;
    border: 1px solid rgba(255,255,255,.28); background: #111827; display: none; z-index: 3;
    box-shadow: 0 8px 24px rgba(0,0,0,.45); transform: scaleX(-1); }
  #local.screen { object-fit: contain; background: #000; }
  #topbar { position: fixed; top: 0; left: 0; right: 0; z-index: 4; display: flex; align-items: center;
    gap: 12px; padding: calc(14px + env(safe-area-inset-top)) 18px 10px; }
  #avatarSmall { width: 42px; height: 42px; border-radius: 50%; flex: 0 0 auto; display: flex;
    align-items: center; justify-content: center; font-weight: 700; font-size: 18px;
    background: linear-gradient(135deg, #4C9AFF, #2563EB); box-shadow: 0 2px 10px rgba(0,0,0,.35); }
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

  #controls { position: fixed; left: 50%; bottom: calc(18px + env(safe-area-inset-bottom));
    transform: translateX(-50%); z-index: 6; display: flex; align-items: flex-start; justify-content: center;
    gap: 3px; padding: 7px 6px 6px; border-radius: 22px;
    background: rgba(23, 33, 43, .86); border: 1px solid rgba(255,255,255,.10);
    box-shadow: 0 14px 40px rgba(0,0,0,.5); backdrop-filter: blur(16px); max-width: calc(100vw - 8px); }
  .ctrl { display: flex; flex-direction: column; align-items: center; gap: 3px; border: 0; padding: 0;
    background: transparent; color: #fff; width: 40px; cursor: pointer; font-family: inherit; }
  .ctrl .circle { width: 38px; height: 38px; border-radius: 50%; display: flex; align-items: center;
    justify-content: center; background: rgba(255,255,255,.14); transition: background .15s ease, transform .1s ease;
    color: #fff; }
  .ctrl:active .circle { transform: scale(.94); }
  .ctrl .lbl { font-size: 9.5px; line-height: 1.1; opacity: .84; max-width: 44px; text-align: center;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .ctrl svg { width: 18px; height: 18px; fill: currentColor; display: block; }
  .ctrl.off .circle { background: #EF4444; }
  .ctrl.active .circle { background: #16A34A; }
  .ctrl.end .circle { background: #EF4444; width: 40px; height: 40px; }
  @media (min-width: 600px) {
    #controls { bottom: calc(24px + env(safe-area-inset-bottom)); gap: 9px; padding: 11px 15px 9px; border-radius: 28px; }
    .ctrl { width: 56px; gap: 5px; }
    .ctrl .circle { width: 48px; height: 48px; }
    .ctrl .lbl { font-size: 10px; max-width: 62px; }
    .ctrl svg { width: 23px; height: 23px; }
    .ctrl.end .circle { width: 50px; height: 50px; }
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
  #remoteSpeakFrame { position: fixed; inset: 0; z-index: 2; pointer-events: none; opacity: 0;
    border: 4px solid #22C55E; box-shadow: inset 0 0 28px rgba(34,197,94,.28);
    transition: opacity .14s ease; }
  #remoteSpeakFrame.active { opacity: 1; }
  #local.speaking { border-color: #22C55E; box-shadow: 0 0 0 2px #22C55E, 0 8px 24px rgba(34,197,94,.45); }
  #avatarSmall.speaking { box-shadow: 0 0 0 3px #22C55E, 0 0 16px rgba(34,197,94,.6); }
  #placeholder.speaking #avatar { box-shadow: 0 0 0 4px #22C55E, 0 0 34px rgba(34,197,94,.5); }
  #muteBtn.speaking .circle { box-shadow: 0 0 0 2px #22C55E, 0 0 12px rgba(34,197,94,.6); }
  .ctrl.holding .circle { background: #F59E0B; }
  #holdBanner, #remoteHoldBanner, #waitingBanner { position: fixed; left: 50%;
    transform: translateX(-50%); z-index: 8; display: none; align-items: center;
    justify-content: center; text-align: center; padding: 10px 18px; border-radius: 16px;
    font-size: 14px; font-weight: 650; box-shadow: 0 8px 24px rgba(0,0,0,.45); max-width: calc(100vw - 32px); }
  #holdBanner { top: calc(86px + env(safe-area-inset-top)); background: rgba(245,158,11,.94); color: #111827; }
  #remoteHoldBanner { top: calc(134px + env(safe-area-inset-top)); background: rgba(37,99,235,.94); color: #fff; }
  #waitingBanner { top: calc(182px + env(safe-area-inset-top)); background: rgba(30,41,59,.96);
    border: 1px solid rgba(255,255,255,.18); color: #fff; flex-direction: column; gap: 6px; }
  #recordBanner, #peerRecordBanner { position: fixed; left: 50%; transform: translateX(-50%); z-index: 8; display: none;
    align-items: center; justify-content: center; text-align: center; padding: 10px 18px; border-radius: 16px;
    font-size: 14px; font-weight: 650; box-shadow: 0 8px 24px rgba(0,0,0,.45); max-width: calc(100vw - 32px); }
  #recordBanner { top: calc(230px + env(safe-area-inset-top)); background: rgba(220,38,38,.94); color: #fff; }
  #peerRecordBanner { top: calc(278px + env(safe-area-inset-top)); background: rgba(30,41,59,.96); color: #fff; }
  #recordBtn.recording .circle { background: #DC2626; }
  audio { display: none; }
body.native-ui #topbar, body.native-ui #controls, body.native-ui #placeholder, body.native-ui #reactionPanel, body.native-ui #shade-top, body.native-ui #shade-bottom, body.native-ui #groupIcon, body.native-ui #holdBanner, body.native-ui #remoteHoldBanner, body.native-ui #waitingBanner, body.native-ui #recordBanner, body.native-ui #peerRecordBanner { display: none !important; }
body.native-ui { background: #000 !important; }
</style>
</head>
<body>
<video id="remote" autoplay playsinline></video>
<video id="local" autoplay playsinline muted></video>
<audio id="remoteAudio" autoplay></audio>
<div id="remoteSpeakFrame"></div>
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
<div id="holdBanner"></div>
<div id="remoteHoldBanner"></div>
<div id="waitingBanner"></div>
<div id="recordBanner"></div>
<div id="peerRecordBanner"></div>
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
  <button class="ctrl" id="screenBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M21 3H3c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h7v2H8v2h8v-2h-2v-2h7c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm0 14H3V5h18v12z"/></svg></span>
    <span class="lbl" id="screenBtn_lbl"></span>
  </button>
  <button class="ctrl" id="holdBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M6 5h4v14H6V5zm8 0h4v14h-4V5z"/></svg></span>
    <span class="lbl" id="holdBtn_lbl"></span>
  </button>
  <button class="ctrl" id="recordBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm0 3a7 7 0 1 1 0 14 7 7 0 0 1 0-14z"/></svg></span>
    <span class="lbl" id="recordBtn_lbl"></span>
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
  let audioCtx = null;
  let localAudioSlot = null;
  let remoteAudioSlot = null;
  let remoteAudioStream = null;
  let speechTimer = null;
  let localLevel = 0;
  let remoteLevel = 0;
  let localSpeaking = false;
  let remoteSpeaking = false;
  let localLastLoud = 0;
  let remoteLastLoud = 0;
  const SPEAK_ON = 0.018;
  const SPEAK_OFF = 0.008;
  const SPEAK_HOLD_MS = 500;
  let speechBuf = null;
  let holding = false;
  let remoteHolding = false;
  let iceRestartTimer = null;
  let iceRestartAttempts = 0;
  let iceRestarting = false;
  let remoteScreenActive = false;
  let savedTrackStates = null;
  let waitingHint = '';
  let recording = false;
  let peerRecording = false;
  let mediaRecorder = null;
  let recordingStream = null;
  let recordingCtx = null;
  let recordingMime = 'audio/webm';

  let screenStream = null;
  let screenActive = false;
  let nativeUi = false;
  let nativeScreenShare = false;
  let nativeScreenPending = false;
  let nativeScreenCanvas = null;
  let nativeScreenCtx = null;
  let nativeScreenImage = null;
  let nativeScreenTrack = null;
  let lastUiState = '';
  const hasGetDisplayMedia = !!(navigator.mediaDevices && typeof navigator.mediaDevices.getDisplayMedia === 'function');
  function canScreenShareNow() { return hasGetDisplayMedia || nativeScreenShare; }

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

  function sendUiState(force) {
    if (!nativeUi) return;
    const state = {
      type: 'uiState',
      group: false,
      video: videoCall,
      muted: muted,
      camOff: camOff,
      speakerOn: speakerOn,
      speakerAvailable: speakerAvailable,
      screenActive: screenActive,
      screenPending: nativeScreenPending,
      screenShare: nativeScreenShare,
      screenShareAvailable: canScreenShareNow(),
      remoteHasVideo: remoteHasVideo,
      pipActive: pipActive,
      connectedAt: connectedAt,
      localSpeaking: localSpeaking,
      remoteSpeaking: remoteSpeaking,
      hold: holding,
      remoteHold: remoteHolding,
      recording: recording,
      peerRecording: peerRecording,
      connectionState: pc ? pc.connectionState : 'new',
      participantCount: 2
    };
    const signature = JSON.stringify(state);
    if (!force && signature === lastUiState) return;
    lastUiState = signature;
    sendToApp(state);
  }

  function setStatus(text) {
    text = waitingHint || text || '';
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
    setLabel('screenBtn', screenActive ? (labels.screenStop || 'Стоп') : (labels.screen || 'Экран'));
    setLabel('holdBtn', holding ? (labels.unhold || 'Снять удержание') : (labels.hold || 'Удержание'));
    setLabel('recordBtn', recording ? (labels.recordStop || 'Стоп') : (labels.record || 'Запись'));
    if (recording) $('recordBanner').textContent = labels.recording || 'Идёт запись разговора';
    if (peerRecording) $('peerRecordBanner').textContent = labels.peerRecording || 'Собеседник записывает разговор';
    setLabel('reactionBtn', labels.reaction || 'Реакция');
    setLabel('pipBtn', pipActive ? (labels.restore || 'Развернуть') : (labels.pip || 'В окно'));
    setLabel('endBtn', labels.endShort || 'Завершить');
    if (holding) $('holdBanner').textContent = labels.onHold || 'На удержании';
    if (remoteHolding) $('remoteHoldBanner').textContent = labels.peerOnHold || 'Собеседник на удержании';
    if (waitingHint) $('waitingBanner').textContent = waitingHint;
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
    cam.style.display = screenActive ? 'none' : '';
    cam.classList.toggle('off', videoCall && camOff);
    setLabel('camBtn', videoCall ? (labels.camera || 'Камера') : (labels.video || 'Видео'));
    cam.title = !videoCall
      ? (labels.video || 'Turn on video')
      : (camOff ? (labels.cameraOn || 'Camera on') : (labels.cameraOff || 'Camera off'));

    const flip = $('flipBtn');
    flip.style.display = videoCall && !screenActive ? '' : 'none';
    flip.title = labels.flip || 'Flip camera';

    const screen = $('screenBtn');
    screen.style.display = canScreenShareNow() ? '' : 'none';
    screen.classList.toggle('active', screenActive);
    screen.title = screenActive ? (labels.screenStop || 'Stop sharing') : (labels.screen || 'Share screen');
    setLabel('screenBtn', screenActive ? (labels.screenStop || 'Стоп') : (labels.screen || 'Экран'));

    const hold = $('holdBtn');
    hold.classList.toggle('holding', holding);
    hold.title = holding ? (labels.unhold || 'Снять удержание') : (labels.hold || 'Удержание');
    setLabel('holdBtn', holding ? (labels.unhold || 'Снять удержание') : (labels.hold || 'Удержание'));

    const record = $('recordBtn');
    record.classList.toggle('recording', recording);
    record.title = recording ? (labels.recordStop || 'Остановить запись') : (labels.record || 'Записать');
    setLabel('recordBtn', recording ? (labels.recordStop || 'Стоп') : (labels.record || 'Запись'));
    $('recordBanner').style.display = recording ? 'flex' : 'none';
    $('peerRecordBanner').style.display = peerRecording ? 'flex' : 'none';

    const reaction = $('reactionBtn');
    reaction.style.display = '';

    const pip = $('pipBtn');
    pip.classList.toggle('active', pipActive);
    pip.title = pipActive ? (labels.restore || 'Restore') : (labels.pip || 'Picture in picture');

    $('endBtn').title = labels.end || 'End';
    const hasLocalVideo = !!localStream && localStream.getVideoTracks().length > 0 && !camOff;
    $('local').srcObject = screenActive && screenStream ? screenStream : localStream;
    $('local').classList.toggle('screen', screenActive);
    $('local').style.transform = screenActive ? 'none' : 'scaleX(-1)';
    $('local').style.display = videoCall && (screenActive || hasLocalVideo) ? 'block' : 'none';
    $('placeholder').style.display = remoteHasVideo ? 'none' : 'flex';
    if (!remoteHasVideo) {
      $('remote').style.display = 'none';
    }
    applySpeakingUi();
    sendUiState();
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
    sendUiState(true);
  }

  function stopTimer() {
    if (timerHandle) {
      clearInterval(timerHandle);
      timerHandle = null;
    }
  }

  function resumeCallTimer() {
    if (timerHandle || !connectedAt) return;
    updateTimer();
    timerHandle = setInterval(updateTimer, 1000);
  }

  function applyRemoteMute() {
    const mutedByHold = holding || remoteHolding;
    const remote = $('remote');
    const audio = $('remoteAudio');
    if (remote) remote.muted = mutedByHold;
    if (audio) audio.muted = mutedByHold;
  }

  function applyHold(on, silent) {
    if (holding === on) return;
    holding = on;
    if (on) {
      savedTrackStates = [];
      for (const stream of [localStream, screenStream].filter(Boolean)) {
        for (const track of stream.getTracks()) {
          savedTrackStates.push({ track: track, enabled: track.enabled });
          try { track.enabled = false; } catch (e) { }
        }
      }
      // На удержании останавливаем индикатор речи и таймер длительности,
      // а также захват нативного экрана (локальное видео/камера замирают).
      stopSpeakingLoop();
      stopTimer();
      if (nativeUi && screenActive) {
        sendToApp({ type: 'screenShare', action: 'stop' });
        screenActive = false;
        nativeScreenPending = false;
        const cameraTrack = localStream ? localStream.getVideoTracks()[0] : null;
        if (pc && cameraTrack) {
          const sender = pc.getSenders().find(s => s.track === null || (s.track && s.track.kind === 'video'));
          if (sender) sender.replaceTrack(cameraTrack).catch(() => { });
        }
      }
      $('holdBanner').textContent = labels.onHold || 'На удержании';
      $('holdBanner').style.display = 'flex';
    } else {
      if (savedTrackStates) {
        for (const item of savedTrackStates) {
          try { item.track.enabled = item.enabled; } catch (e) { }
        }
        savedTrackStates = null;
      }
      startSpeakingLoop();
      resumeCallTimer();
      $('holdBanner').style.display = 'none';
    }
    applyRemoteMute();
    updateControls();
    if (!silent) sendToApp({ type: 'holdChanged', on: holding });
  }

  function applyRemoteScreen(on, hasCamera) {
    remoteScreenActive = !!on;
    if (on) {
      remoteHasVideo = true;
    } else if (!hasCamera) {
      remoteHasVideo = false;
    }
    attachRemoteStream();
    updateControls();
    sendUiState(true);
  }

  function applyRemoteHold(on, fromName) {
    remoteHolding = !!on;
    const banner = $('remoteHoldBanner');
    if (remoteHolding) {
      banner.textContent = (labels.peerOnHold || 'Собеседник на удержании') + (fromName ? ' · ' + fromName : '');
      banner.style.display = 'flex';
    } else {
      banner.style.display = 'none';
    }
    applyRemoteMute();
    sendUiState(true);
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

  function ensureAudioContext() {
    try {
      if (!audioCtx) {
        const Ctor = window.AudioContext || window.webkitAudioContext;
        if (!Ctor) return null;
        audioCtx = new Ctor();
      }
      if (audioCtx.state === 'suspended') audioCtx.resume().catch(() => { });
      return audioCtx;
    } catch (e) { return null; }
  }

  function makeAnalyser(stream) {
    const ctx = ensureAudioContext();
    if (!ctx || !stream || typeof stream.getAudioTracks !== 'function' ||
        stream.getAudioTracks().length === 0) {
      return null;
    }
    try {
      const source = ctx.createMediaStreamSource(stream);
      const analyser = ctx.createAnalyser();
      analyser.fftSize = 512;
      analyser.smoothingTimeConstant = 0.25;
      source.connect(analyser);
      return { source: source, analyser: analyser };
    } catch (e) { return null; }
  }

  function dropAudioSlot(slot) {
    if (!slot) return null;
    try { slot.source.disconnect(); } catch (e) { }
    try { slot.analyser.disconnect(); } catch (e) { }
    return null;
  }

  function readAnalyserLevel(slot) {
    if (!slot) return 0;
    const analyser = slot.analyser;
    if (!speechBuf || speechBuf.length !== analyser.fftSize) {
      speechBuf = new Uint8Array(analyser.fftSize);
    }
    analyser.getByteTimeDomainData(speechBuf);
    let sum = 0;
    for (let i = 0; i < speechBuf.length; i++) {
      const v = (speechBuf[i] - 128) / 128;
      sum += v * v;
    }
    return Math.sqrt(sum / speechBuf.length);
  }

  function attachLocalAnalyser() {
    localAudioSlot = dropAudioSlot(localAudioSlot);
    if (!localStream) return;
    localAudioSlot = makeAnalyser(localStream);
  }

  function attachRemoteAnalyser() {
    if (remoteAudioSlot && remoteAudioStream === remoteStream) return;
    remoteAudioSlot = dropAudioSlot(remoteAudioSlot);
    remoteAudioStream = null;
    if (!remoteStream) return;
    const built = makeAnalyser(remoteStream);
    if (built) {
      remoteAudioSlot = built;
      remoteAudioStream = remoteStream;
    }
  }

  function applySpeakingUi() {
    const frame = $('remoteSpeakFrame');
    if (frame) frame.classList.toggle('active', remoteSpeaking && remoteHasVideo);
    $('placeholder').classList.toggle('speaking', remoteSpeaking);
    $('avatarSmall').classList.toggle('speaking', remoteSpeaking);
    $('local').classList.toggle('speaking', localSpeaking && !muted);
    $('muteBtn').classList.toggle('speaking', localSpeaking && !muted);
    sendUiState();
  }

  function updateSpeaking() {
    const now = Date.now();
    const localRaw = muted ? 0 : readAnalyserLevel(localAudioSlot);
    const remoteRaw = readAnalyserLevel(remoteAudioSlot);
    localLevel = localLevel * 0.65 + localRaw * 0.35;
    remoteLevel = remoteLevel * 0.65 + remoteRaw * 0.35;
    if (localLevel >= SPEAK_ON) localLastLoud = now;
    if (remoteLevel >= SPEAK_ON) remoteLastLoud = now;
    const nextLocal = !muted && (localLevel >= SPEAK_ON ||
      (now - localLastLoud <= SPEAK_HOLD_MS && localLevel >= SPEAK_OFF));
    const nextRemote = remoteLevel >= SPEAK_ON ||
      (now - remoteLastLoud <= SPEAK_HOLD_MS && remoteLevel >= SPEAK_OFF);
    if (nextLocal !== localSpeaking || nextRemote !== remoteSpeaking) {
      localSpeaking = nextLocal;
      remoteSpeaking = nextRemote;
      applySpeakingUi();
    }
  }

  function startSpeakingLoop() {
    ensureAudioContext();
    if (!speechTimer) speechTimer = setInterval(updateSpeaking, 100);
  }

  function stopSpeakingLoop() {
    if (speechTimer) {
      clearInterval(speechTimer);
      speechTimer = null;
    }
    localSpeaking = false;
    remoteSpeaking = false;
    localLevel = 0;
    remoteLevel = 0;
    localLastLoud = 0;
    remoteLastLoud = 0;
    localAudioSlot = dropAudioSlot(localAudioSlot);
    remoteAudioSlot = dropAudioSlot(remoteAudioSlot);
    remoteAudioStream = null;
    applySpeakingUi();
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
    applyRemoteMute();
  }

  async function tryIceRestart() {
    if (!pc || !config || !config.isCaller || iceRestarting) return;
    if (iceRestartAttempts >= 4) {
      sendToApp({ type: 'state', state: 'failed' });
      return;
    }
    if (pc.connectionState === 'connected') return;
    iceRestarting = true;
    iceRestartAttempts++;
    try {
      if (pc.restartIce) pc.restartIce();
      const offer = await pc.createOffer({ iceRestart: true, offerToReceiveAudio: true, offerToReceiveVideo: !!videoCall });
      await pc.setLocalDescription(offer);
      sendToApp({
        type: 'localDescription',
        description: { type: pc.localDescription.type, sdp: pc.localDescription.sdp }
      });
    } catch (e) {
    } finally {
      iceRestarting = false;
    }
  }

  window.addEventListener('online', () => {
    if (config && config.isCaller) {
      iceRestartAttempts = 0;
      tryIceRestart();
    }
  });
  window.addEventListener('offline', () => {
    setStatus(labels.reconnecting || 'Переподключение…');
    sendToApp({ type: 'state', state: 'disconnected' });
  });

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
      attachLocalAnalyser();
      startSpeakingLoop();
      if (videoCall) {
        $('local').srcObject = localStream;
        $('local').style.display = 'block';
      }

      pc = new RTCPeerConnection({ iceServers: config.iceServers || [] });
      pc.ontrack = (event) => {
        const track = event.track;
        if (!track) return;
        if (!remoteStream) remoteStream = new MediaStream();
        const addRemoteTrack = (t) => {
          try {
            if (t && !remoteStream.getTracks().some(item => item.id === t.id)) remoteStream.addTrack(t);
          } catch (e) { }
        };
        addRemoteTrack(track);
        if (event.streams && event.streams[0]) {
          for (const t of event.streams[0].getTracks()) addRemoteTrack(t);
        }
        if (track.kind === 'video') remoteHasVideo = true;
        attachRemoteStream();
        attachRemoteAnalyser();
      };
      pc.onicecandidate = (event) => {
        if (event.candidate) sendToApp({ type: 'ice', candidate: event.candidate.toJSON() });
      };
      pc.onconnectionstatechange = () => {
        const state = pc ? pc.connectionState : 'closed';
        if (state === 'connected') {
          iceRestartAttempts = 0;
          if (iceRestartTimer) { clearTimeout(iceRestartTimer); iceRestartTimer = null; }
          setStatus(labels.connected || 'Соединено');
          startTimer();
          sendToApp({ type: 'state', state: state });
        } else if (state === 'failed') {
          setStatus(labels.reconnecting || 'Переподключение…');
          sendToApp({ type: 'state', state: 'disconnected' });
          if (config && config.isCaller) {
            if (iceRestartTimer) clearTimeout(iceRestartTimer);
            iceRestartTimer = setTimeout(() => { iceRestartTimer = null; tryIceRestart(); }, 600);
          }
        } else if (state === 'disconnected') {
          setStatus(labels.reconnecting || 'Переподключение…');
          sendToApp({ type: 'state', state: state });
          if (config && config.isCaller) {
            if (iceRestartTimer) clearTimeout(iceRestartTimer);
            iceRestartTimer = setTimeout(() => { iceRestartTimer = null; tryIceRestart(); }, 1500);
          }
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
      nativeUi = !!msg.nativeUi;
      nativeScreenShare = !!msg.nativeScreenShare;
      nativeScreenPending = false;
      document.body.classList.toggle('native-ui', nativeUi);
      videoCall = !!msg.video;
      labels = msg.labels || {};
      speakerAvailable = !!msg.speakerAvailable;
      speakerOn = !!msg.speaker;
      facing = 'user';
      pipActive = false;
      screenActive = false;
      screenStream = null;
      remoteHasVideo = false;
      connectedAt = 0;
      holding = false;
      remoteHolding = false;
      recording = false;
      peerRecording = false;
      remoteScreenActive = false;
      savedTrackStates = null;
      waitingHint = '';
      $('holdBanner').style.display = 'none';
      $('remoteHoldBanner').style.display = 'none';
      $('recordBanner').style.display = 'none';
      $('peerRecordBanner').style.display = 'none';
      $('waitingBanner').style.display = 'none';
      applyRemoteMute();
      stopSpeakingLoop();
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

    if (msg.type === 'command') {
      ensureAudioContext();
      const name = msg.name || '';
      const btnId = name === 'mute' ? 'muteBtn'
        : name === 'speaker' ? 'speakerBtn'
        : name === 'camera' ? 'camBtn'
        : name === 'flip' ? 'flipBtn'
        : name === 'screenShare' ? 'screenBtn'
        : name === 'hold' ? 'holdBtn'
        : name === 'record' ? 'recordBtn'
        : name === 'reaction' ? 'reactionBtn'
        : name === 'pip' ? 'pipBtn'
        : name === 'hangup' ? 'endBtn' : '';
      if (btnId) { const el = $(btnId); if (el) el.click(); }
      if (name === 'react' && msg.emoji) {
        const btn = document.querySelector('.react-btn[data-emoji="' + String(msg.emoji).replace(/"/g, '') + '"]');
        if (btn) btn.click();
      }
      return;
    }

    if (msg.type === 'screenShareReady') {
      await beginNativeScreenShare(msg.width, msg.height);
      return;
    }

    if (msg.type === 'screenShareError') {
      nativeScreenPending = false;
      updateControls();
      return;
    }

    if (msg.type === 'screenShareStopped') {
      await stopScreenShare(false);
      return;
    }

    if (msg.type === 'setHold') {
      applyHold(!!msg.on, true);
      return;
    }

    if (msg.type === 'hold') {
      applyRemoteHold(!!msg.on, msg.fromUsername || '');
      return;
    }

    if (msg.type === 'remoteScreen') {
      applyRemoteScreen(!!msg.on, !!msg.hasCamera);
      return;
    }

    if (msg.type === 'record') {
      applyPeerRecording(!!msg.on, msg.fromUsername || '');
      return;
    }

    if (msg.type === 'waitingHint') {
      waitingHint = msg.text || labels.peerOnOtherLine || 'Собеседник на другой линии · может принять позже';
      setStatus(waitingHint);
      $('waitingBanner').textContent = waitingHint;
      $('waitingBanner').style.display = 'flex';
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
        const sender = pc.getSenders().find(s => s.track === null || (s.track && s.track.kind === 'video'));
        if (sender) {
          await sender.replaceTrack(track);
        } else {
          pc.addTrack(track, localStream);
          const offer = await pc.createOffer();
          await pc.setLocalDescription(offer);
          sendToApp({
            type: 'localDescription',
            description: { type: pc.localDescription.type, sdp: pc.localDescription.sdp }
          });
        }
      }
      updateControls();
    } catch (err) {
      camOff = false;
      updateControls();
      sendToApp({ type: 'error', message: String(err && err.message || err) });
    }
  }

  async function stopLocalVideo() {
    camOff = true;
    const tracks = localStream ? localStream.getVideoTracks().slice() : [];
    for (const track of tracks) {
      try {
        localStream.removeTrack(track);
        track.stop();
      } catch (e) { }
    }
    if (pc) {
      const sender = pc.getSenders().find(s => s.track === null || (s.track && s.track.kind === 'video'));
      if (sender) {
        try { await sender.replaceTrack(null); } catch (e) { }
      }
    }
    updateControls();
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

  async function startScreenShare() {
    if (screenActive || nativeScreenPending || !canScreenShareNow() || !pc) return;
    if (nativeScreenShare) {
      nativeScreenPending = true;
      updateControls();
      sendToApp({ type: 'screenShare', action: 'start' });
      return;
    }
    try {
      screenStream = await navigator.mediaDevices.getDisplayMedia({ video: true, audio: false });
      const screenTrack = screenStream.getVideoTracks()[0];
      screenTrack.addEventListener('ended', () => { stopScreenShare(); });
      videoCall = true;
      const sender = pc.getSenders().find(s => s.track && s.track.kind === 'video')
        || pc.getSenders().find(s => s.track === null);
      if (sender) {
        await sender.replaceTrack(screenTrack);
      } else {
        pc.addTrack(screenTrack, screenStream);
        const offer = await pc.createOffer();
        await pc.setLocalDescription(offer);
        sendToApp({
          type: 'localDescription',
          description: { type: pc.localDescription.type, sdp: pc.localDescription.sdp }
        });
      }
      screenActive = true;
      updateControls();
      sendToApp({ type: 'screenState', on: true, camera: false });
    } catch (err) {
      try { screenStream?.getTracks().forEach(t => t.stop()); } catch (e) { }
      screenStream = null;
      screenActive = false;
      updateControls();
    }
  }

  async function beginNativeScreenShare(width, height) {
    if (!nativeScreenShare || !pc || screenActive) { sendToApp({ type: 'screenShareError' }); return; }
    try {
      const w = Math.max(160, Math.floor(width) || 720);
      const h = Math.max(120, Math.floor(height) || 720);
      nativeScreenCanvas = nativeScreenCanvas || document.createElement('canvas');
      nativeScreenCanvas.width = w;
      nativeScreenCanvas.height = h;
      nativeScreenCanvas.style.cssText = 'position:fixed;left:-10000px;top:0;width:1px;height:1px;opacity:0.01;pointer-events:none;';
      if (!nativeScreenCanvas.parentNode) document.body.appendChild(nativeScreenCanvas);
      nativeScreenCtx = nativeScreenCanvas.getContext('2d', { alpha: false });
      screenStream = nativeScreenCanvas.captureStream(0);
      const screenTrack = screenStream.getVideoTracks()[0];
      if (screenTrack.contentHint !== undefined) screenTrack.contentHint = 'detail';
      nativeScreenTrack = screenTrack;
      videoCall = true;
      const sender = pc.getSenders().find(s => s.track && s.track.kind === 'video')
        || pc.getSenders().find(s => s.track === null);
      if (sender) {
        await sender.replaceTrack(screenTrack);
      } else {
        pc.addTrack(screenTrack, screenStream);
        const offer = await pc.createOffer();
        await pc.setLocalDescription(offer);
        sendToApp({
          type: 'localDescription',
          description: { type: pc.localDescription.type, sdp: pc.localDescription.sdp }
        });
      }
      screenActive = true;
      nativeScreenPending = false;
      updateControls();
      sendToApp({ type: 'screenState', on: true, camera: false });
      sendUiState(true);
    } catch (err) {
      screenActive = false;
      nativeScreenPending = false;
      nativeScreenCanvas = null;
      nativeScreenCtx = null;
      nativeScreenTrack = null;
      try { screenStream?.getTracks().forEach(t => t.stop()); } catch (e) { }
      screenStream = null;
      sendToApp({ type: 'screenShareError' });
      updateControls();
    }
  }

  window.__scNativeScreenFrame = function (b64, w, h) {
    if (!nativeScreenCanvas || !nativeScreenCtx || !nativeScreenTrack) {
      sendToApp({ type: 'screenFrameAck' });
      return;
    }
    if (nativeScreenCanvas.width !== w || nativeScreenCanvas.height !== h) {
      nativeScreenCanvas.width = w;
      nativeScreenCanvas.height = h;
    }
    const img = nativeScreenImage || (nativeScreenImage = new Image());
    img.onload = function () {
      try {
        nativeScreenCtx.drawImage(img, 0, 0, nativeScreenCanvas.width, nativeScreenCanvas.height);
        if (nativeScreenTrack.requestFrame) nativeScreenTrack.requestFrame();
      } catch (e) { }
      sendToApp({ type: 'screenFrameAck' });
    };
    img.onerror = function () { sendToApp({ type: 'screenFrameAck' }); };
    img.src = 'data:image/jpeg;base64,' + b64;
  };

  async function stopScreenShare(notifyNative) {
    if (!screenActive && !nativeScreenPending) return;
    const wasNative = nativeScreenShare;
    screenActive = false;
    nativeScreenPending = false;
    if (wasNative && notifyNative !== false) {
      sendToApp({ type: 'screenShare', action: 'stop' });
    }
    try { screenStream?.getTracks().forEach(t => t.stop()); } catch (e) { }
    screenStream = null;
    nativeScreenTrack = null;
    nativeScreenCanvas = null;
    nativeScreenCtx = null;
    nativeScreenImage = null;
    const cameraTrack = localStream ? localStream.getVideoTracks()[0] : null;
    if (pc && cameraTrack) {
      const sender = pc.getSenders().find(s => s.track === null || (s.track && s.track.kind === 'video'));
      if (sender) {
        try { await sender.replaceTrack(cameraTrack || null); } catch (e) { }
      }
    }
    updateControls();
    sendToApp({ type: 'screenState', on: false, camera: !!cameraTrack && !camOff });
  }

  function applyPeerRecording(on, fromName) {
    peerRecording = !!on;
    if (peerRecording) {
      $('peerRecordBanner').textContent = (labels.peerRecording || 'Собеседник записывает разговор') +
        (fromName ? ' — ' + fromName : '');
    }
    updateControls();
    sendUiState(true);
  }

  function stopRecording() {
    try {
      if (mediaRecorder && mediaRecorder.state !== 'inactive') mediaRecorder.stop();
    } catch (e) { }
  }

  function startRecording() {
    if (recording) return;
    if (typeof MediaRecorder === 'undefined') {
      sendToApp({ type: 'recordError', message: 'unsupported' });
      return;
    }
    try {
      const tracks = [];
      if (remoteStream) tracks.push(...remoteStream.getVideoTracks());
      try {
        const AC = window.AudioContext || window.webkitAudioContext;
        if (AC) {
          recordingCtx = new AC();
          const dest = recordingCtx.createMediaStreamDestination();
          for (const st of [localStream, remoteStream].filter(Boolean)) {
            const at = st.getAudioTracks();
            if (at.length) recordingCtx.createMediaStreamSource(new MediaStream(at)).connect(dest);
          }
          const mixed = dest.stream.getAudioTracks();
          if (mixed.length) tracks.push(...mixed);
          else if (remoteStream) tracks.push(...remoteStream.getAudioTracks());
        } else if (remoteStream) {
          tracks.push(...remoteStream.getAudioTracks());
        }
      } catch (e) {
        if (remoteStream) tracks.push(...remoteStream.getAudioTracks());
        if (localStream) tracks.push(...localStream.getAudioTracks());
      }
      if (tracks.length === 0) {
        sendToApp({ type: 'recordError', message: 'empty' });
        return;
      }
      const hasVideo = tracks.some(t => t.kind === 'video');
      recordingStream = new MediaStream(tracks);
      let mime = hasVideo ? 'video/webm;codecs=vp8,opus' : 'audio/webm;codecs=opus';
      if (MediaRecorder.isTypeSupported && !MediaRecorder.isTypeSupported(mime)) {
        mime = hasVideo ? 'video/webm' : 'audio/webm';
      }
      if (MediaRecorder.isTypeSupported && !MediaRecorder.isTypeSupported(mime)) mime = '';
      const options = mime ? { mimeType: mime, audioBitsPerSecond: 64000, videoBitsPerSecond: 500000 } : {};
      const recorder = new MediaRecorder(recordingStream, options);
      mediaRecorder = recorder;
      recordingMime = recorder.mimeType || mime || 'audio/webm';
      let chunkIndex = 0;
      let chunkChain = Promise.resolve();
      recorder.ondataavailable = (event) => {
        if (!event.data || !event.data.size) return;
        const idx = chunkIndex++;
        chunkChain = chunkChain.then(() => new Promise((resolve) => {
          try {
            const reader = new FileReader();
            reader.onload = () => {
              try {
                const text = String(reader.result || '');
                const comma = text.indexOf(',');
                if (comma >= 0) sendToApp({ type: 'recordChunk', index: idx, data: text.slice(comma + 1) });
              } catch (e) { }
              resolve();
            };
            reader.onerror = () => resolve();
            reader.readAsDataURL(event.data);
          } catch (e) { resolve(); }
        }));
      };
      recorder.onstop = () => {
        const finish = async () => {
          try { await chunkChain; } catch (e) { }
          recording = false;
          try { recordingStream && recordingStream.getTracks().forEach(t => t.stop()); } catch (e) { }
          try { recordingCtx && recordingCtx.close(); } catch (e) { }
          recordingStream = null;
          recordingCtx = null;
          mediaRecorder = null;
          updateControls();
          sendToApp({ type: 'recordStopped', mime: recordingMime });
        };
        finish();
      };
      recording = true;
      recorder.start(1000);
      updateControls();
      sendToApp({ type: 'recordChanged', on: true, mime: recordingMime });
    } catch (e) {
      recording = false;
      try { recordingStream && recordingStream.getTracks().forEach(t => t.stop()); } catch (err) { }
      try { recordingCtx && recordingCtx.close(); } catch (err) { }
      recordingStream = null;
      recordingCtx = null;
      mediaRecorder = null;
      updateControls();
      sendToApp({ type: 'recordError', message: String(e && e.message || e) });
    }
  }

  function closeMedia() {
    stopRecording();
    stopTimer();
    stopSpeakingLoop();
    remoteStream = null;
    try {
      if (screenStream) screenStream.getTracks().forEach(t => t.stop());
    } catch (e) { }
    screenStream = null;
    screenActive = false;
    nativeScreenPending = false;
    nativeScreenTrack = null;
    nativeScreenCanvas = null;
    nativeScreenCtx = null;
    nativeScreenImage = null;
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
    if (!videoCall || camOff) {
      await startLocalVideo();
      return;
    }
    await stopLocalVideo();
  });

  $('flipBtn').addEventListener('click', async () => {
    if (!localStream || !videoCall || !pc || screenActive) return;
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

  $('screenBtn').addEventListener('click', async () => {
    if (screenActive || nativeScreenPending) await stopScreenShare();
    else await startScreenShare();
  });

  $('holdBtn').addEventListener('click', () => {
    applyHold(!holding);
  });

  $('recordBtn').addEventListener('click', () => {
    if (recording) stopRecording();
    else startRecording();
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

  document.addEventListener('pointerdown', () => {
    if (audioCtx && audioCtx.state === 'suspended') audioCtx.resume().catch(() => { });
  }, true);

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

    public const string GroupPage = """
<!DOCTYPE html>
<html lang="ru">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,viewport-fit=cover">
<title>SecureChat Group Call</title>
<style>
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; user-select: none; }
  html, body { margin: 0; width: 100%; height: 100%; overflow: hidden; color: #fff;
    font-family: -apple-system, "Segoe UI", Roboto, "Helvetica Neue", sans-serif;
    background: radial-gradient(circle at 50% 0%, #17212B 0%, #0E1621 52%, #070C13 100%); }
  #topbar { position: fixed; top: 0; left: 0; right: 0; z-index: 4; display: flex; align-items: center;
    gap: 10px; padding: calc(10px + env(safe-area-inset-top)) 14px 8px;
    background: linear-gradient(180deg, rgba(0,0,0,.55), rgba(0,0,0,0)); }
  #groupIcon { width: 38px; height: 38px; border-radius: 50%; background: linear-gradient(135deg,#4C9AFF,#2563EB);
    display: flex; align-items: center; justify-content: center; font-size: 20px; flex: 0 0 auto; }
  #title-box { min-width: 0; flex: 1 1 auto; }
  #name { font-size: 17px; font-weight: 650; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  #status { font-size: 12px; opacity: .82; margin-top: 1px; }
  #count { font-size: 12px; padding: 4px 9px; border-radius: 12px; background: rgba(0,0,0,.35);
    border: 1px solid rgba(255,255,255,.12); }
  #e2eeBadge { display: none; font-size: 10px; font-weight: 700; letter-spacing: .04em; padding: 4px 8px;
    border-radius: 10px; background: rgba(22,163,74,.28); color: #86EFAC;
    border: 1px solid rgba(134,239,172,.45); }
  #timer { font-size: 14px; font-weight: 600; font-variant-numeric: tabular-nums; display: none;
    padding: 5px 10px; border-radius: 14px; background: rgba(0,0,0,.32);
    border: 1px solid rgba(255,255,255,.14); }
  #grid { position: fixed; top: calc(64px + env(safe-area-inset-top)); left: 0; right: 0;
    bottom: calc(102px + env(safe-area-inset-bottom)); z-index: 2; padding: 8px; overflow-y: auto;
    display: grid; grid-template-columns: repeat(auto-fit, minmax(140px, 1fr)); grid-auto-rows: minmax(120px, 1fr);
    gap: 8px; align-content: center; }
  .tile { position: relative; min-height: 130px; border-radius: 16px; overflow: hidden;
    background: linear-gradient(145deg, #17263d, #0c1421); border: 1px solid rgba(255,255,255,.10);
    display: flex; align-items: center; justify-content: center;
    transition: border-color .14s ease, box-shadow .14s ease; }
  .tile.local { border-color: rgba(91,155,255,.45); }
  .tile.speaking, .tile.local.speaking { border-color: #22C55E;
    box-shadow: 0 0 0 2px rgba(34,197,94,.5), 0 0 24px rgba(34,197,94,.45); }
  .tile.speaking .tile-name { background: rgba(22,163,74,.88); }
  .tile video { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; background: #05080f; display: none; }
  .tile.screen video { object-fit: contain; background: #000; }
  .tile.poor { border-color: #F59E0B; box-shadow: 0 0 0 2px rgba(245,158,11,.35); }
  .tile-badge { position: absolute; top: 8px; left: 8px; z-index: 4; display: none; padding: 3px 8px;
    border-radius: 8px; background: rgba(37,99,235,.92); color: #fff; font-size: 11px; font-weight: 650; }
  .tile.screen .tile-badge { display: block; }
  #recordBtn.recording .circle { background: #DC2626; }
  #recordBanner { position: fixed; top: calc(68px + env(safe-area-inset-top)); left: 50%; transform: translateX(-50%);
    z-index: 8; display: none; align-items: center; justify-content: center; text-align: center; padding: 8px 14px;
    border-radius: 12px; background: rgba(220,38,38,.92); color: #fff; font-size: 13px; font-weight: 650;
    box-shadow: 0 8px 24px rgba(0,0,0,.45); max-width: calc(100vw - 32px); }
  body.native-ui #recordBanner { display: none !important; }
  .tile .avatar { width: 72px; height: 72px; border-radius: 50%; display: flex; align-items: center;
    justify-content: center; font-size: 30px; font-weight: 700; background: linear-gradient(135deg,#4C9AFF,#2563EB); }
  .tile .tile-name { position: absolute; left: 8px; bottom: 8px; max-width: calc(100% - 16px);
    padding: 3px 8px; border-radius: 9px; background: rgba(0,0,0,.52); font-size: 11px;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .tile .tile-state { position: absolute; right: 8px; bottom: 8px; font-size: 11px; opacity: .8; }
  #controls { position: fixed; left: 50%; bottom: calc(18px + env(safe-area-inset-bottom));
    transform: translateX(-50%); z-index: 6; display: flex; align-items: flex-start; justify-content: center;
    gap: 3px; padding: 7px 6px 6px; border-radius: 22px; background: rgba(23,33,43,.86);
    border: 1px solid rgba(255,255,255,.10); box-shadow: 0 14px 40px rgba(0,0,0,.5);
    backdrop-filter: blur(16px); max-width: calc(100vw - 8px); }
  .ctrl { display: flex; flex-direction: column; align-items: center; gap: 3px; border: 0; padding: 0;
    background: transparent; color: #fff; width: 40px; cursor: pointer; font-family: inherit; }
  .ctrl .circle { width: 38px; height: 38px; border-radius: 50%; display: flex; align-items: center;
    justify-content: center; background: rgba(255,255,255,.14); color: #fff; transition: background .15s ease; }
  .ctrl:active .circle { transform: scale(.94); }
  .ctrl .lbl { font-size: 9.5px; line-height: 1.1; opacity: .84; max-width: 44px; text-align: center;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .ctrl svg { width: 18px; height: 18px; fill: currentColor; display: block; }
  .ctrl.off .circle { background: #EF4444; }
  .ctrl.active .circle { background: #16A34A; }
  .ctrl.end .circle { background: #EF4444; }
  @media (min-width: 600px) {
    #controls { gap: 8px; padding: 10px 14px 9px; border-radius: 26px; }
    .ctrl { width: 56px; gap: 5px; }
    .ctrl .circle { width: 48px; height: 48px; }
    .ctrl .lbl { font-size: 10px; max-width: 62px; }
    .ctrl svg { width: 22px; height: 22px; }
    #grid { grid-template-columns: repeat(auto-fit, minmax(210px, 1fr)); gap: 10px; padding: 12px; }
  }
  #reactionPanel { position: fixed; left: 50%; bottom: calc(96px + env(safe-area-inset-bottom));
    transform: translateX(-50%); z-index: 7; display: none; gap: 6px; padding: 8px 10px; border-radius: 24px;
    background: rgba(23,33,43,.94); border: 1px solid rgba(255,255,255,.12);
    box-shadow: 0 12px 32px rgba(0,0,0,.5); backdrop-filter: blur(16px); }
  #reactionPanel.open { display: flex; }
  .react-btn { border: 0; background: transparent; font-size: 25px; padding: 4px 5px; cursor: pointer;
    border-radius: 50%; line-height: 1; }
  .react-btn:active { transform: scale(1.25); background: rgba(255,255,255,.12); }
  #reactionsLayer { position: fixed; inset: 0; pointer-events: none; z-index: 5; overflow: hidden; }
  .float-reaction { position: absolute; bottom: 140px; font-size: 38px;
    filter: drop-shadow(0 4px 8px rgba(0,0,0,.45)); animation: floatUp 2.6s ease-out forwards; }
  @keyframes floatUp {
    0% { opacity: 0; transform: translateY(24px) scale(.55); }
    14% { opacity: 1; transform: translateY(0) scale(1.15); }
    100% { opacity: 0; transform: translateY(-200px) scale(1.02); }
  }
  .ctrl.holding .circle { background: #F59E0B; }
  #holdBanner, #remoteHoldBanner, #waitingBanner { position: fixed; left: 50%;
    transform: translateX(-50%); z-index: 8; display: none; align-items: center;
    justify-content: center; text-align: center; padding: 10px 18px; border-radius: 16px;
    font-size: 14px; font-weight: 650; box-shadow: 0 8px 24px rgba(0,0,0,.45); max-width: calc(100vw - 32px); }
  #holdBanner { top: calc(68px + env(safe-area-inset-top)); background: rgba(245,158,11,.94); color: #111827; }
  #remoteHoldBanner { top: calc(114px + env(safe-area-inset-top)); background: rgba(37,99,235,.94); color: #fff; }
  #waitingBanner { top: calc(160px + env(safe-area-inset-top)); background: rgba(30,41,59,.96);
    border: 1px solid rgba(255,255,255,.18); color: #fff; flex-direction: column; gap: 6px; }
body.native-ui #topbar, body.native-ui #controls, body.native-ui #placeholder, body.native-ui #reactionPanel, body.native-ui #shade-top, body.native-ui #shade-bottom, body.native-ui #groupIcon, body.native-ui #holdBanner, body.native-ui #remoteHoldBanner, body.native-ui #waitingBanner { display: none !important; }
body.native-ui { background: #000 !important; }
</style>
</head>
<body>
<div id="topbar">
  <div id="groupIcon">👥</div>
  <div id="title-box">
    <div id="name"></div>
    <div id="status"></div>
  </div>
  <div id="count">👥 1</div>
  <div id="e2eeBadge">E2EE</div>
  <div id="timer">00:00</div>
</div>

<div id="grid"></div>
<div id="reactionsLayer"></div>
<div id="holdBanner"></div>
<div id="remoteHoldBanner"></div>
<div id="waitingBanner"></div>
<div id="recordBanner"></div>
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
  <button class="ctrl" id="screenBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M21 3H3c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h7v2H8v2h8v-2h-2v-2h7c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm0 14H3V5h18v12z"/></svg></span>
    <span class="lbl" id="screenBtn_lbl"></span>
  </button>
  <button class="ctrl" id="holdBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M6 5h4v14H6V5zm8 0h4v14h-4V5z"/></svg></span>
    <span class="lbl" id="holdBtn_lbl"></span>
  </button>
  <button class="ctrl" id="recordBtn" type="button">
    <span class="circle"><svg viewBox="0 0 24 24"><path d="M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm0 3a7 7 0 1 1 0 14 7 7 0 0 1 0-14z"/></svg></span>
    <span class="lbl" id="recordBtn_lbl"></span>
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

<script src="/livekit.js"></script>
<script>
(() => {
  const $ = (id) => document.getElementById(id);
  const peerMap = new Map();
  const pending = [];
  let config = null;
  let labels = {};
  let selfId = '';
  let selfName = '';
  let localStream = null;
  let localTile = null;
  let localVideo = null;
  let localAvatar = null;
  let videoCall = false;
  let muted = false;
  let camOff = false;
  let speakerOn = true;
  let speakerAvailable = false;
  let facing = 'user';
  let pipActive = false;
  let screenStream = null;
  let screenActive = false;
  let nativeUi = false;
  let nativeScreenShare = false;
  let nativeScreenPending = false;
  let nativeScreenCanvas = null;
  let nativeScreenCtx = null;
  let nativeScreenImage = null;
  let nativeScreenTrack = null;
  let lastUiState = '';
  const hasGetDisplayMedia = !!(navigator.mediaDevices && typeof navigator.mediaDevices.getDisplayMedia === 'function');
  function canScreenShareNow() { return hasGetDisplayMedia || nativeScreenShare; }
  let started = false;
  let connectedAt = 0;
  let timerHandle = null;
  let audioCtx = null;
  let localAudioSlot = null;
  let speechTimer = null;
  let localLevel = 0;
  let localSpeaking = false;
  let localLastLoud = 0;
  let speechBuf = null;
  const SPEAK_ON = 0.018;
  const SPEAK_OFF = 0.008;
  const SPEAK_HOLD_MS = 500;
  let holding = false;
  let savedTrackStates = null;
  const heldPeers = new Map();
  let waitingHint = '';
  let sfuMode = false;
  let sfuRoom = null;
  let sfuQuality = 'excellent';
  let groupRecording = false;
  let peerRecording = false;
  let groupMediaRecorder = null;
  let groupRecordStream = null;
  let groupRecordAudioCtx = null;
  let groupRecordCanvas = null;
  let groupRecordCanvasCtx = null;
  let groupRecordDrawTimer = null;
  let groupRecordMime = 'video/webm';
  let sfuCameraPublication = null;
  let sfuScreenPublication = null;
  let sfuWorker = null;
  let sfuE2eeActive = false;
  let linkRoom = false;

  function sendToApp(obj) {
    try {
      const text = JSON.stringify(obj);
      if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(text);
      else if (window.SecureChatCall && window.SecureChatCall.postMessage) window.SecureChatCall.postMessage(text);
    } catch (e) { }
  }

  function sendUiState(force) {
    if (!nativeUi) return;
    let anyRemoteSpeaking = false;
    for (const peer of peerMap.values()) {
      if (peer.speaking) { anyRemoteSpeaking = true; break; }
    }
    const state = {
      type: 'uiState',
      group: true,
      video: videoCall,
      muted: muted,
      camOff: camOff,
      speakerOn: speakerOn,
      speakerAvailable: speakerAvailable,
      screenActive: screenActive,
      screenPending: nativeScreenPending,
      screenShare: nativeScreenShare,
      screenShareAvailable: canScreenShareNow(),
      remoteHasVideo: true,
      pipActive: pipActive,
      connectedAt: connectedAt,
      localSpeaking: localSpeaking,
      remoteSpeaking: anyRemoteSpeaking,
      hold: holding,
      remoteHold: heldPeers.size > 0,
      recording: groupRecording,
      peerRecording: peerRecording,
      e2ee: sfuE2eeActive,
      connectionState: sfuMode ? (sfuRoom && sfuRoom.state === 'connected' ? 'connected' : (sfuRoom && sfuRoom.state === 'reconnecting' ? 'disconnected' : 'connecting')) : (peerMap.size ? (Array.from(peerMap.values()).some(p => p.pc && p.pc.connectionState === 'connected') ? 'connected' : 'connecting') : 'connecting'),
      participantCount: peerMap.size + 1
    };
    const signature = JSON.stringify(state);
    if (!force && signature === lastUiState) return;
    lastUiState = signature;
    sendToApp(state);
  }

  function sendGroupSignal(to, payload) {
    sendToApp(Object.assign({ type: 'groupSignal', to: to }, payload));
  }

  function setStatus(text) {
    $('status').textContent = waitingHint || text || '';
  }

  function updateCount() {
    $('count').textContent = '👥 ' + (peerMap.size + 1);
    sendUiState();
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
    setLabel('screenBtn', screenActive ? (labels.screenStop || 'Стоп') : (labels.screen || 'Экран'));
    setLabel('holdBtn', holding ? (labels.unhold || 'Снять удержание') : (labels.hold || 'Удержание'));
    setLabel('pipBtn', pipActive ? (labels.restore || 'Развернуть') : (labels.pip || 'В окно'));
    setLabel('endBtn', labels.endShort || 'Завершить');
    const e2eeBadge = $('e2eeBadge');
    if (e2eeBadge) e2eeBadge.textContent = labels.e2ee || 'E2EE';
    if (holding) $('holdBanner').textContent = labels.onHold || 'На удержании';
    if (heldPeers.size > 0) $('remoteHoldBanner').textContent = labels.peerOnHold || 'Собеседник на удержании';
    if (waitingHint) $('waitingBanner').textContent = waitingHint;
    updateControls();
  }

  function applyGroupRemoteMute() {
    const silent = holding || heldPeers.size > 0;
    for (const peer of peerMap.values()) {
      try { if (peer.audio) peer.audio.muted = silent; } catch (e) { }
      if (!silent && peer.audio) {
        try { const p = peer.audio.play(); if (p && p.catch) p.catch(() => { }); } catch (e) { }
      }
    }
  }

  function applyHold(on, silent) {
    if (holding === on) return;
    holding = !!on;
    if (holding) {
      savedTrackStates = [];
      for (const stream of [localStream, screenStream].filter(Boolean)) {
        for (const track of stream.getTracks()) {
          savedTrackStates.push({ track: track, enabled: track.enabled });
          try { track.enabled = false; } catch (e) { }
        }
      }
      stopSpeakingLoop();
      if (nativeUi && screenActive) {
        sendToApp({ type: 'screenShare', action: 'stop' });
      }
      screenActive = false;
      nativeScreenPending = false;
      if (sfuScreenPublication && sfuRoom) {
        try { sfuRoom.localParticipant.unpublishTrack(sfuScreenPublication.track, true); } catch (e) { }
        sfuScreenPublication = null;
      }
      $('holdBanner').textContent = labels.onHold || 'На удержании';
      $('holdBanner').style.display = 'flex';
    } else {
      if (savedTrackStates) {
        for (const item of savedTrackStates) {
          try { item.track.enabled = item.enabled; } catch (e) { }
        }
        savedTrackStates = null;
      }
      startSpeakingLoop();
      $('holdBanner').style.display = 'none';
    }
    applyGroupRemoteMute();
    updateControls();
    if (!silent) sendToApp({ type: 'holdChanged', on: holding });
  }

  function applyRemoteHold(on, fromId, fromName) {
    const key = fromId || fromName || 'peer';
    if (on) heldPeers.set(key, fromName || '');
    else heldPeers.delete(key);
    const banner = $('remoteHoldBanner');
    if (heldPeers.size > 0) {
      const names = Array.from(heldPeers.values()).filter(Boolean).join(', ');
      banner.textContent = (labels.peerOnHold || 'Собеседник на удержании') + (names ? ' · ' + names : '');
      banner.style.display = 'flex';
    } else {
      banner.style.display = 'none';
    }
    applyGroupRemoteMute();
    updateControls();
    sendUiState(true);
  }

  function updateControls() {
    $('muteBtn').classList.toggle('off', muted);
    $('muteBtn').title = muted ? (labels.unmute || 'Unmute') : (labels.mute || 'Mute');

    const speaker = $('speakerBtn');
    speaker.style.display = speakerAvailable ? '' : 'none';
    speaker.classList.toggle('active', speakerOn);
    speaker.title = labels.speaker || 'Speaker';

    const cam = $('camBtn');
    cam.style.display = screenActive ? 'none' : '';
    cam.classList.toggle('off', videoCall && camOff);
    setLabel('camBtn', videoCall ? (labels.camera || 'Камера') : (labels.video || 'Видео'));
    cam.title = videoCall ? (camOff ? (labels.cameraOn || 'Camera on') : (labels.cameraOff || 'Camera off'))
                          : (labels.video || 'Turn on video');

    const flip = $('flipBtn');
    flip.style.display = videoCall && !screenActive ? '' : 'none';
    flip.title = labels.flip || 'Flip camera';

    const screen = $('screenBtn');
    screen.style.display = canScreenShareNow() ? '' : 'none';
    screen.classList.toggle('active', screenActive);
    screen.title = screenActive ? (labels.screenStop || 'Stop share') : (labels.screen || 'Share screen');
    setLabel('screenBtn', screenActive ? (labels.screenStop || 'Стоп') : (labels.screen || 'Экран'));

    const record = $('recordBtn');
    if (record) {
      record.classList.toggle('recording', groupRecording);
      record.title = groupRecording ? (labels.recordStop || 'Остановить запись') : (labels.record || 'Запись');
      setLabel('recordBtn', groupRecording ? (labels.recordStop || 'Стоп') : (labels.record || 'Запись'));
    }
    const recordBanner = $('recordBanner');
    if (recordBanner) {
      if (groupRecording) { recordBanner.textContent = labels.recording || 'Идёт запись разговора'; recordBanner.style.display = 'flex'; }
      else if (peerRecording) { recordBanner.textContent = labels.peerRecording || 'Собеседник записывает разговор'; recordBanner.style.display = 'flex'; }
      else { recordBanner.style.display = 'none'; }
    }
    const hold = $('holdBtn');
    hold.classList.toggle('holding', holding);
    hold.title = holding ? (labels.unhold || 'Снять удержание') : (labels.hold || 'Удержание');
    setLabel('holdBtn', holding ? (labels.unhold || 'Снять удержание') : (labels.hold || 'Удержание'));

    const pip = $('pipBtn');
    pip.classList.toggle('active', pipActive);
    pip.title = pipActive ? (labels.restore || 'Restore') : (labels.pip || 'In window');
    setLabel('pipBtn', pipActive ? (labels.restore || 'Развернуть') : (labels.pip || 'В окно'));

    $('endBtn').title = labels.end || 'End';
    if (localTile && localVideo) {
      const showVideo = (videoCall && !camOff) || screenActive;
      localVideo.style.display = showVideo ? 'block' : 'none';
      localAvatar.style.display = showVideo ? 'none' : 'flex';
      localTile.classList.toggle('screen', screenActive);
      localVideo.style.transform = screenActive || facing === 'environment' ? 'none' : 'scaleX(-1)';
    }
    if (localTile) localTile.classList.toggle('speaking', localSpeaking && !muted);
    sendUiState();
  }

  function updateConnectionStatus() {
    const e2eeBadge = $('e2eeBadge');
    if (e2eeBadge) e2eeBadge.style.display = sfuE2eeActive ? 'inline-block' : 'none';
    if (sfuMode) {
      const connected = !!sfuRoom && sfuRoom.state === 'connected';
      if (connected && (sfuQuality === 'poor' || sfuQuality === 'lost')) {
        setStatus(labels.connectionPoor || 'Нестабильное соединение…');
      } else {
        setStatus(connected ? (labels.connected || 'Соединено') : (labels.connecting || 'Соединение...'));
      }
      if (connected) startTimer();
      sendUiState(true);
      return;
    }
    let anyConnected = false;
    for (const peer of peerMap.values()) {
      if (peer.pc && peer.pc.connectionState === 'connected') {
        anyConnected = true;
        break;
      }
    }
    if (anyConnected) {
      setStatus(labels.connected || 'Соединено');
      startTimer();
    } else if (peerMap.size > 0) {
      setStatus(labels.connecting || 'Соединение…');
    } else {
      setStatus(labels.connecting || 'Соединение…');
    }
    sendUiState();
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
    sendUiState(true);
  }

  function stopTimer() {
    if (timerHandle) {
      clearInterval(timerHandle);
      timerHandle = null;
    }
  }

  function tryPlay(element) {
    try {
      const p = element.play();
      if (p && p.catch) {
        p.catch(() => document.body.addEventListener('pointerdown', () => { element.play().catch(() => { }); }, { once: true }));
      }
    } catch (e) { }
  }

  function ensureAudioContext() {
    try {
      if (!audioCtx) {
        const Ctor = window.AudioContext || window.webkitAudioContext;
        if (!Ctor) return null;
        audioCtx = new Ctor();
      }
      if (audioCtx.state === 'suspended') audioCtx.resume().catch(() => { });
      return audioCtx;
    } catch (e) { return null; }
  }

  function makeAnalyser(stream) {
    const ctx = ensureAudioContext();
    if (!ctx || !stream || typeof stream.getAudioTracks !== 'function' ||
        stream.getAudioTracks().length === 0) {
      return null;
    }
    try {
      const source = ctx.createMediaStreamSource(stream);
      const analyser = ctx.createAnalyser();
      analyser.fftSize = 512;
      analyser.smoothingTimeConstant = 0.25;
      source.connect(analyser);
      return { source: source, analyser: analyser };
    } catch (e) { return null; }
  }

  function dropAudioSlot(slot) {
    if (!slot) return null;
    try { slot.source.disconnect(); } catch (e) { }
    try { slot.analyser.disconnect(); } catch (e) { }
    return null;
  }

  function readAnalyserLevel(slot) {
    if (!slot) return 0;
    const analyser = slot.analyser;
    if (!speechBuf || speechBuf.length !== analyser.fftSize) {
      speechBuf = new Uint8Array(analyser.fftSize);
    }
    analyser.getByteTimeDomainData(speechBuf);
    let sum = 0;
    for (let i = 0; i < speechBuf.length; i++) {
      const v = (speechBuf[i] - 128) / 128;
      sum += v * v;
    }
    return Math.sqrt(sum / speechBuf.length);
  }

  function attachLocalAnalyser() {
    localAudioSlot = dropAudioSlot(localAudioSlot);
    if (!localStream) return;
    localAudioSlot = makeAnalyser(localStream);
  }

  function attachPeerAnalyser(peer) {
    if (!peer) return;
    if (peer.analyserSlot && peer.analyserStream === peer.stream) return;
    peer.analyserSlot = dropAudioSlot(peer.analyserSlot);
    peer.analyserStream = null;
    if (!peer.stream || typeof peer.stream.getAudioTracks !== 'function' ||
        peer.stream.getAudioTracks().length === 0) {
      return;
    }
    const built = makeAnalyser(peer.stream);
    if (built) {
      peer.analyserSlot = built;
      peer.analyserStream = peer.stream;
    }
  }

  function updateGroupSpeaking() {
    const now = Date.now();
    if (localAudioSlot && !muted) {
      const raw = readAnalyserLevel(localAudioSlot);
      localLevel = localLevel * 0.65 + raw * 0.35;
      if (localLevel >= SPEAK_ON) localLastLoud = now;
      const next = localLevel >= SPEAK_ON ||
        (now - localLastLoud <= SPEAK_HOLD_MS && localLevel >= SPEAK_OFF);
      if (next !== localSpeaking) {
        localSpeaking = next;
        if (localTile) localTile.classList.toggle('speaking', localSpeaking);
      }
    } else if (localSpeaking) {
      localSpeaking = false;
      if (localTile) localTile.classList.remove('speaking');
    }
    for (const peer of peerMap.values()) {
      let raw = 0;
      if (peer.analyserSlot) raw = readAnalyserLevel(peer.analyserSlot);
      peer.level = (peer.level || 0) * 0.65 + raw * 0.35;
      if (peer.level >= SPEAK_ON) peer.lastLoud = now;
      const next = peer.level >= SPEAK_ON ||
        (now - (peer.lastLoud || 0) <= SPEAK_HOLD_MS && peer.level >= SPEAK_OFF);
      if (!!next !== !!peer.speaking) {
        peer.speaking = next;
        if (peer.tile) peer.tile.classList.toggle('speaking', peer.speaking);
      }
    }
    sendUiState();
  }

  function startSpeakingLoop() {
    ensureAudioContext();
    if (!speechTimer) speechTimer = setInterval(updateGroupSpeaking, 100);
  }

  function stopSpeakingLoop() {
    if (speechTimer) {
      clearInterval(speechTimer);
      speechTimer = null;
    }
    localAudioSlot = dropAudioSlot(localAudioSlot);
    localLevel = 0;
    localSpeaking = false;
    localLastLoud = 0;
    if (localTile) localTile.classList.remove('speaking');
    for (const peer of peerMap.values()) {
      peer.analyserSlot = dropAudioSlot(peer.analyserSlot);
      peer.analyserStream = null;
      peer.level = 0;
      peer.speaking = false;
      peer.lastLoud = 0;
      if (peer.tile) peer.tile.classList.remove('speaking');
    }
  }

  function createSfuPeer(id, name) {
    if (!id || id === selfId) return null;
    if (peerMap.has(id)) {
      const existing = peerMap.get(id);
      if (name) {
        existing.name = name;
        existing.nameEl.textContent = name;
        existing.avatarEl.textContent = name.slice(0, 1).toUpperCase();
      }
      return existing;
    }
    const tile = document.createElement('div');
    tile.className = 'tile';
    const video = document.createElement('video');
    video.autoplay = true;
    video.setAttribute('playsinline', '');
    video.setAttribute('webkit-playsinline', '');
    const avatar = document.createElement('div');
    avatar.className = 'avatar';
    avatar.textContent = (name || '?').slice(0, 1).toUpperCase();
    const nameEl = document.createElement('div');
    nameEl.className = 'tile-name';
    nameEl.textContent = name || '';
    tile.appendChild(video);
    tile.appendChild(avatar);
    tile.appendChild(nameEl);
    const badge = document.createElement('div');
    badge.className = 'tile-badge';
    badge.textContent = labels.screenSharing || 'Демонстрирует экран';
    tile.appendChild(badge);
    $('grid').appendChild(tile);
    const audio = document.createElement('audio');
    audio.autoplay = true;
    document.body.appendChild(audio);
    const peer = {
      id: id, name: name || '', pc: null, sfu: true, tile: tile, video: video, audio: audio, badge: badge,
      nameEl: nameEl, avatarEl: avatar, stream: new MediaStream(), hasVideo: false,
      connected: true, pendingIce: [], analyserSlot: null, analyserStream: null,
      level: 0, speaking: false, lastLoud: 0
    };
    peerMap.set(id, peer);
    updateCount();
    return peer;
  }

  function attachSfuTrack(peer, track, source) {
    if (!peer || !track) return;
    try {
      const mt = track.mediaStreamTrack || track;
      const kind = track.kind || mt.kind;
      const src = String(source || track.source || '');
      if (kind === 'video') {
        peer.hasVideo = true;
        peer.avatarEl.style.display = 'none';
        const isScreen = src.indexOf('screen') >= 0;
        peer.tile.classList.toggle('screen', isScreen);
        if (peer.badge) {
          peer.badge.textContent = labels.screenSharing || 'Демонстрирует экран';
          peer.badge.style.display = isScreen ? 'block' : 'none';
        }
        peer.video.srcObject = new MediaStream([mt]);
        peer.video.style.display = 'block';
        tryPlay(peer.video);
      } else if (kind === 'audio') {
        peer.stream.addTrack(mt);
        peer.audio.srcObject = peer.stream;
        tryPlay(peer.audio);
        attachPeerAnalyser(peer);
      }
    } catch (e) { }
  }

  async function startSfuScreenShare(screenTrack) {
    if (!sfuMode || !sfuRoom || !window.LivekitClient) return false;
    const LK = window.LivekitClient;
    if (sfuCameraPublication) {
      try { await sfuRoom.localParticipant.unpublishTrack(sfuCameraPublication.track, true); } catch (e) { }
      sfuCameraPublication = null;
    }
    try {
      sfuScreenPublication = await sfuRoom.localParticipant.publishTrack(screenTrack, {
        source: LK.Track.Source.ScreenShare
      });
      return true;
    } catch (e) {
      sendToApp({ type: 'error', message: String(e && e.message || e) });
      return false;
    }
  }

  async function stopSfuScreenShare() {
    if (!sfuMode || !sfuRoom) return;
    const LK = window.LivekitClient;
    if (sfuScreenPublication) {
      try { await sfuRoom.localParticipant.unpublishTrack(sfuScreenPublication.track, true); } catch (e) { }
      sfuScreenPublication = null;
    }
    const cameraTrack = localStream ? localStream.getVideoTracks()[0] : null;
    if (LK && cameraTrack && !camOff) {
      try {
        cameraTrack.enabled = true;
        sfuCameraPublication = await sfuRoom.localParticipant.publishTrack(cameraTrack, {
          source: LK.Track.Source.Camera
        });
      } catch (e) { sfuCameraPublication = null; }
    }
  }

  async function startSfu(msg) {
    const LK = window.LivekitClient;
    if (!LK) throw new Error('LiveKit SDK not loaded');
    const roomOptions = { adaptiveStream: false, dynacast: false };
    if (msg.e2eeKey) {
      if (!LK.ExternalE2EEKeyProvider || !LK.isE2EESupported || !LK.isE2EESupported()) {
        throw new Error('E2EE is not supported by this WebView');
      }
      const keyProvider = new LK.ExternalE2EEKeyProvider();
      await keyProvider.setKey(String(msg.e2eeKey));
      sfuWorker = new Worker('/e2ee-worker.js');
      roomOptions.e2ee = { keyProvider: keyProvider, worker: sfuWorker };
    } else if (msg.e2eeRequired !== false) {
      throw new Error('E2EE key is missing');
    }
    sfuMode = true;
    const room = new LK.Room(roomOptions);
    sfuRoom = room;
    try {
      room.on('encryptionError', (err) => {
        sendToApp({ type: 'e2eeWarning', message: String(err && err.message || err) });
      });
    } catch (e) { }
    room.on('trackSubscribed', (track, pub, participant) => {
      const id = participant.identity;
      const peer = createSfuPeer(id, participant.name || participant.metadata || id);
      attachSfuTrack(peer, track, pub && pub.source);
    });
    room.on('trackUnsubscribed', (track, pub, participant) => {
      const peer = peerMap.get(participant.identity);
      if (!peer) return;
      try {
        const mt = track.mediaStreamTrack || track;
        if ((track.kind || mt.kind) === 'video') {
          peer.hasVideo = false;
          peer.video.style.display = 'none';
          peer.video.srcObject = null;
          peer.avatarEl.style.display = 'flex';
          peer.tile.classList.remove('screen');
          if (peer.badge) peer.badge.style.display = 'none';
        }
      } catch (e) { }
    });
    room.on('trackUnpublished', (pub, participant) => {
      const peer = peerMap.get(participant.identity);
      if (!peer) return;
      try {
        if (pub && pub.kind === 'video') {
          peer.hasVideo = false;
          peer.video.style.display = 'none';
          peer.video.srcObject = null;
          peer.avatarEl.style.display = 'flex';
          peer.tile.classList.remove('screen');
          if (peer.badge) peer.badge.style.display = 'none';
        }
      } catch (e) { }
    });
    room.on('participantConnected', participant => {
      createSfuPeer(participant.identity, participant.name || participant.metadata || participant.identity);
    });
    room.on('participantDisconnected', participant => {
      removePeer(participant.identity);
      updateCount();
    });
    room.on('reconnecting', () => {
      setStatus(labels.reconnecting || 'Переподключение…');
      sendUiState(true);
    });
    room.on('reconnected', () => {
      updateConnectionStatus();
    });
    room.on('connectionQualityChanged', (quality, participant) => {
      const q = String(quality || '');
      if (participant && String(participant.identity) === String(selfId)) {
        sfuQuality = q;
        updateConnectionStatus();
        return;
      }
      if (participant) {
        const peer = peerMap.get(participant.identity);
        if (peer && peer.tile) peer.tile.classList.toggle('poor', q === 'poor' || q === 'lost');
      }
    });
    room.on('disconnected', () => {
      if (sfuRoom === room) {
        setStatus(labels.failed || labels.disconnected || 'Соединение потеряно.');
        stopTimer();
        sendUiState(true);
      }
    });
    await room.connect(msg.sfuUrl, msg.sfuToken);
    if (msg.e2eeKey) {
      await room.localParticipant.setE2EEEnabled(true);
      if (room.localParticipant.isE2EEEnabled === false) {
        throw new Error('E2EE is not enabled');
      }
      sfuE2eeActive = true;
      updateConnectionStatus();
    }
    for (const participant of room.remoteParticipants.values()) {
      const peer = createSfuPeer(participant.identity, participant.name || participant.metadata || participant.identity);
      for (const pub of participant.trackPublications.values()) {
        if (pub.track) attachSfuTrack(peer, pub.track, pub.source);
      }
    }
    for (const track of localStream.getTracks()) {
      try {
        const pub = await room.localParticipant.publishTrack(track, {
          source: track.kind === 'audio' ? LK.Track.Source.Microphone : LK.Track.Source.Camera
        });
        if (track.kind === 'video') sfuCameraPublication = pub;
      } catch (e) { }
    }
    if (muted) localStream.getAudioTracks().forEach(t => { t.enabled = false; });
    if (camOff) localStream.getVideoTracks().forEach(t => { t.enabled = false; });
    setStatus(labels.connected || 'Соединено');
    startTimer();
    updateConnectionStatus();
  }

  function makeLocalTile() {
    localTile = document.createElement('div');
    localTile.className = 'tile local';
    localVideo = document.createElement('video');
    localVideo.autoplay = true;
    localVideo.muted = true;
    localVideo.setAttribute('playsinline', '');
    localVideo.setAttribute('webkit-playsinline', '');
    localAvatar = document.createElement('div');
    localAvatar.className = 'avatar';
    localAvatar.textContent = (selfName || '?').slice(0, 1).toUpperCase();
    const nm = document.createElement('div');
    nm.className = 'tile-name';
    nm.textContent = selfName || 'Я';
    const localBadge = document.createElement('div');
    localBadge.className = 'tile-badge';
    localBadge.textContent = labels.screenSharing || 'Демонстрирует экран';
    localTile.appendChild(localVideo);
    localTile.appendChild(localAvatar);
    localTile.appendChild(nm);
    localTile.appendChild(localBadge);
    $('grid').appendChild(localTile);
    localVideo.srcObject = localStream;
    localVideo.style.display = videoCall ? 'block' : 'none';
    localAvatar.style.display = videoCall ? 'none' : 'flex';
  }

  function createPeer(member) {
    if (!member || !member.userId || member.userId === selfId) return null;
    if (peerMap.has(member.userId)) {
      const existing = peerMap.get(member.userId);
      if (member.username) {
        existing.name = member.username;
        existing.nameEl.textContent = member.username;
        existing.avatarEl.textContent = member.username.slice(0, 1).toUpperCase();
      }
      return existing;
    }

    const tile = document.createElement('div');
    tile.className = 'tile';
    const video = document.createElement('video');
    video.autoplay = true;
    video.setAttribute('playsinline', '');
    video.setAttribute('webkit-playsinline', '');
    const avatar = document.createElement('div');
    avatar.className = 'avatar';
    avatar.textContent = (member.username || '?').slice(0, 1).toUpperCase();
    const nameEl = document.createElement('div');
    nameEl.className = 'tile-name';
    nameEl.textContent = member.username || '';
    tile.appendChild(video);
    tile.appendChild(avatar);
    tile.appendChild(nameEl);
    $('grid').appendChild(tile);

    const audio = document.createElement('audio');
    audio.autoplay = true;
    document.body.appendChild(audio);

    const pc = new RTCPeerConnection({ iceServers: config.iceServers || [] });
    const peer = {
      id: member.userId,
      name: member.username || '',
      pc: pc,
      tile: tile,
      video: video,
      audio: audio,
      nameEl: nameEl,
      avatarEl: avatar,
      stream: new MediaStream(),
      hasVideo: false,
      connected: false,
      pendingIce: [],
      analyserSlot: null,
      analyserStream: null,
      level: 0,
      speaking: false,
      lastLoud: 0
    };
    peerMap.set(peer.id, peer);
    updateCount();

    if (localStream) {
      const activeScreenTrack = screenActive && screenStream ? screenStream.getVideoTracks()[0] : null;
      localStream.getTracks().forEach(t => {
        if (activeScreenTrack && t.kind === 'video') {
          pc.addTrack(activeScreenTrack, screenStream);
        } else {
          pc.addTrack(t, localStream);
        }
      });
    }

    pc.ontrack = (event) => {
      if (event.track && event.track.kind === 'video') {
        peer.hasVideo = true;
        avatar.style.display = 'none';
      }
      if (event.streams && event.streams[0]) {
        peer.stream = event.streams[0];
      } else if (event.track) {
        try { peer.stream.addTrack(event.track); } catch (e) { }
      }
      attachPeerAnalyser(peer);
      if (peer.hasVideo) {
        audio.srcObject = null;
        video.srcObject = peer.stream;
        video.style.display = 'block';
        tryPlay(video);
      } else {
        video.style.display = 'none';
        avatar.style.display = 'flex';
        audio.srcObject = peer.stream;
        tryPlay(audio);
      }
    };
    pc.onicecandidate = (event) => {
      if (event.candidate) {
        sendGroupSignal(peer.id, { kind: 'ice', candidate: event.candidate.toJSON() });
      }
    };
    pc.onconnectionstatechange = () => {
      peer.connected = pc.connectionState === 'connected';
      updateConnectionStatus();
      if (pc.connectionState === 'failed' || pc.connectionState === 'disconnected') {
        try {
          if (pc.restartIce) pc.restartIce();
          makeOffer(peer);
        } catch (e) { }
      }
    };

    if (selfId && selfId.localeCompare(peer.id) < 0) {
      setTimeout(() => makeOffer(peer), 30);
    }
    return peer;
  }

  async function makeOffer(peer) {
    if (!peer || !peer.pc || peer.pc.signalingState !== 'stable' || !started) return;
    try {
      const offer = await peer.pc.createOffer();
      await peer.pc.setLocalDescription(offer);
      sendGroupSignal(peer.id, {
        kind: 'offer',
        sdp: { type: peer.pc.localDescription.type, sdp: peer.pc.localDescription.sdp }
      });
    } catch (e) { }
  }

  async function flushIce(peer) {
    if (!peer || !peer.pc.remoteDescription) return;
    const queued = peer.pendingIce.splice(0, peer.pendingIce.length);
    for (const candidate of queued) {
      try { await peer.pc.addIceCandidate(candidate); } catch (e) { }
    }
  }

  function removePeer(id) {
    const peer = peerMap.get(id);
    if (!peer) return;
    peerMap.delete(id);
    peer.analyserSlot = dropAudioSlot(peer.analyserSlot);
    try { if (peer.pc) { peer.pc.ontrack = null; peer.pc.onicecandidate = null; peer.pc.onconnectionstatechange = null; peer.pc.close(); } } catch (e) { }
    try { peer.tile.remove(); } catch (e) { }
    try { peer.audio.remove(); } catch (e) { }
    updateCount();
    updateConnectionStatus();
  }

  async function startLocalVideo() {
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: facing }, audio: false });
      const track = stream.getVideoTracks()[0];
      localStream.addTrack(track);
      videoCall = true;
      camOff = false;
      if (localVideo) localVideo.srcObject = localStream;
      if (sfuMode && sfuRoom && window.LivekitClient) {
        if (!screenActive) {
          try {
            sfuCameraPublication = await sfuRoom.localParticipant.publishTrack(track, {
              source: window.LivekitClient.Track.Source.Camera
            });
          } catch (e) { sfuCameraPublication = null; }
        }
      } else {
        for (const peer of peerMap.values()) {
          if (!peer.pc) continue;
          const sender = peer.pc.getSenders().find(s => s.track === null || (s.track && s.track.kind === 'video'));
          if (sender) {
            await sender.replaceTrack(track);
          } else {
            peer.pc.addTrack(track, localStream);
            await makeOffer(peer);
          }
        }
      }
      updateControls();
    } catch (err) {
      camOff = false;
      updateControls();
      sendToApp({ type: 'error', message: String(err && err.message || err) });
    }
  }

  async function stopLocalVideo() {
    camOff = true;
    if (sfuMode && sfuRoom && sfuCameraPublication) {
      try { await sfuRoom.localParticipant.unpublishTrack(sfuCameraPublication.track, true); } catch (e) { }
      sfuCameraPublication = null;
    }
    const tracks = localStream ? localStream.getVideoTracks().slice() : [];
    for (const track of tracks) {
      try {
        localStream.removeTrack(track);
        track.stop();
      } catch (e) { }
    }
    if (!sfuMode) {
      for (const peer of peerMap.values()) {
        if (!peer.pc) continue;
        const sender = peer.pc.getSenders().find(s => s.track === null || (s.track && s.track.kind === 'video'));
        if (sender) {
          try { await sender.replaceTrack(null); } catch (e) { }
        }
      }
    }
    if (localVideo) localVideo.srcObject = localStream;
    updateControls();
  }

  async function startScreenShare() {
    if (screenActive || nativeScreenPending || !canScreenShareNow()) return;
    if (nativeScreenShare) {
      nativeScreenPending = true;
      updateControls();
      sendToApp({ type: 'screenShare', action: 'start' });
      return;
    }
    try {
      screenStream = await navigator.mediaDevices.getDisplayMedia({ video: true, audio: false });
      const screenTrack = screenStream.getVideoTracks()[0];
      screenTrack.addEventListener('ended', () => { stopScreenShare(); });
      videoCall = true;
      if (sfuMode) {
        const started = await startSfuScreenShare(screenTrack);
        if (!started) {
          try { screenStream.getTracks().forEach(t => t.stop()); } catch (e) { }
          screenStream = null;
          applyLabels();
          return;
        }
      } else {
        for (const peer of peerMap.values()) {
          const sender = peer.pc.getSenders().find(s => s.track && s.track.kind === 'video')
            || peer.pc.getSenders().find(s => s.track === null);
          if (sender) await sender.replaceTrack(screenTrack);
        }
      }
      screenActive = true;
      if (localVideo) {
        localVideo.srcObject = screenStream;
        localVideo.style.transform = 'none';
      }
      applyLabels();
    } catch (err) {
      screenStream = null;
      screenActive = false;
      applyLabels();
    }
  }

  async function beginNativeScreenShare(width, height) {
    if (!nativeScreenShare || screenActive) { sendToApp({ type: 'screenShareError' }); return; }
    try {
      const w = Math.max(160, Math.floor(width) || 720);
      const h = Math.max(120, Math.floor(height) || 720);
      nativeScreenCanvas = nativeScreenCanvas || document.createElement('canvas');
      nativeScreenCanvas.width = w;
      nativeScreenCanvas.height = h;
      nativeScreenCanvas.style.cssText = 'position:fixed;left:-10000px;top:0;width:1px;height:1px;opacity:0.01;pointer-events:none;';
      if (!nativeScreenCanvas.parentNode) document.body.appendChild(nativeScreenCanvas);
      nativeScreenCtx = nativeScreenCanvas.getContext('2d', { alpha: false });
      screenStream = nativeScreenCanvas.captureStream(0);
      const screenTrack = screenStream.getVideoTracks()[0];
      if (screenTrack.contentHint !== undefined) screenTrack.contentHint = 'detail';
      nativeScreenTrack = screenTrack;
      videoCall = true;
      if (sfuMode) {
        const started = await startSfuScreenShare(screenTrack);
        if (!started) {
          screenStream = null;
          nativeScreenTrack = null;
          throw new Error('SFU screen share failed');
        }
      } else {
        for (const peer of peerMap.values()) {
          const sender = peer.pc.getSenders().find(s => s.track && s.track.kind === 'video')
            || peer.pc.getSenders().find(s => s.track === null);
          if (sender) await sender.replaceTrack(screenTrack);
        }
      }
      screenActive = true;
      nativeScreenPending = false;
      if (localVideo) {
        localVideo.srcObject = screenStream;
        localVideo.style.transform = 'none';
      }
      updateControls();
      sendUiState(true);
    } catch (err) {
      screenActive = false;
      nativeScreenPending = false;
      nativeScreenCanvas = null;
      nativeScreenCtx = null;
      nativeScreenTrack = null;
      try { screenStream?.getTracks().forEach(t => t.stop()); } catch (e) { }
      screenStream = null;
      sendToApp({ type: 'screenShareError' });
      updateControls();
    }
  }

  window.__scNativeScreenFrame = function (b64, w, h) {
    if (!nativeScreenCanvas || !nativeScreenCtx || !nativeScreenTrack) {
      sendToApp({ type: 'screenFrameAck' });
      return;
    }
    if (nativeScreenCanvas.width !== w || nativeScreenCanvas.height !== h) {
      nativeScreenCanvas.width = w;
      nativeScreenCanvas.height = h;
    }
    const img = nativeScreenImage || (nativeScreenImage = new Image());
    img.onload = function () {
      try {
        nativeScreenCtx.drawImage(img, 0, 0, nativeScreenCanvas.width, nativeScreenCanvas.height);
        if (nativeScreenTrack.requestFrame) nativeScreenTrack.requestFrame();
      } catch (e) { }
      sendToApp({ type: 'screenFrameAck' });
    };
    img.onerror = function () { sendToApp({ type: 'screenFrameAck' }); };
    img.src = 'data:image/jpeg;base64,' + b64;
  };

  async function stopScreenShare(notifyNative) {
    if (!screenActive && !nativeScreenPending) return;
    const wasNative = nativeScreenShare;
    screenActive = false;
    nativeScreenPending = false;
    if (wasNative && notifyNative !== false) {
      sendToApp({ type: 'screenShare', action: 'stop' });
    }
    if (sfuMode) {
      await stopSfuScreenShare();
    }
    try { screenStream?.getTracks().forEach(t => t.stop()); } catch (e) { }
    screenStream = null;
    nativeScreenTrack = null;
    nativeScreenCanvas = null;
    nativeScreenCtx = null;
    nativeScreenImage = null;
    if (!sfuMode) {
      const cameraTrack = localStream ? localStream.getVideoTracks()[0] : null;
      for (const peer of peerMap.values()) {
        const sender = peer.pc.getSenders().find(s => s.track === null || (s.track && s.track.kind === 'video'));
        if (sender) await sender.replaceTrack(cameraTrack || null);
      }
    }
    if (localVideo) localVideo.srcObject = localStream;
    updateControls();
  }

  function showReaction(emoji) {
    if (!emoji) return;
    const layer = $('reactionsLayer');
    const span = document.createElement('span');
    span.className = 'float-reaction';
    span.textContent = emoji;
    span.style.left = (34 + Math.random() * 32) + '%';
    layer.appendChild(span);
    setTimeout(() => { try { span.remove(); } catch (e) { } }, 2700);
  }

  function cleanupGroupRecording() {
    if (groupRecordDrawTimer) { clearInterval(groupRecordDrawTimer); groupRecordDrawTimer = null; }
    try { groupRecordStream && groupRecordStream.getTracks().forEach(t => t.stop()); } catch (e) { }
    try { groupRecordAudioCtx && groupRecordAudioCtx.close(); } catch (e) { }
    groupRecordStream = null;
    groupRecordAudioCtx = null;
    groupRecordCanvas = null;
    groupRecordCanvasCtx = null;
    groupMediaRecorder = null;
  }

  function drawGroupRecordFrame() {
    const canvas = groupRecordCanvas;
    const ctx = groupRecordCanvasCtx;
    if (!canvas || !ctx) return;
    const w = canvas.width, h = canvas.height;
    ctx.fillStyle = '#0b1220';
    ctx.fillRect(0, 0, w, h);
    const items = [];
    if (localVideo && localVideo.style.display !== 'none') items.push({ video: localVideo, name: selfName || 'Я' });
    for (const peer of peerMap.values()) {
      if (peer.video && peer.hasVideo) items.push({ video: peer.video, name: peer.name || '' });
    }
    if (items.length === 0) {
      ctx.fillStyle = '#94a3b8';
      ctx.font = '16px sans-serif';
      ctx.textAlign = 'center';
      ctx.fillText(labels.recording || 'Запись', w / 2, h / 2);
      ctx.textAlign = 'left';
      return;
    }
    const cols = items.length === 1 ? 1 : Math.ceil(Math.sqrt(items.length));
    const rows = Math.ceil(items.length / cols);
    const cw = Math.floor(w / cols), ch = Math.floor(h / rows);
    items.slice(0, cols * rows).forEach((item, idx) => {
      const x = (idx % cols) * cw, y = Math.floor(idx / cols) * ch;
      try { if (item.video && item.video.readyState >= 2) ctx.drawImage(item.video, x, y, cw, ch); } catch (e) { }
      if (item.name) {
        ctx.fillStyle = 'rgba(0,0,0,.55)';
        ctx.fillRect(x, y + ch - 22, cw, 22);
        ctx.fillStyle = '#fff';
        ctx.font = '12px sans-serif';
        ctx.fillText(String(item.name).slice(0, 24), x + 6, y + ch - 7);
      }
    });
  }

  function stopGroupRecording() {
    if (!groupRecording) return;
    try { if (groupMediaRecorder && groupMediaRecorder.state !== 'inactive') groupMediaRecorder.stop(); } catch (e) { }
  }

  function startGroupRecording() {
    if (groupRecording) return;
    if (typeof MediaRecorder === 'undefined') {
      sendToApp({ type: 'recordError', message: 'unsupported' });
      return;
    }
    try {
      const canvas = document.createElement('canvas');
      canvas.width = 640;
      canvas.height = 360;
      groupRecordCanvas = canvas;
      groupRecordCanvasCtx = canvas.getContext('2d');
      drawGroupRecordFrame();
      groupRecordDrawTimer = setInterval(drawGroupRecordFrame, 200);
      const videoTrack = canvas.captureStream(5).getVideoTracks()[0];
      let audioTrack = null;
      const AC = window.AudioContext || window.webkitAudioContext;
      if (AC) {
        groupRecordAudioCtx = new AC();
        const dest = groupRecordAudioCtx.createMediaStreamDestination();
        for (const stream of [localStream, ...Array.from(peerMap.values()).map(p => p.stream)]) {
          if (!stream) continue;
          const audioTracks = stream.getAudioTracks();
          if (!audioTracks.length) continue;
          try { groupRecordAudioCtx.createMediaStreamSource(new MediaStream(audioTracks)).connect(dest); } catch (e) { }
        }
        audioTrack = dest.stream.getAudioTracks()[0];
      }
      const tracks = [videoTrack];
      if (audioTrack) tracks.push(audioTrack);
      const stream = new MediaStream(tracks);
      groupRecordStream = stream;
      let mime = 'video/webm;codecs=vp8,opus';
      if (MediaRecorder.isTypeSupported && !MediaRecorder.isTypeSupported(mime)) {
        mime = MediaRecorder.isTypeSupported('video/webm') ? 'video/webm' : '';
      }
      const recorder = new MediaRecorder(stream, mime ? { mimeType: mime, audioBitsPerSecond: 64000, videoBitsPerSecond: 400000 } : {});
      groupMediaRecorder = recorder;
      groupRecordMime = recorder.mimeType || mime || 'video/webm';
      let chunkIndex = 0;
      let chunkChain = Promise.resolve();
      recorder.ondataavailable = (event) => {
        if (!event.data || !event.data.size) return;
        const idx = chunkIndex++;
        chunkChain = chunkChain.then(() => new Promise((resolve) => {
          try {
            const reader = new FileReader();
            reader.onload = () => {
              try {
                const text = String(reader.result || '');
                const comma = text.indexOf(',');
                if (comma >= 0) sendToApp({ type: 'recordChunk', index: idx, data: text.slice(comma + 1) });
              } catch (e) { }
              resolve();
            };
            reader.onerror = () => resolve();
            reader.readAsDataURL(event.data);
          } catch (e) { resolve(); }
        }));
      };
      recorder.onstop = () => {
        const finish = async () => {
          try { await chunkChain; } catch (e) { }
          groupRecording = false;
          const mimeFinal = groupRecordMime;
          cleanupGroupRecording();
          updateControls();
          sendUiState(true);
          sendToApp({ type: 'recordStopped', mime: mimeFinal });
        };
        finish();
      };
      groupRecording = true;
      recorder.start(1000);
      updateControls();
      sendUiState(true);
      sendToApp({ type: 'recordChanged', on: true, mime: groupRecordMime });
    } catch (e) {
      groupRecording = false;
      cleanupGroupRecording();
      updateControls();
      sendUiState(true);
      sendToApp({ type: 'recordError', message: String(e && e.message || e) });
    }
  }

  function closeAllMedia() {
    if (groupRecording) {
      try { if (groupMediaRecorder && groupMediaRecorder.state !== 'inactive') groupMediaRecorder.stop(); } catch (e) { }
    }
    cleanupGroupRecording();
    groupRecording = false;
    if (sfuRoom) {
      try { sfuRoom.disconnect(); } catch (e) { }
      sfuRoom = null;
    }
    if (sfuWorker) {
      try { sfuWorker.terminate(); } catch (e) { }
      sfuWorker = null;
    }
    sfuE2eeActive = false;
    sfuCameraPublication = null;
    sfuScreenPublication = null;
    sfuMode = false;
    stopTimer();
    stopSpeakingLoop();
    nativeScreenPending = false;
    nativeScreenTrack = null;
    nativeScreenCanvas = null;
    nativeScreenCtx = null;
    nativeScreenImage = null;
    try { screenStream?.getTracks().forEach(t => t.stop()); } catch (e) { }
    for (const id of Array.from(peerMap.keys())) removePeer(id);
    try { localStream?.getTracks().forEach(t => t.stop()); } catch (e) { }
    localStream = null;
  }

  async function handleMessage(message) {
    let msg = message;
    if (typeof msg === 'string') {
      try { msg = JSON.parse(msg); } catch (e) { return; }
    }
    if (!msg || !msg.type) return;
    if (msg.type === 'ping') return;

    if (msg.type === 'initGroup') {
      config = msg;
      nativeUi = !!msg.nativeUi;
      nativeScreenShare = !!msg.nativeScreenShare;
      nativeScreenPending = false;
      linkRoom = !!msg.linkRoom;
      document.body.classList.toggle('native-ui', nativeUi);
      videoCall = !!msg.video;
      labels = msg.labels || {};
      selfId = msg.selfId || '';
      selfName = msg.selfName || '';
      speakerAvailable = !!msg.speakerAvailable;
      speakerOn = !!msg.speaker;
      facing = 'user';
      pipActive = false;
      screenActive = false;
      $('name').textContent = msg.groupTitle || '';
      $('timer').textContent = '00:00';
      $('timer').style.display = 'none';
      connectedAt = 0;
      applyLabels();
      setStatus(labels.connecting || '');
      try {
        localStream = await navigator.mediaDevices.getUserMedia({ audio: true, video: videoCall ? { facingMode: facing } : false });
        localStream.getAudioTracks().forEach(t => { t.enabled = !muted; });
        localStream.getVideoTracks().forEach(t => { t.enabled = !camOff; });
        makeLocalTile();
        attachLocalAnalyser();
        startSpeakingLoop();
        started = true;
        if (msg.linkRoom && (!msg.sfuToken || !msg.sfuUrl || !window.LivekitClient)) {
          sendToApp({ type: 'error', message: labels.e2eeFailed || 'E2EE call is unavailable' });
          return;
        }
        if (msg.sfuToken && msg.sfuUrl && window.LivekitClient) {
          try {
            await startSfu(msg);
          } catch (err) {
            try { if (sfuRoom) sfuRoom.disconnect(); } catch (e) { }
            sfuRoom = null;
            sfuMode = false;
            sfuE2eeActive = false;
            if (sfuWorker) { try { sfuWorker.terminate(); } catch (e) { } sfuWorker = null; }
            sendToApp({ type: 'sfuFallback', message: String(err && err.message || err) });
            if (msg.linkRoom) {
              sendToApp({ type: 'error', message: String(err && err.message || err) });
              return;
            }
            if (msg.members) {
              for (const member of msg.members) {
                if (member.userId !== selfId) createPeer(member);
              }
            }
          }
        } else if (msg.members) {
          for (const member of msg.members) {
            if (member.userId !== selfId) createPeer(member);
          }
        }
        updateConnectionStatus();
        const queued = pending.splice(0, pending.length);
        for (const item of queued) await handleMessage(item);
      } catch (err) {
        sendToApp({ type: 'error', message: String(err && err.message || err) });
      }
      return;
    }

    if (!config || !started) {
      pending.push(msg);
      return;
    }

    if (msg.type === 'command') {
      ensureAudioContext();
      const name = msg.name || '';
      const btnId = name === 'mute' ? 'muteBtn'
        : name === 'speaker' ? 'speakerBtn'
        : name === 'camera' ? 'camBtn'
        : name === 'flip' ? 'flipBtn'
        : name === 'screenShare' ? 'screenBtn'
        : name === 'hold' ? 'holdBtn'
        : name === 'record' ? 'recordBtn'
        : name === 'reaction' ? 'reactionBtn'
        : name === 'pip' ? 'pipBtn'
        : name === 'hangup' ? 'endBtn' : '';
      if (btnId) { const el = $(btnId); if (el) el.click(); }
      if (name === 'react' && msg.emoji) {
        const btn = document.querySelector('.react-btn[data-emoji="' + String(msg.emoji).replace(/"/g, '') + '"]');
        if (btn) btn.click();
      }
      return;
    }

    if (msg.type === 'screenShareReady') {
      await beginNativeScreenShare(msg.width, msg.height);
      return;
    }

    if (msg.type === 'screenShareError') {
      nativeScreenPending = false;
      updateControls();
      return;
    }

    if (msg.type === 'screenShareStopped') {
      await stopScreenShare(false);
      return;
    }

    if (msg.type === 'setHold') {
      applyHold(!!msg.on, true);
      return;
    }

    if (msg.type === 'hold') {
      applyRemoteHold(!!msg.on, msg.fromUserId, msg.fromUsername || '');
      return;
    }

    if (msg.type === 'groupRoster') {
      if (sfuMode) return;
      const members = msg.members || [];
      const valid = new Set(members.map(m => m.userId));
      for (const id of Array.from(peerMap.keys())) {
        if (!valid.has(id)) removePeer(id);
      }
      for (const member of members) {
        if (!member.userId || member.userId === selfId) continue;
        createPeer(member);
      }
      updateCount();
      return;
    }

    if (msg.type === 'groupOffer') {
      if (sfuMode) return;
      const from = msg.fromUserId;
      let peer = peerMap.get(from) || createPeer({ userId: from, username: msg.fromUsername || from });
      if (!peer || !msg.sdp) return;
      try {
        await peer.pc.setRemoteDescription(msg.sdp);
        await flushIce(peer);
        const answer = await peer.pc.createAnswer();
        await peer.pc.setLocalDescription(answer);
        sendGroupSignal(from, {
          kind: 'answer',
          sdp: { type: peer.pc.localDescription.type, sdp: peer.pc.localDescription.sdp }
        });
      } catch (err) {
        sendToApp({ type: 'error', message: String(err && err.message || err) });
      }
      return;
    }

    if (msg.type === 'groupAnswer') {
      if (sfuMode) return;
      const peer = peerMap.get(msg.fromUserId);
      if (!peer || !msg.sdp) return;
      try {
        if (peer.pc.signalingState === 'have-local-offer') {
          await peer.pc.setRemoteDescription(msg.sdp);
          await flushIce(peer);
        }
      } catch (err) { }
      return;
    }

    if (msg.type === 'groupIce') {
      if (sfuMode) return;
      const peer = peerMap.get(msg.fromUserId);
      if (!peer || !msg.candidate) return;
      if (peer.pc.remoteDescription) {
        try { await peer.pc.addIceCandidate(msg.candidate); } catch (e) { }
      } else {
        peer.pendingIce.push(msg.candidate);
      }
      return;
    }

    if (msg.type === 'groupLeave') {
      removePeer(msg.fromUserId);
      return;
    }

    if (msg.type === 'record') {
      peerRecording = !!msg.on;
      updateControls();
      sendUiState(true);
      return;
    }

    if (msg.type === 'reaction') {
      showReaction(msg.emoji);
      return;
    }

    if (msg.type === 'pipState') {
      pipActive = !!msg.active;
      applyLabels();
      return;
    }

    if (msg.type === 'hangup') {
      closeAllMedia();
      return;
    }

    if (msg.type === 'labels') {
      labels = msg.labels || labels;
      applyLabels();
    }
  }

  window.addEventListener('online', () => {
    if (sfuMode) {
      setStatus(labels.reconnecting || 'Переподключение…');
      sendUiState(true);
      return;
    }
    for (const peer of peerMap.values()) {
      if (peer.pc && peer.pc.connectionState !== 'connected') {
        try {
          if (peer.pc.restartIce) peer.pc.restartIce();
          makeOffer(peer);
        } catch (e) { }
      }
    }
  });
  window.addEventListener('offline', () => {
    setStatus(labels.reconnecting || 'Переподключение…');
    sendUiState(true);
  });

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
    if (!videoCall || camOff) {
      await startLocalVideo();
      return;
    }
    await stopLocalVideo();
  });

  $('flipBtn').addEventListener('click', async () => {
    if (!localStream || !videoCall || screenActive) return;
    const next = facing === 'user' ? 'environment' : 'user';
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: next }, audio: false });
      const newTrack = stream.getVideoTracks()[0];
      const oldTrack = localStream.getVideoTracks()[0];
      localStream.removeTrack(oldTrack);
      if (oldTrack) oldTrack.stop();
      localStream.addTrack(newTrack);
      newTrack.enabled = !camOff;
      if (sfuMode && sfuRoom && window.LivekitClient) {
        if (sfuCameraPublication) {
          try { await sfuRoom.localParticipant.unpublishTrack(sfuCameraPublication.track, true); } catch (e) { }
          sfuCameraPublication = null;
        }
        if (!screenActive && !camOff) {
          try {
            sfuCameraPublication = await sfuRoom.localParticipant.publishTrack(newTrack, {
              source: window.LivekitClient.Track.Source.Camera
            });
          } catch (e) { sfuCameraPublication = null; }
        }
      } else {
        for (const peer of peerMap.values()) {
          if (!peer.pc) continue;
          const sender = peer.pc.getSenders().find(s => s.track && s.track.kind === 'video')
            || peer.pc.getSenders().find(s => s.track === null);
          if (sender) await sender.replaceTrack(newTrack);
        }
      }
      facing = next;
      if (localVideo) {
        localVideo.srcObject = localStream;
        localVideo.style.transform = facing === 'environment' ? 'none' : 'scaleX(-1)';
      }
    } catch (e) { }
  });

  $('screenBtn').addEventListener('click', async () => {
    if (screenActive || nativeScreenPending) await stopScreenShare();
    else await startScreenShare();
  });

  $('holdBtn').addEventListener('click', () => {
    applyHold(!holding);
  });

  $('recordBtn').addEventListener('click', () => {
    if (groupRecording) stopGroupRecording();
    else startGroupRecording();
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
    closeAllMedia();
    sendToApp({ type: 'hangup' });
  });

  document.addEventListener('pointerdown', () => {
    if (audioCtx && audioCtx.state === 'suspended') audioCtx.resume().catch(() => { });
  }, true);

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
