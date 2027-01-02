import * as SC from './crypto.js';
import { renderQrToCanvas } from './qrcode.js';

const $ = (id) => document.getElementById(id);

/// <summary>Разрешает только локальные blob:-адреса и безопасные data:-медиа.</summary>
function safeMediaUrl(raw) {
  const value = String(raw || '').trim();
  if (!value) return '';
  if (value.startsWith('blob:')) {
    try {
      const url = new URL(value);
      return url.origin === window.location.origin && url.protocol === 'blob:' ? value : '';
    } catch { return ''; }
  }
  if (/^data:(?:image|video|audio)\/[A-Za-z0-9.+-]+(?:;charset=[A-Za-z0-9-]+)?(?:;base64)?,[A-Za-z0-9+/=%;,.+\-_]+$/i.test(value)) {
    return value;
  }
  if (/^data:application\/octet-stream;base64,[A-Za-z0-9+/=]+$/i.test(value)) {
    return value;
  }
  return '';
}

function safeHttpUrl(raw) {
  const value = String(raw || '').trim();
  if (!value || /[\u0000-\u001F\u007F]/.test(value)) return '';
  try {
    const url = new URL(value);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.href : '';
  } catch { return ''; }
}

function safeCssImageUrl(raw) {
  const value = safeMediaUrl(raw);
  return value ? `url("${value}")` : '';
}

function safeMessageSelector(id) {
  const value = String(id || '');
  return /^[A-Za-z0-9_-]{1,128}$/.test(value) ? `[data-message-id="${value}"]` : '';
}

const SERVER_ORIGIN = window.location.origin;
const APP_VERSION = 'web-3.20.111';

// Никогда не храним пароль в адресной строке/истории браузера.
try {
  const cleanUrl = new URL(window.location.href);
  let stripped = false;
  for (const name of ['password', 'pass', 'pwd', 'authSecret', 'auth_secret', 'password2']) {
    if (cleanUrl.searchParams.has(name)) {
      cleanUrl.searchParams.delete(name);
      stripped = true;
    }
  }
  if (stripped) {
    window.history.replaceState({}, '', cleanUrl.pathname + (cleanUrl.search || '') + cleanUrl.hash);
  }
} catch { /* ignore */ }
const SETTINGS_KEY = 'scweb.settings';
const SELF_CHAT_USERNAME = 'Избранное';
const FIXED_FOLDERS = [
  { id: 'all', label: 'Все' },
  { id: 'unread', label: 'Непрочитанные' },
  { id: 'muted', label: 'Без звука' },
  { id: 'archive', label: 'Архив' },
];
const DEFAULT_SETTINGS = {
  theme: 'dark',
  accent: 'blue',
  wallpaper: 'default',
  fontSize: 14,
  density: 'cozy',
  reduceMotion: false,
  enterToSend: true,
  autoLoadMedia: true,
  autoLoadMode: 'all',
  draftsInList: true,
  sendReadReceipts: true,
  sendTyping: true,
  notify: true,
  sound: true,
  hidePresence: false,
  hideNotificationPreview: false,
  blurOnBlur: false,
  autoLogoutMinutes: 0,
  clearCacheOnLogout: false,
};

const state = {
  token: null,
  user: null,
  identity: null,
  password: null,
  hub: null,
  incomingReady: null,
  resolveIncomingReady: null,
  incomingQueue: Promise.resolve(),
  profiles: new Map(),
  conversations: new Map(),
  activeKey: null,
  cacheKey: null,
  cacheSaltKey: null,
  cacheDataKey: null,
  saveTimer: null,
  typingTimer: null,
  typingHideTimer: null,
  historySyncTimer: null,
  syncingHistory: false,
  syncAgain: false,
  syncEventsTimer: null,
  syncPollTimer: null,
  syncingEvents: false,
  syncEventsAgain: false,
  mediaUrls: new Map(),
  mediaLoading: new Set(),
  mediaFailed: new Set(),
  autoLoadTimer: null,
  replyTo: null,
  editing: null,
  mini: null,
  miniElement: null,
  video: null,
  videoElement: null,
  detachedPopup: null,
  videoOpening: null,
  recorder: null,
  recordStream: null,
  recordChunks: [],
  recordStartedAt: 0,
  recordTimer: null,
  recordMime: '',
  recordSendAfterStop: false,
  busy: false,
  settings: loadSettings(),
  settingsTab: 'profile',
  settingsAvatarDraft: undefined,
  settingsCoverDraft: undefined,
  viewOnceNext: false,
  viewOnceOpening: null,
  circleStream: null,
  circleRecorder: null,
  circleChunks: [],
  circleStartedAt: 0,
  circleTimer: null,
  circleMime: '',
  circleSendAfterStop: false,
  circleDurationMs: 0,
  circleBusy: false,
  scheduledPrivateMessages: [],
  scheduleMessageDraft: '',
  flushingScheduledPrivate: false,
  customPacks: [],
  packUrls: new Map(),
  drafts: {},
  searchQuery: '',
  searchMatches: [],
  searchIndex: 0,
  forwarding: null,
  pollPicks: new Map(),
  emojiPanelOpen: false,
  emojiTab: 'emoji',
  emojiCategory: 0,
  pollOptionRows: [],
  audioCtx: null,
  folderFilter: 'all',
  folders: [],
  folderEditing: null,
  archiveVersion: 0,
  archivePending: false,
  archiveUploadTimer: null,
  archiveUploading: false,
  archiveUploadAgain: false,
  spaces: new Map(),
  spaceKeys: new Map(),
  spaceMessages: new Map(),
  spaceUnread: new Map(),
  spaceMessagesLoading: new Set(),
  spaceLoadSeq: new Map(),
  activeSpaceId: null,
  activeTopicId: null,
  stories: [],
  storyViewer: null,
  storyTimer: null,
  storyComposeImage: null,
  storyComposeVideo: '',
  storyComposeVideoContentType: '',
  storyVideoUrl: null,
  storyExcluded: [],
  storyExcludedDraft: [],
  storyInteractions: [],
  storyHighlights: [],
  storyPaused: false,
  aiSessions: [],
  aiActiveId: '',
  aiBusy: false,
  aiAbort: null,
  aiStream: null,
  aiSearch: '',
  aiSettings: {
    provider: 'ollama',
    baseUrl: 'http://localhost:11434/v1',
    apiKey: '',
    model: 'llama3.2',
    style: 'default',
  },
  storyPollTimer: null,
  autoLogoutTimer: null,
  outbox: [],
  flushingOutbox: false,
  selectionMode: false,
  selectedIds: new Set(),
  focusMessageId: null,
  focusSpaceMessageId: null,
  blocked: new Set(),
  hiddenUnlocked: false,
  pinResolver: null,
  contactMetaTimer: null,
  contactMetaSyncTimer: null,
  spaceTopics: new Map(),
  spaceTopicsOpen: false,
  spaceMembers: new Map(),
  spaceManageSpaceId: null,
  spaceEditing: null,
  spaceReply: null,
  scheduledSpacePosts: [],
  spaceScheduledTimer: null,
  spaceScheduledDraft: '',
  qr: null,
  pendingInviteToken: null,
  recoveryCode: '',
  pendingRecoveryCode: '',
  preLoginRecoveryCode: null,
  pendingIdentity: null,
  dossier: { tab: 'profile', filter: 'all', query: '', grid: false, open: false, photoQueueRunning: false, conversationKey: '' },
  dossierRefreshTimer: null,
  spaceComments: { spaceId: null, postId: null, replyTo: null, sending: false },
  spaceMention: { open: false, items: [], index: 0, start: 0, end: 0 },
  spaceSeenViewers: new Set(),
  callLogs: [],
  call: {
    active: null,
    incoming: null,
    pc: null,
    localStream: null,
    remoteStream: null,
    muted: false,
    camOff: false,
    iceQueue: [],
    inviteTimer: null,
    acceptRetryTimer: null,
    timer: null,
    ringTimer: null,
    audioCtx: null,
    minimized: false,
    offerReceived: false,
    started: false,
    isGroup: false,
    isLink: false,
    e2eeKey: '',
    groupTitle: '',
    spaceId: '',
    topicId: null,
    invitees: [],
    roster: new Map(),
    keyEnvelopes: new Map(),
    sfuRoom: null,
    sfuWorker: null,
    sfuE2eeActive: false,
    screenTrack: null,
    screenPublication: null,
    screenSharing: false,
    tiles: new Map(),
    linkDialogData: null,
    chatMessages: [],
    chatUnread: 0,
    chatSending: false,
  },
  pendingCallLink: null,
  githubStars: { count: null, loadedAt: 0 },
};

function loadSettings() {
  try {
    const raw = JSON.parse(localStorage.getItem(SETTINGS_KEY) || '{}');
    const merged = Object.assign({}, DEFAULT_SETTINGS, raw && typeof raw === 'object' ? raw : {});
    if (!raw || raw.autoLoadMode === undefined) {
      merged.autoLoadMode = raw && raw.autoLoadMedia === false ? 'off' : 'all';
    }
    merged.autoLoadMedia = merged.autoLoadMode !== 'off';
    return merged;
  } catch {
    return Object.assign({}, DEFAULT_SETTINGS);
  }
}

function applySettings() {
  const s = state.settings;
  let theme = s.theme;
  if (theme === 'system') {
    try { theme = window.matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark'; }
    catch { theme = 'dark'; }
  }
  document.documentElement.dataset.theme = theme === 'light' ? 'light' : 'dark';
  document.documentElement.dataset.density = s.density === 'compact' ? 'compact' : 'cozy';
  const accents = ['blue', 'violet', 'emerald', 'amber', 'rose', 'cyan'];
  document.documentElement.dataset.accent = accents.includes(s.accent) ? s.accent : 'blue';
  const wallpapers = ['default', 'graphite', 'ocean', 'forest', 'sunset', 'none'];
  document.documentElement.dataset.wallpaper = wallpapers.includes(s.wallpaper) ? s.wallpaper : 'default';
  document.documentElement.dataset.reduceMotion = s.reduceMotion ? 'true' : 'false';
  const fontSize = Math.min(20, Math.max(12, Number(s.fontSize) || 14));
  document.documentElement.style.setProperty('--msg-font-size', fontSize + 'px');
}

function saveSettings() {
  try { localStorage.setItem(SETTINGS_KEY, JSON.stringify(state.settings)); } catch { /* ignore */ }
  applySettings();
}

function updateSetting(key, value) {
  state.settings[key] = value;
  saveSettings();
}

function makeElement(tag, className, text) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  if (text !== undefined && text !== null) el.textContent = text;
  return el;
}

function formatDateTime(ts) {
  const n = Number(ts) || 0;
  if (!n) return '—';
  try { return new Date(n).toLocaleString('ru-RU', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }); }
  catch { return '—'; }
}

async function applyPresenceSetting() {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  try { await state.hub.invoke('SetPresenceHidden', !!state.settings.hidePresence); } catch { /* ignore */ }
}

function applyPrivacyBlur() {
  const active = !!(state.token && state.settings.blurOnBlur && (document.hidden || !document.hasFocus()));
  document.body.classList.toggle('privacy-blurred', active);
}

function resetAutoLogoutTimer() {
  if (state.autoLogoutTimer) {
    clearTimeout(state.autoLogoutTimer);
    state.autoLogoutTimer = null;
  }
  const minutes = Number(state.settings.autoLogoutMinutes) || 0;
  if (!state.token || minutes <= 0) return;
  state.autoLogoutTimer = setTimeout(async () => {
    state.autoLogoutTimer = null;
    if (!state.token) return;
    await handleLogout();
    showAuthError('Сессия завершена из-за бездействия. Войдите снова.');
  }, minutes * 60 * 1000);
}

function markUserActivity() {
  if (!state.token) return;
  resetAutoLogoutTimer();
}

async function backupIdentityNow() {
  if (!state.identity || !state.user || !state.password) {
    throw new Error('Ключи недоступны. Войдите заново.');
  }
  const backup = await SC.encryptIdentityBackup(state.identity, state.user.username, state.password);
  const fingerprint = await SC.fingerprintFromPublicKey(state.identity.signingPublicKey);
  await api('/api/users/me/identity', {
    method: 'PUT',
    rawBody: new TextEncoder().encode(backup),
    contentType: 'application/octet-stream',
    headers: { 'X-Identity-Fingerprint': fingerprint },
  });
}

function keyOf(username) {
  return String(username || '').trim().toLowerCase();
}

function displayName(profile) {
  if (!profile) return '';
  return (profile.nickname || '').trim() || profile.username || '';
}

function canEditDirectMessage(msg) {
  if (!msg || !msg.outgoing || msg.isOnce) return false;
  if (msg.kind === 'text' && !msg.media) return true;
  if (msg.media && msg.media.id && !msg.albumId) {
    const kind = String(msg.kind || '');
    return kind === 'image' || kind === 'video' || kind === 'file' || kind === 'videocircle';
  }
  return false;
}

function canEditSpaceMessage(msg) {
  if (!msg || !msg.isMine || msg.decryptError) return false;
  if (msg.commentToMessageId) return false;
  const kind = String(msg.kind || 'text');
  if (kind === 'poll' || kind === 'pollvote') return false;
  if (msg.media && msg.media.id) return kind !== 'voice';
  return kind === 'text';
}

function viewOncePayloadFields() {
  return state.viewOnceNext ? { isOnce: true } : {};
}

function syncViewOnceButton() {
  const button = $('viewOnceBtn');
  if (!button) return;
  button.classList.toggle('active', !!state.viewOnceNext);
  button.setAttribute('aria-pressed', state.viewOnceNext ? 'true' : 'false');
  button.title = state.viewOnceNext
    ? 'Одноразовое сообщение включено — нажмите, чтобы отключить'
    : 'Одноразовое сообщение';
  button.setAttribute('aria-label', button.title);
}

function resetViewOnce() {
  state.viewOnceNext = false;
  syncViewOnceButton();
}

function toggleViewOnce() {
  if (state.activeSpaceId) return;
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || isSelfConversation(conv) || state.blocked.has(conv.key)) {
    showToast('Одноразовые сообщения доступны в личном чате.', 'error', 2200);
    return;
  }
  state.viewOnceNext = !state.viewOnceNext;
  syncViewOnceButton();
  try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
}

async function openViewOnceMessage(conv, msg) {
  if (!conv || !msg || !msg.isOnce || msg.outgoing) return;
  if (state.viewOnceOpening === msg.id) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  state.viewOnceOpening = msg.id;
  let finish = null;
  try {
    let url = null;
    if (msg.media && msg.media.id) {
      url = state.mediaUrls.get(msg.media.id) || await ensureMediaLoaded(msg);
      if (!url) throw new Error('Не удалось загрузить вложение.');
    }
    document.querySelectorAll('.view-once-overlay').forEach((node) => node.remove());
    const overlay = makeElement('div', 'view-once-overlay');
    overlay.setAttribute('role', 'dialog');
    overlay.setAttribute('aria-modal', 'true');
    overlay.setAttribute('aria-label', 'Одноразовое сообщение');
    const dialog = makeElement('div', 'view-once-dialog');
    const head = makeElement('div', 'view-once-dialog-head');
    head.appendChild(makeElement('div', 'view-once-dialog-title', '🔥 Одноразовое сообщение'));
    const closeButton = makeElement('button', 'icon-btn', '✕');
    closeButton.type = 'button';
    closeButton.title = 'Закрыть и удалить';
    closeButton.setAttribute('aria-label', 'Закрыть и удалить');
    head.appendChild(closeButton);
    dialog.appendChild(head);
    const body = makeElement('div', 'view-once-dialog-body');
    if (msg.media && msg.media.id) {
      const contentType = String(msg.media.contentType || '').toLowerCase();
      const kind = String(msg.kind || '');
      if (contentType.startsWith('image/') || kind === 'image') {
        const img = document.createElement('img');
        img.src = safeMediaUrl(url);
        img.alt = msg.media.fileName || 'Фото';
        body.appendChild(img);
      } else if (contentType.startsWith('video/') || kind === 'video' || kind === 'videocircle') {
        const video = document.createElement('video');
        video.src = safeMediaUrl(url);
        video.controls = true;
        video.autoplay = true;
        video.playsInline = true;
        video.preload = 'auto';
        body.appendChild(video);
      } else if (contentType.startsWith('audio/') || kind === 'voice') {
        const audio = document.createElement('audio');
        audio.src = safeMediaUrl(url);
        audio.controls = true;
        audio.autoplay = true;
        body.appendChild(audio);
        body.appendChild(makeElement('div', 'view-once-dialog-file', msg.media.fileName || 'Голосовое сообщение'));
      } else {
        body.appendChild(makeElement('div', 'view-once-dialog-file',
          (msg.media.fileName || 'Файл') + (msg.media.size ? ' · ' + formatBytes(msg.media.size) : '')));
        const download = document.createElement('a');
        download.href = safeMediaUrl(url);
        download.download = msg.media.fileName || 'file';
        download.className = 'ghost-btn';
        download.textContent = 'Скачать один раз';
        body.appendChild(download);
      }
    } else {
      const text = makeElement('div', 'view-once-dialog-text', msg.rawText || msg.text || '');
      body.appendChild(text);
    }
    dialog.appendChild(body);
    const foot = makeElement('div', 'view-once-dialog-foot');
    foot.appendChild(makeElement('span', 'settings-hint', 'После закрытия сообщение будет удалено у обоих участников.'));
    const doneButton = makeElement('button', 'primary-btn', 'Закрыть');
    doneButton.type = 'button';
    foot.appendChild(doneButton);
    dialog.appendChild(foot);
    overlay.appendChild(dialog);
    document.body.appendChild(overlay);

    let closing = false;
    finish = async () => {
      if (closing) return;
      closing = true;
      try {
        dialog.querySelectorAll('video, audio').forEach((mediaEl) => { try { mediaEl.pause(); } catch { /* ignore */ } });
        overlay.remove();
        const mediaId = msg.media && msg.media.id ? msg.media.id : null;
        const ok = await state.hub.invoke('ConsumeViewOnceWithMedia', msg.id, mediaId);
        if (!ok) throw new Error('Сервер не подтвердил удаление одноразового сообщения.');
        handleMessageDeleted(msg.id);
        if (mediaId && state.mediaUrls.has(mediaId)) {
          const storedUrl = state.mediaUrls.get(mediaId);
          state.mediaUrls.delete(mediaId);
          try { URL.revokeObjectURL(storedUrl); } catch { /* ignore */ }
        }
        showToast('Одноразовое сообщение удалено', 'ok', 1600);
      } catch (err) {
        showToast(err && err.message ? err.message : 'Не удалось удалить одноразовое сообщение.', 'error');
      } finally {
        if (state.viewOnceOpening === msg.id) state.viewOnceOpening = null;
      }
    };
    closeButton.addEventListener('click', () => { finish().catch(() => {}); });
    doneButton.addEventListener('click', () => { finish().catch(() => {}); });
    setTimeout(() => { try { doneButton.focus({ preventScroll: true }); } catch { /* ignore */ } }, 30);
  } catch (err) {
    if (state.viewOnceOpening === msg.id) state.viewOnceOpening = null;
    showToast(err && err.message ? err.message : 'Не удалось открыть одноразовое сообщение.', 'error');
  }
}

function stopCircleTracks() {
  if (state.circleStream) {
    try { state.circleStream.getTracks().forEach((track) => track.stop()); } catch { /* ignore */ }
    state.circleStream = null;
  }
}

function resetCircleRecorderUi() {
  clearInterval(state.circleTimer);
  state.circleTimer = null;
  state.circleRecorder = null;
  state.circleChunks = [];
  state.circleMime = '';
  stopCircleTracks();
  const overlay = $('circleRecorderOverlay');
  if (overlay) overlay.hidden = true;
  const preview = $('circlePreview');
  if (preview) {
    try { preview.pause(); } catch { /* ignore */ }
    preview.srcObject = null;
  }
}

function formatCircleTimer(ms) {
  const total = Math.max(0, Math.floor(ms / 1000));
  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, '0')}`;
}

async function openCircleRecorder() {
  if (state.circleBusy || state.circleRecorder) return;
  if (state.activeSpaceId) {
    const space = state.spaces.get(state.activeSpaceId);
    if (!space || !space.canPost || isActiveSpaceTopicClosed()) {
      showToast('Запись видеокружка здесь недоступна.', 'error', 2400);
      return;
    }
  } else {
    const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
    if (!conv) return;
    if (isSelfConversation(conv) || state.blocked.has(conv.key)) {
      showToast('Видеокружок можно отправить только в активный личный чат.', 'error', 2400);
      return;
    }
    if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
      showToast('Нет подключения к серверу сообщений.', 'error');
      return;
    }
  }
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || typeof MediaRecorder === 'undefined') {
    showToast('Запись видео не поддерживается этим браузером.', 'error', 2800);
    return;
  }
  state.circleBusy = true;
  try {
    const stream = await navigator.mediaDevices.getUserMedia({
      video: { facingMode: 'user', width: { ideal: 480 }, height: { ideal: 480 } },
      audio: true,
    });
    const candidates = ['video/mp4', 'video/webm;codecs=vp9,opus', 'video/webm;codecs=vp8,opus', 'video/webm'];
    const mime = candidates.find((type) => MediaRecorder.isTypeSupported(type)) || '';
    const recorder = mime ? new MediaRecorder(stream, { mimeType: mime }) : new MediaRecorder(stream);
    state.circleStream = stream;
    state.circleRecorder = recorder;
    state.circleChunks = [];
    state.circleMime = recorder.mimeType || mime || 'video/webm';
    state.circleStartedAt = Date.now();
    state.circleSendAfterStop = false;
    const preview = $('circlePreview');
    preview.srcObject = stream;
    try { await preview.play(); } catch { /* ignore */ }
    recorder.addEventListener('dataavailable', (event) => {
      if (event.data && event.data.size > 0) state.circleChunks.push(event.data);
    });
    recorder.addEventListener('stop', () => { handleCircleRecorderStopped().catch(() => {}); });
    recorder.start(250);
    $('circleRecorderTimer').textContent = '0:00';
    $('circleRecorderOverlay').hidden = false;
    clearInterval(state.circleTimer);
    state.circleTimer = setInterval(() => {
      if (!state.circleRecorder) return;
      const elapsed = Date.now() - state.circleStartedAt;
      $('circleRecorderTimer').textContent = formatCircleTimer(elapsed);
      if (elapsed >= 60000) finishCircleRecording(true);
    }, 250);
  } catch (err) {
    stopCircleTracks();
    state.circleRecorder = null;
    showToast('Нет доступа к камере и микрофону.', 'error');
  } finally {
    state.circleBusy = false;
  }
}

function finishCircleRecording(send) {
  const recorder = state.circleRecorder;
  if (!recorder) {
    resetCircleRecorderUi();
    return;
  }
  state.circleSendAfterStop = !!send;
  if (recorder.state !== 'inactive') {
    try { recorder.stop(); return; } catch { /* fallthrough */ }
  }
  handleCircleRecorderStopped().catch(() => {});
}

function cancelCircleRecording(silent = false) {
  const recorder = state.circleRecorder;
  state.circleSendAfterStop = false;
  if (recorder && recorder.state !== 'inactive') {
    try { recorder.stop(); } catch { /* fallthrough */ }
  } else {
    resetCircleRecorderUi();
  }
  if (!silent) showToast('Запись отменена', '', 1400);
}

async function handleCircleRecorderStopped() {
  const sendAfterStop = state.circleSendAfterStop;
  const durationMs = Math.max(1, Date.now() - state.circleStartedAt);
  const mime = state.circleMime || 'video/webm';
  const chunks = state.circleChunks.slice();
  resetCircleRecorderUi();
  state.circleSendAfterStop = false;
  if (!sendAfterStop || chunks.length === 0) return;
  const blob = new Blob(chunks, { type: mime.split(';')[0] || 'video/webm' });
  if (blob.size === 0) {
    showToast('Не удалось записать видеокружок.', 'error');
    return;
  }
  if (durationMs < 700) {
    showToast('Слишком короткий видеокружок.', 'error', 2200);
    return;
  }
  const ext = mime.includes('mp4') ? 'mp4' : 'webm';
  const file = new File([blob], `circle-${Date.now()}.${ext}`, { type: blob.type || 'video/webm' });
  await sendFile(file, {
    kind: 'videocircle',
    durationMs,
    captionOverride: '',
    preserveInput: true,
  });
  resetViewOnce();
}

function getScheduledPrivateFor(conversationKey) {
  return (state.scheduledPrivateMessages || [])
    .filter((item) => item.conversationKey === conversationKey)
    .slice()
    .sort((a, b) => (a.sendAtUnixMs || 0) - (b.sendAtUnixMs || 0));
}

function removeScheduledPrivateMessage(id) {
  state.scheduledPrivateMessages = (state.scheduledPrivateMessages || []).filter((item) => item.id !== id);
}

function renderScheduledPrivateBar() {
  const bar = $('scheduledPrivateBar');
  if (!bar) return;
  const conv = !state.activeSpaceId && state.activeKey ? state.conversations.get(state.activeKey) : null;
  const list = conv ? getScheduledPrivateFor(conv.key) : [];
  bar.hidden = !conv || list.length === 0;
  if ($('scheduledPrivateCount')) $('scheduledPrivateCount').textContent = String(list.length);
}

function renderScheduledPrivateList() {
  const container = $('scheduledPrivateList');
  if (!container) return;
  const conv = !state.activeSpaceId && state.activeKey ? state.conversations.get(state.activeKey) : null;
  const list = conv ? getScheduledPrivateFor(conv.key) : [];
  container.textContent = '';
  if (list.length === 0) {
    container.appendChild(makeElement('p', 'settings-hint', 'В этом чате нет отложенных сообщений.'));
    return;
  }
  for (const item of list) {
    const row = makeElement('div', 'scheduled-item');
    const main = makeElement('div', 'scheduled-main');
    main.appendChild(makeElement('div', 'scheduled-time', formatDateTime(item.sendAtUnixMs) +
      (item.isOnce ? ' · 🔥 один раз' : '')));
    main.appendChild(makeElement('div', 'scheduled-preview', item.preview || item.text || 'Без текста'));
    row.appendChild(main);
    const cancel = makeElement('button', 'ghost-btn danger-btn', 'Отменить');
    cancel.type = 'button';
    cancel.addEventListener('click', () => {
      removeScheduledPrivateMessage(item.id);
      saveCacheSoon();
      renderScheduledPrivateList();
      renderScheduledPrivateBar();
      showToast('Отложенное сообщение отменено', 'ok', 1600);
    });
    row.appendChild(cancel);
    container.appendChild(row);
  }
}

function openScheduleMessageOverlay() {
  if (state.activeSpaceId || !state.activeKey) return;
  const conv = state.conversations.get(state.activeKey);
  if (!conv) return;
  if (!isSelfConversation(conv) && state.blocked.has(conv.key)) {
    showToast('Пользователь заблокирован — отложенная отправка недоступна.', 'error', 2600);
    return;
  }
  const text = $('messageInput').value.trim();
  state.scheduleMessageDraft = text;
  $('scheduleMessagePreview').textContent = text
    ? 'К отправке: ' + text.slice(0, 200)
    : (getScheduledPrivateFor(conv.key).length > 0
      ? 'Напишите текст в поле сообщения, затем нажмите «Отложить».'
      : 'Напишите текст в поле сообщения, затем нажмите «Отложить».');
  const defaultAt = Date.now() + 10 * 60 * 1000;
  $('scheduleMessageAt').value = formatDateTimeLocalInput(defaultAt);
  $('scheduleMessageAt').min = formatDateTimeLocalInput(Date.now() + 60000);
  $('scheduleMessageStatus').textContent = '';
  $('scheduleMessageStatus').className = 'settings-status';
  $('scheduleMessageSubmit').disabled = !text;
  renderScheduledPrivateList();
  $('scheduleMessageOverlay').hidden = false;
}

function closeScheduleMessageOverlay() {
  $('scheduleMessageOverlay').hidden = true;
  state.scheduleMessageDraft = '';
}

async function submitScheduledPrivateMessage() {
  if (state.activeSpaceId || !state.activeKey) return;
  const conv = state.conversations.get(state.activeKey);
  const status = $('scheduleMessageStatus');
  const button = $('scheduleMessageSubmit');
  if (!conv || button.disabled) return;
  if (!isSelfConversation(conv) && state.blocked.has(conv.key)) {
    status.className = 'settings-status error';
    status.textContent = 'Пользователь заблокирован.';
    return;
  }
  const text = String(state.scheduleMessageDraft || '').trim();
  if (!text) {
    status.className = 'settings-status error';
    status.textContent = 'Напишите текст сообщения в поле ввода.';
    return;
  }
  const sendAtUnixMs = new Date($('scheduleMessageAt').value).getTime();
  if (!Number.isFinite(sendAtUnixMs) || sendAtUnixMs <= Date.now() + 2000) {
    status.className = 'settings-status error';
    status.textContent = 'Укажите будущее время отправки.';
    return;
  }
  button.disabled = true;
  status.className = 'settings-status';
  status.textContent = 'Сохранение…';
  try {
    const item = {
      id: SC.newId(),
      conversationKey: conv.key,
      sendAtUnixMs,
      preview: text.slice(0, 120),
      text: text.slice(0, 4096),
      isOnce: !!state.viewOnceNext && !isSelfConversation(conv),
      replyToMessageId: state.replyTo ? state.replyTo.messageId : '',
      replyToText: state.replyTo ? state.replyTo.text : '',
      replyToSender: state.replyTo ? state.replyTo.sender : '',
    };
    state.scheduledPrivateMessages.push(item);
    state.scheduledPrivateMessages.sort((a, b) => (a.sendAtUnixMs || 0) - (b.sendAtUnixMs || 0));
    $('messageInput').value = '';
    delete state.drafts[conv.key];
    autoResizeInput();
    cancelReply();
    resetViewOnce();
    saveCacheSoon();
    status.textContent = '';
    closeScheduleMessageOverlay();
    renderScheduledPrivateBar();
    renderConversations();
    showToast('Сообщение отложено до ' + formatDateTime(sendAtUnixMs), 'ok', 2200);
    flushScheduledPrivateMessages().catch(() => {});
  } catch (err) {
    status.className = 'settings-status error';
    status.textContent = err && err.message ? err.message : 'Не удалось отложить сообщение.';
  } finally {
    button.disabled = false;
  }
}

async function sendScheduledPrivateItem(item) {
  const conv = state.conversations.get(item.conversationKey);
  if (!conv) {
    removeScheduledPrivateMessage(item.id);
    return;
  }
  const sentAtUnixMs = Date.now();
  const text = item.text;
  const localMessage = {
    id: item.id,
    text,
    rawText: text,
    kind: 'text',
    sentAt: sentAtUnixMs,
    outgoing: true,
    status: isSelfConversation(conv) ? 'сохранено' : 'доставлено',
    reactions: [],
    edited: false,
  };
  if (item.isOnce) localMessage.isOnce = true;
  if (item.replyToText) {
    localMessage.replyToText = item.replyToText;
    localMessage.replyToSender = item.replyToSender || '';
  }
  if (isSelfConversation(conv)) {
    conv.messages.push(localMessage);
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    removeScheduledPrivateMessage(item.id);
    saveCacheSoon();
    renderConversations();
    if (state.activeKey === conv.key) {
      renderMessages();
      renderScheduledPrivateBar();
    }
    if (!$('scheduleMessageOverlay').hidden) renderScheduledPrivateList();
    showToast('Отложенное сообщение сохранено', 'ok', 1800);
    return;
  }
  if (state.blocked.has(conv.key)) {
    removeScheduledPrivateMessage(item.id);
    saveCacheSoon();
    renderScheduledPrivateBar();
    if (!$('scheduleMessageOverlay').hidden) renderScheduledPrivateList();
    showToast('Отложенное сообщение отменено: пользователь заблокирован.', 'error', 3800);
    return;
  }
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    throw new Error('Нет подключения к серверу сообщений.');
  }
  let profile = conv.profile;
  if (!profile.id || !profile.encryptionPublicKey || !profile.signingPublicKey) {
    const fresh = await fetchProfile(profile.username);
    conv.profile = mergeProfileFields(conv.profile, fresh);
    state.profiles.set(conv.key, conv.profile);
    profile = conv.profile;
  }
  const payload = { text, kind: 'text', sentAtUnixMs };
  if (item.isOnce) payload.isOnce = true;
  if (item.replyToText) {
    payload.replyToMessageId = item.replyToMessageId || '';
    payload.replyToText = item.replyToText;
    payload.replyToSender = item.replyToSender || '';
  }
  const envelope = await SC.encryptMessage(
    state.identity,
    { id: state.user.id, username: state.user.username },
    { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
    { id: item.id, sentAtUnixMs, text, payload });
  const selfPayload = Object.assign({}, payload, {
    syncPeerUsername: profile.username,
    syncPeerUserId: profile.id,
  });
  const selfCopy = await SC.encryptMessage(
    state.identity,
    { id: state.user.id, username: state.user.username },
    { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
    { id: item.id, sentAtUnixMs, text, payload: selfPayload });
  const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
  if (!result || !result.accepted) {
    const error = new Error((result && result.error) || 'Сервер отклонил отложенное сообщение.');
    error.permanent = true;
    throw error;
  }
  conv.messages.push(localMessage);
  conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
  removeScheduledPrivateMessage(item.id);
  saveCacheSoon();
  renderConversations();
  if (state.activeKey === conv.key) {
    renderMessages();
    renderScheduledPrivateBar();
  }
  if (!$('scheduleMessageOverlay').hidden) renderScheduledPrivateList();
  showToast('Отложенное сообщение отправлено', 'ok', 1900);
}

async function flushScheduledPrivateMessages() {
  if (state.flushingScheduledPrivate || !state.token || !state.user || !state.identity) return;
  if (!Array.isArray(state.scheduledPrivateMessages) || state.scheduledPrivateMessages.length === 0) return;
  const due = state.scheduledPrivateMessages
    .filter((item) => item && Number(item.sendAtUnixMs) <= Date.now() &&
      (isSelfConversation(state.conversations.get(item.conversationKey)) ||
        (state.hub && state.hub.state === signalR.HubConnectionState.Connected)))
    .sort((a, b) => (a.sendAtUnixMs || 0) - (b.sendAtUnixMs || 0));
  if (due.length === 0) return;
  state.flushingScheduledPrivate = true;
  try {
    for (const item of due) {
      try {
        await sendScheduledPrivateItem(item);
      } catch (err) {
        if (err && err.permanent) {
          removeScheduledPrivateMessage(item.id);
          saveCacheSoon();
          renderScheduledPrivateBar();
          if (!$('scheduleMessageOverlay').hidden) renderScheduledPrivateList();
          showToast(err.message || 'Отложенное сообщение не отправлено.', 'error', 3600);
          continue;
        }
        break;
      }
    }
  } finally {
    state.flushingScheduledPrivate = false;
  }
}

async function savePackFileCiphertext(itemId, ciphertext) {
  const db = await openSelfMediaDb();
  await new Promise((resolve, reject) => {
    const tx = db.transaction('packFiles', 'readwrite');
    tx.objectStore('packFiles').put(ciphertext, itemId);
    tx.oncomplete = () => resolve();
    tx.onerror = () => reject(tx.error || new Error('Не удалось сохранить файл пака.'));
    tx.onabort = () => reject(tx.error || new Error('Не удалось сохранить файл пака.'));
  });
  db.close();
}

async function loadPackFileCiphertext(itemId) {
  const db = await openSelfMediaDb();
  const value = await new Promise((resolve, reject) => {
    const tx = db.transaction('packFiles', 'readonly');
    const request = tx.objectStore('packFiles').get(itemId);
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error || new Error('Не удалось прочитать файл пака.'));
  });
  db.close();
  if (!value) throw new Error('Файл пака не найден.');
  return value instanceof Uint8Array ? value : new Uint8Array(value);
}

async function deletePackFileCiphertext(itemId) {
  try {
    const db = await openSelfMediaDb();
    await new Promise((resolve) => {
      const tx = db.transaction('packFiles', 'readwrite');
      tx.objectStore('packFiles').delete(itemId);
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
      tx.onabort = () => resolve();
    });
    db.close();
  } catch { /* ignore */ }
}

function revokePackUrls() {
  for (const value of state.packUrls.values()) {
    if (value && typeof value.then === 'function') {
      value.then((url) => { try { URL.revokeObjectURL(url); } catch { /* ignore */ } }).catch(() => {});
    } else {
      try { URL.revokeObjectURL(value); } catch { /* ignore */ }
    }
  }
  state.packUrls.clear();
}

async function loadPackItemBytes(item) {
  const encrypted = await loadPackFileCiphertext(item.id);
  const plain = await SC.decryptMedia(encrypted, item.id, item.key, item.nonce, item.tag);
  return plain instanceof Uint8Array ? plain : new Uint8Array(plain);
}

async function ensurePackItemUrl(item) {
  const existing = state.packUrls.get(item.id);
  if (existing) return await existing;
  const task = (async () => {
    const bytes = await loadPackItemBytes(item);
    const blob = new Blob([bytes], { type: item.contentType || 'image/png' });
    return URL.createObjectURL(blob);
  })();
  state.packUrls.set(item.id, task);
  try {
    return await task;
  } catch (err) {
    state.packUrls.delete(item.id);
    throw err;
  }
}

async function importCustomPackFiles(kind, fileList) {
  const files = Array.from(fileList || []);
  if (files.length === 0) return;
  let pack = state.customPacks.find((entry) => entry.kind === kind);
  if (!pack) {
    pack = { id: SC.newId(), name: kind === 'gif' ? 'Мои GIF' : 'Мои стикеры', kind, items: [] };
    state.customPacks.push(pack);
  }
  let added = 0;
  let skipped = 0;
  for (const file of files) {
    try {
      if (!file || file.size <= 0 || file.size > 20 * 1024 * 1024) { skipped += 1; continue; }
      const contentType = String(file.type ||
        (String(file.name || '').toLowerCase().endsWith('.gif') ? 'image/gif' : 'image/png')).slice(0, 100);
      const bytes = new Uint8Array(await file.arrayBuffer());
      const itemId = SC.newId();
      const encrypted = await SC.encryptMedia(bytes, itemId);
      await savePackFileCiphertext(itemId, encrypted.ciphertext);
      pack.items.push({
        id: itemId,
        fileName: String(file.name || 'pack-item').slice(0, 200),
        contentType,
        size: bytes.length,
        key: encrypted.key,
        nonce: encrypted.nonce,
        tag: encrypted.tag,
      });
      added += 1;
    } catch {
      skipped += 1;
    }
  }
  if (added === 0 && pack.items.length === 0) {
    state.customPacks = state.customPacks.filter((entry) => entry !== pack);
  }
  saveCacheSoon();
  renderEmojiPanel();
  if (added > 0) showToast(`Добавлено в пак: ${added}` + (skipped > 0 ? `, пропущено: ${skipped}` : ''), 'ok', 2200);
  else showToast('Не удалось импортировать выбранные файлы.', 'error', 2600);
}

async function deleteCustomPackItem(packId, itemId) {
  const pack = state.customPacks.find((entry) => entry.id === packId);
  if (!pack) return;
  const item = pack.items.find((entry) => entry.id === itemId);
  if (!item) return;
  if (!window.confirm('Удалить «' + (item.fileName || 'файл') + '» из пака?')) return;
  pack.items = pack.items.filter((entry) => entry.id !== itemId);
  if (pack.items.length === 0) state.customPacks = state.customPacks.filter((entry) => entry.id !== packId);
  const cached = state.packUrls.get(itemId);
  if (cached && typeof cached.then !== 'function') {
    try { URL.revokeObjectURL(cached); } catch { /* ignore */ }
  }
  state.packUrls.delete(itemId);
  await deletePackFileCiphertext(itemId);
  saveCacheSoon();
  renderEmojiPanel();
  showToast('Файл удалён из пака', 'ok', 1600);
}

async function sendCustomPackItem(pack, item) {
  if (!pack || !item) return;
  if (state.busy) {
    showToast('Дождитесь завершения текущей отправки.', 'error', 2000);
    return;
  }
  try {
    const bytes = await loadPackItemBytes(item);
    const blob = new Blob([bytes], { type: item.contentType || 'image/png' });
    const file = new File([blob], item.fileName || 'sticker', { type: item.contentType || 'image/png' });
    await sendFile(file, { kind: 'image', captionOverride: '', preserveInput: true });
    closeEmojiPanel();
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить файл из пака.', 'error');
  }
}

async function openAvatarHistoryOverlay() {
  if (!state.user) return;
  document.querySelectorAll('.avatar-history-overlay').forEach((node) => node.remove());
  const overlay = makeElement('div', 'picker-overlay avatar-history-overlay');
  const card = makeElement('div', 'picker-card avatar-history-card');
  const head = makeElement('div', 'picker-head');
  head.appendChild(makeElement('h2', null, 'История аватаров'));
  const close = makeElement('button', 'icon-btn', '✕');
  close.type = 'button';
  close.setAttribute('aria-label', 'Закрыть историю аватаров');
  head.appendChild(close);
  card.appendChild(head);
  const grid = makeElement('div', 'avatar-history-grid');
  grid.appendChild(makeElement('p', 'settings-hint', 'Загрузка…'));
  card.appendChild(grid);
  overlay.appendChild(card);
  document.body.appendChild(overlay);
  const dismiss = () => overlay.remove();
  close.addEventListener('click', dismiss);
  overlay.addEventListener('click', (event) => { if (event.target === overlay) dismiss(); });
  const load = async () => {
    grid.textContent = '';
    try {
      const history = await api('/api/users/' + encodeURIComponent(state.user.username) + '/avatar-history');
      const entries = (Array.isArray(history) ? history : []).map((entry) => ({
        id: String(entry.id || entry.Id || ''),
        base64: String(entry.base64 || entry.Base64 || ''),
        createdAtUnixMs: Number(entry.createdAtUnixMs || entry.CreatedAtUnixMs) || 0,
      })).filter((entry) => entry.base64);
      const current = String(state.user.avatarBase64 || '');
      if (current && !entries.some((entry) => entry.base64 === current)) {
        entries.unshift({ id: '', base64: current, createdAtUnixMs: 0, current: true });
      }
      if (entries.length === 0) {
        grid.appendChild(makeElement('p', 'settings-hint', 'Сохранённых аватаров пока нет.'));
        return;
      }
      for (const entry of entries) {
        const isCurrent = entry.base64 === current;
        const item = makeElement('div', 'avatar-history-item');
        const img = document.createElement('img');
        img.className = 'avatar-history-img';
        img.alt = 'Аватар';
        img.src = safeMediaUrl(avatarDataUrl(entry.base64));
        item.appendChild(img);
        if (isCurrent) {
          item.appendChild(makeElement('span', 'avatar-history-current', 'Текущий'));
        } else {
          item.appendChild(makeElement('span', 'avatar-history-date',
            entry.createdAtUnixMs ? formatDateTime(entry.createdAtUnixMs) : 'Сохранённый'));
          if (entry.id) {
            const remove = makeElement('button', 'avatar-history-delete', 'Удалить');
            remove.type = 'button';
            remove.addEventListener('click', async () => {
              if (!window.confirm('Удалить этот аватар из истории?')) return;
              try {
                await api('/api/users/me/avatar-history/' + encodeURIComponent(entry.id), { method: 'DELETE' });
                showToast('Аватар удалён из истории', 'ok', 1700);
                await load();
              } catch (err) {
                showToast(err && err.message ? err.message : 'Не удалось удалить аватар.', 'error');
              }
            });
            item.appendChild(remove);
          }
        }
        grid.appendChild(item);
      }
    } catch (err) {
      grid.textContent = '';
      grid.appendChild(makeElement('p', 'settings-hint', err && err.message ? err.message : 'Не удалось загрузить историю аватаров.'));
    }
  };
  await load();
}

function sanitizeProfile(profile) {
  let avatar = typeof profile.avatarBase64 === 'string' ? profile.avatarBase64.trim() : '';
  if (avatar.length > 700000) avatar = '';
  return {
    id: profile.id || '',
    username: profile.username || '',
    tag: profile.tag || null,
    nickname: profile.nickname || null,
    encryptionPublicKey: profile.encryptionPublicKey || '',
    signingPublicKey: profile.signingPublicKey || '',
    fingerprint: profile.fingerprint || '',
    avatarBase64: avatar,
    coverBase64: typeof profile.coverBase64 === 'string' && profile.coverBase64.length <= 1100000
      ? profile.coverBase64 : '',
    bio: typeof profile.bio === 'string' ? profile.bio.slice(0, 500) : '',
    statusMessage: typeof profile.statusMessage === 'string' ? profile.statusMessage.slice(0, 120) : '',
    statusText: typeof profile.statusText === 'string' ? profile.statusText.slice(0, 200) : '',
    statusExpiresAtUnixMs: Number(profile.statusExpiresAtUnixMs) || 0,
    lastSeenUnixMs: Number(profile.lastSeenUnixMs) || 0,
    createdAt: typeof profile.createdAt === 'string' ? profile.createdAt : '',
  };
}

function mergeProfileFields(base, incoming) {
  const out = Object.assign({}, base || {});
  for (const [name, value] of Object.entries(incoming || {})) {
    if (value !== null && value !== undefined && value !== '') {
      out[name] = value;
    }
  }
  return out;
}

function deviceInfo() {
  let deviceId = '';
  try {
    deviceId = localStorage.getItem('scweb.device.id') || '';
    if (!deviceId) {
      deviceId = SC.newId();
      localStorage.setItem('scweb.device.id', deviceId);
    }
  } catch {
    deviceId = SC.newId();
  }
  return {
    deviceId,
    deviceName: (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || 'Web',
    platform: 'Web',
    appVersion: APP_VERSION,
  };
}

async function api(path, options = {}) {
  const headers = Object.assign({}, options.headers || {});
  if (options.token) headers.Authorization = 'Bearer ' + options.token;
  else if (state.token && options.auth !== false) headers.Authorization = 'Bearer ' + state.token;

  let body;
  if (options.rawBody !== undefined) {
    body = options.rawBody;
    if (options.contentType) headers['Content-Type'] = options.contentType;
  } else if (options.body !== undefined) {
    headers['Content-Type'] = 'application/json';
    body = JSON.stringify(options.body);
  }

  let response;
  try {
    response = await fetch(path, {
      method: options.method || 'GET',
      headers,
      body,
      cache: 'no-store',
      credentials: 'omit',
    });
  } catch {
    throw new Error('Нет соединения с сервером.');
  }

  if (response.status === 204) return null;
  if (options.bytes) {
    if (!response.ok) throw new Error(await readError(response));
    return new Uint8Array(await response.arrayBuffer());
  }

  const text = await response.text();
  let data = null;
  if (text) {
    try { data = JSON.parse(text); } catch { data = null; }
  }
  if (!response.ok) {
    const message = data && (data.error || data.title) ? (data.error || data.title) : `Ошибка сервера (${response.status}).`;
    throw new Error(message);
  }
  return data;
}

async function readError(response) {
  const text = await response.text();
  if (!text) return `Ошибка сервера (${response.status}).`;
  try {
    const data = JSON.parse(text);
    return data.error || data.title || `Ошибка сервера (${response.status}).`;
  } catch {
    return `Ошибка сервера (${response.status}).`;
  }
}

const REMEMBERED_USERNAME_KEY = 'scweb.lastUsername';

function showAuthError(message, kind = 'error') {
  const box = $('authError');
  if (!box) return;
  box.textContent = message || '';
  box.hidden = !message;
  box.classList.remove('auth-shake');
  box.classList.toggle('auth-info', kind === 'info');
  if (message && kind !== 'info') {
    void box.offsetWidth;
    box.classList.add('auth-shake');
  }
}

function effectiveTheme() {
  const pref = state.settings.theme;
  if (pref === 'light' || pref === 'dark') return pref;
  try {
    return window.matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
  } catch {
    return 'dark';
  }
}

function syncAuthThemeToggle() {
  const button = $('authThemeToggle');
  if (!button) return;
  const current = effectiveTheme();
  button.textContent = current === 'dark' ? '☀' : '☾';
  const label = current === 'dark' ? 'Включить светлую тему' : 'Включить тёмную тему';
  button.title = label;
  button.setAttribute('aria-label', label);
}

function toggleAuthTheme() {
  const next = effectiveTheme() === 'dark' ? 'light' : 'dark';
  updateSetting('theme', next);
  syncAuthThemeToggle();
}

function persistRememberedUsername(username) {
  try {
    if (username) localStorage.setItem(REMEMBERED_USERNAME_KEY, String(username).trim());
  } catch { /* ignore */ }
}

function restoreRememberedUsername(clearIfMissing = false) {
  try {
    const saved = localStorage.getItem(REMEMBERED_USERNAME_KEY) || '';
    const input = $('loginUsername');
    if (saved && input) input.value = saved;
    else if (clearIfMissing && input) input.value = '';
  } catch { /* ignore */ }
}

function authSetPasswordToggle(inputId, text) {
  const input = $(inputId);
  if (!input) return;
  input.type = 'password';
  const toggle = document.querySelector(`[data-password-toggle="${inputId}"]`);
  if (toggle) {
    toggle.textContent = text || 'Показать';
    toggle.setAttribute('aria-label', toggle.textContent === 'Скрыть' ? 'Скрыть пароль' : 'Показать пароль');
    toggle.title = toggle.getAttribute('aria-label');
  }
}

function resetAuthFormUi() {
  for (const inputId of ['loginPassword', 'loginConfirm', 'restoreKeyInput', 'restoreKeyPassword']) {
    const input = $(inputId);
    if (input) input.value = '';
    authSetPasswordToggle(inputId, 'Показать');
  }
  document.querySelectorAll('.auth-caps').forEach((node) => { node.hidden = true; });
  state.pendingIdentity = null;
  showAuthError('');
  setAuthBusy(false);
}

let toastTimer = null;
function showToast(message, kind = '', duration = 3600) {
  const toast = $('toast');
  toast.textContent = message;
  toast.className = 'toast' + (kind ? ' ' + kind : '');
  toast.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toast.hidden = true; }, duration);
}

function setAuthBusy(busy, message = '') {
  state.busy = busy;
  for (const id of ['loginSubmit', 'registerSubmit', 'recoveryOpen', 'qrLoginOpen', 'restoreKeyBtn']) {
    const button = $(id);
    if (button) button.disabled = busy;
  }
  for (const id of ['loginUsername', 'loginPassword', 'loginConfirm', 'restoreKeyInput', 'restoreKeyPassword']) {
    const input = $(id);
    if (input) input.disabled = busy;
  }
  const spinner = $('authSpinner');
  if (spinner) spinner.classList.toggle('is-visible', busy);
  if (busy && message) showAuthError(message, 'info');
}

function downloadRecoveryTxt(username, code) {
  const safeName = String(username || 'account').replace(/[^A-Za-z0-9]/g, '') || 'account';
  const text =
    'SecureChat — сид-код восстановления\r\n' +
    `Аккаунт: ${username}\r\n` +
    `Код: ${code}\r\n\r\n` +
    'Сохраните файл в надёжном месте. Код позволяет сбросить пароль.\r\n' +
    'Никому его не передавайте. После сброса пароля выдаётся новый код.';
  const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = `SecureChat-recovery-${safeName}.txt`;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  setTimeout(() => { try { URL.revokeObjectURL(url); } catch { /* ignore */ } }, 1200);
}

function showRecoveryModal(code, username = '') {
  return new Promise((resolve) => {
    const owner = username || (state.user && state.user.username) || ($('loginUsername') && $('loginUsername').value.trim()) || 'account';
    $('modalTitle').textContent = 'Сид-код';
    const body = $('modalBody');
    body.textContent = '';
    const note = document.createElement('p');
    note.textContent = 'Сохраните сид-код. Он нужен для сброса пароля без почты. Код показывается один раз.';
    note.className = 'hint';
    const codeBox = document.createElement('div');
    codeBox.className = 'recovery-code';
    codeBox.textContent = code;
    const actions = document.createElement('div');
    actions.className = 'modal-actions';
    const download = document.createElement('button');
    download.type = 'button';
    download.className = 'ghost-btn';
    download.textContent = 'Скачать TXT';
    download.addEventListener('click', () => {
      try { downloadRecoveryTxt(owner, code); showToast('Файл сид-кода сохранён', 'ok', 1800); }
      catch { showToast('Не удалось сохранить файл.', 'error'); }
    });
    const copy = document.createElement('button');
    copy.type = 'button';
    copy.className = 'ghost-btn';
    copy.textContent = 'Скопировать';
    copy.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(code);
        copy.textContent = 'Скопировано';
      } catch {
        showToast('Скопируйте код вручную.', 'error');
      }
    });
    actions.appendChild(download);
    actions.appendChild(copy);
    body.appendChild(note);
    body.appendChild(codeBox);
    body.appendChild(actions);
    const action = $('modalAction');
    action.textContent = 'Я сохранил код — продолжить';
    const backdrop = $('modalBackdrop');
    backdrop.hidden = false;
    const finish = () => {
      action.removeEventListener('click', finish);
      backdrop.hidden = true;
      resolve();
    };
    action.addEventListener('click', finish);
  });
}

// ---------- Local encrypted cache ----------
async function initCache(password) {
  const userKey = keyOf(state.user.username);
  const saltKey = 'scweb.cache.salt.' + userKey;
  const dataKey = 'scweb.cache.' + userKey;
  state.cacheSaltKey = saltKey;
  state.cacheDataKey = dataKey;
  state.cacheKey = null;
  // Вход по QR не знает пароля аккаунта, поэтому локальный кэш не используем,
  // чтобы не перезаписать кэш обычного входа другим ключом.
  if (!password) return;
  let saltB64 = null;
  try {
    saltB64 = localStorage.getItem(saltKey);
    if (!saltB64) {
      saltB64 = SC.b64(SC.randomBytes(16));
      localStorage.setItem(saltKey, saltB64);
    }
    state.cacheKey = await SC.deriveCacheKey(password, SC.unb64(saltB64));
  } catch {
    state.cacheKey = null;
    return;
  }

  let raw = null;
  try { raw = localStorage.getItem(dataKey); } catch { raw = null; }
  if (!raw) return;
  try {
    const data = await SC.decryptCacheObject(state.cacheKey, raw);
    if (!data || !Array.isArray(data.conversations)) return;
    for (const item of data.conversations) {
      if (!item || !item.profile || !item.profile.username || !Array.isArray(item.messages)) continue;
      const profile = sanitizeProfile(item.profile);
      if (!profile.id || !profile.encryptionPublicKey || !profile.signingPublicKey) continue;
      const key = keyOf(profile.username);
      state.profiles.set(key, profile);
      state.conversations.set(key, {
        key,
        profile,
        messages: item.messages.filter(isStoredMessage).slice(-400),
        unread: 0,
        lastAt: Number(item.lastAt) || 0,
        archived: !!item.archived,
        pinned: !!item.pinned,
        muted: !!item.muted,
        favorite: !!item.favorite,
        alias: typeof item.alias === 'string' ? item.alias : '',
        note: typeof item.note === 'string' ? item.note : '',
        aliasUpdatedAt: Number(item.aliasUpdatedAt) || 0,
        noteUpdatedAt: Number(item.noteUpdatedAt) || 0,
        favoriteUpdatedAt: Number(item.favoriteUpdatedAt) || 0,
        pinnedUpdatedAt: Number(item.pinnedUpdatedAt) || 0,
        hidden: !!item.hidden,
      });
    }
    if (Array.isArray(data.folders)) state.folders = sanitizeFolders(data.folders);
    if (Array.isArray(data.blocked)) {
      state.blocked = new Set(data.blocked.filter((name) => typeof name === 'string' && name.trim()).map(keyOf));
    }
    if (data.drafts && typeof data.drafts === 'object' && !Array.isArray(data.drafts)) {
      for (const [key, value] of Object.entries(data.drafts)) {
        if (typeof value === 'string' && value.trim()) state.drafts[key] = value.slice(0, 4096);
      }
    }
    if (Array.isArray(data.outbox)) {
      state.outbox = data.outbox.filter((item) => item && typeof item.id === 'string' &&
        typeof item.conversationKey === 'string' && typeof item.text === 'string');
    }
    if (Array.isArray(data.scheduledSpacePosts)) {
      state.scheduledSpacePosts = data.scheduledSpacePosts.filter((post) =>
        post && typeof post.id === 'string' && typeof post.spaceId === 'string' &&
        post.cipher && typeof post.cipher.ciphertext === 'string').map((post) => ({
          id: post.id,
          spaceId: post.spaceId,
          topicId: post.topicId || null,
          sendAtUnixMs: Number(post.sendAtUnixMs) || 0,
          preview: String(post.preview || '').slice(0, 120),
          cipher: post.cipher,
        }));
    }
    if (Array.isArray(data.scheduledPrivateMessages)) {
      state.scheduledPrivateMessages = data.scheduledPrivateMessages.filter((item) =>
        item && typeof item.id === 'string' && typeof item.conversationKey === 'string' &&
        typeof item.text === 'string' && Number(item.sendAtUnixMs) > 0).map((item) => ({
          id: item.id,
          conversationKey: item.conversationKey,
          sendAtUnixMs: Number(item.sendAtUnixMs) || 0,
          preview: String(item.preview || item.text || '').slice(0, 120),
          text: String(item.text || '').slice(0, 4096),
          isOnce: !!item.isOnce,
          replyToMessageId: item.replyToMessageId || '',
          replyToText: item.replyToText || '',
          replyToSender: item.replyToSender || '',
        }));
    }
    if (Array.isArray(data.storyInteractions)) {
      state.storyInteractions = data.storyInteractions.filter((item) =>
        item && typeof item.storyId === 'string' && typeof item.kind === 'string')
        .slice(-2000).map((item) => ({
          storyId: String(item.storyId).slice(0, 120),
          kind: String(item.kind).slice(0, 20),
          value: String(item.value || '').slice(0, 2000),
          author: String(item.author || '').slice(0, 80),
          sentAt: Number(item.sentAt) || 0,
          id: typeof item.id === 'string' ? item.id : '',
        }));
    }
    if (Array.isArray(data.storyHighlights)) {
      state.storyHighlights = data.storyHighlights.filter((item) => item && typeof item.id === 'string')
        .map((item) => Object.assign({}, item));
    }
    if (Array.isArray(data.aiSessions)) {
      state.aiSessions = data.aiSessions.filter((item) => item && typeof item.id === 'string')
        .slice(0, 40).map((item) => ({
          id: String(item.id),
          title: String(item.title || 'Новый чат').slice(0, 120),
          isFavorite: !!item.isFavorite,
          style: String(item.style || 'default'),
          model: String(item.model || ''),
          updatedAt: Number(item.updatedAt) || Date.now(),
          messages: Array.isArray(item.messages) ? item.messages.slice(-200).map((m) => ({
            role: m && m.role === 'user' ? 'user' : 'assistant',
            content: String((m && m.content) || ''),
            reasoning: typeof (m && m.reasoning) === 'string' ? m.reasoning : '',
            sentAt: Number(m && m.sentAt) || 0,
          })) : [],
        }));
    }
    if (typeof data.recoveryCode === 'string') {
      state.recoveryCode = data.recoveryCode.slice(0, 256);
    }
    if (Array.isArray(data.callLogs)) {
      state.callLogs = data.callLogs.filter((item) =>
        item && typeof item.callId === 'string' && typeof item.peerUsername === 'string')
        .slice(0, 100).map((item) => ({
          callId: String(item.callId).slice(0, 120),
          peerUsername: String(item.peerUsername).slice(0, 80),
          peerUserId: String(item.peerUserId || '').slice(0, 120),
          direction: item.direction === 'in' ? 'in' : 'out',
          video: !!item.video,
          outcome: item.outcome === 'active' ? 'cancelled' : String(item.outcome || 'completed').slice(0, 24),
          isGroup: !!item.isGroup,
          startedAt: Number(item.startedAt) || Date.now(),
          durationSec: Math.max(0, Number(item.durationSec) || 0),
        }));
    }
    if (data.aiSettings && typeof data.aiSettings === 'object') {
      state.aiSettings = Object.assign(state.aiSettings, {
        provider: String(data.aiSettings.provider || 'ollama'),
        baseUrl: String(data.aiSettings.baseUrl || 'http://localhost:11434/v1'),
        apiKey: String(data.aiSettings.apiKey || ''),
        model: String(data.aiSettings.model || 'llama3.2'),
        style: String(data.aiSettings.style || 'default'),
      });
    }
    if (Array.isArray(data.customPacks)) {
      state.customPacks = data.customPacks.filter((pack) =>
        pack && typeof pack.id === 'string' && Array.isArray(pack.items) &&
        (pack.kind === 'gif' || pack.kind === 'sticker')).map((pack) => ({
          id: pack.id,
          name: String(pack.name || (pack.kind === 'gif' ? 'Мои GIF' : 'Мои стикеры')).slice(0, 60),
          kind: pack.kind,
          items: pack.items.filter((item) => item && typeof item.id === 'string' &&
            typeof item.key === 'string' && typeof item.nonce === 'string' && typeof item.tag === 'string')
            .map((item) => ({
              id: item.id,
              fileName: String(item.fileName || 'pack-item').slice(0, 200),
              contentType: String(item.contentType || 'image/png').slice(0, 100),
              size: Number(item.size) || 0,
              key: item.key,
              nonce: item.nonce,
              tag: item.tag,
            })),
        }));
    }
  } catch {
    try { localStorage.removeItem(dataKey); } catch { /* ignore */ }
  }
}

function mediaForCache(media) {
  if (!media || !media.id) return null;
  return {
    id: media.id,
    fileName: media.fileName || '',
    contentType: media.contentType || 'application/octet-stream',
    size: Number(media.size) || 0,
    key: media.key || '',
    nonce: media.nonce || '',
    tag: media.tag || '',
    width: Number(media.width) || 0,
    height: Number(media.height) || 0,
    durationMs: Number(media.durationMs) || 0,
    local: !!media.local,
  };
}

function mapPayloadMedia(media) {
  if (!media || !media.id || !media.key || !media.nonce || !media.tag) return null;
  return {
    id: String(media.id),
    fileName: String(media.fileName || 'Файл'),
    contentType: String(media.contentType || 'application/octet-stream'),
    size: Number(media.size) || 0,
    key: String(media.key),
    nonce: String(media.nonce),
    tag: String(media.tag),
    width: Number(media.width) || 0,
    height: Number(media.height) || 0,
    durationMs: Number(media.durationMs) || 0,
    thumbnailBase64: typeof media.thumbnailBase64 === 'string' ? media.thumbnailBase64 : '',
    thumbnailContentType: typeof media.thumbnailContentType === 'string' ? media.thumbnailContentType : '',
    local: !!media.local,
  };
}

function mapArchiveMedia(raw) {
  if (!raw || !raw.mediaId || !raw.mediaKey || !raw.mediaNonce || !raw.mediaTag) return null;
  return {
    id: String(raw.mediaId),
    fileName: String(raw.fileName || 'Файл'),
    contentType: String(raw.contentType || 'application/octet-stream'),
    size: Number(raw.mediaSize) || 0,
    key: String(raw.mediaKey),
    nonce: String(raw.mediaNonce),
    tag: String(raw.mediaTag),
    width: Number(raw.mediaWidth) || 0,
    height: Number(raw.mediaHeight) || 0,
    durationMs: Number(raw.mediaDurationMs) || 0,
    thumbnailBase64: typeof raw.thumbnailBase64 === 'string' ? raw.thumbnailBase64 : '',
    thumbnailContentType: typeof raw.thumbnailContentType === 'string' ? raw.thumbnailContentType : '',
  };
}

function normalizeReactions(list) {
  if (!Array.isArray(list)) return [];
  const out = [];
  for (const item of list) {
    if (!item || !item.emoji || !item.userId) continue;
    const emoji = String(item.emoji);
    const userId = String(item.userId);
    if (!out.some((r) => r.emoji === emoji && r.userId === userId)) {
      out.push({ emoji, userId });
    }
  }
  return out;
}

function parseReactions(json) {
  if (!json) return [];
  try { return normalizeReactions(JSON.parse(json)); } catch { return []; }
}

function applyPayloadUpdate(msg, payload) {
  let changed = false;
  const newKind = payload.kind || msg.kind || 'text';
  const newRaw = payload.text !== undefined ? String(payload.text || '') : (msg.rawText || '');
  const newText = formatPayloadText(payload);
  const media = mapPayloadMedia(payload.media);
  const textChanged = newRaw !== (msg.rawText || '') || newText !== (msg.text || '');
  if (newKind !== msg.kind) { msg.kind = newKind; changed = true; }
  if (newRaw !== (msg.rawText || '')) { msg.rawText = newRaw; changed = true; }
  if (newText !== (msg.text || '')) { msg.text = newText; changed = true; }
  if (textChanged && newKind === 'text') { msg.edited = true; changed = true; }
  if (payload.caption !== undefined) {
    const caption = payload.caption ? String(payload.caption) : '';
    if ((msg.caption || '') !== caption) { msg.caption = caption; msg.edited = true; changed = true; }
  }
  if (Object.prototype.hasOwnProperty.call(payload, 'isOnce')) {
    const once = !!payload.isOnce;
    if (!!msg.isOnce !== once) { msg.isOnce = once; changed = true; }
  }
  if (media) { msg.media = media; changed = true; }
  if (Array.isArray(payload.reactions)) {
    const next = normalizeReactions(payload.reactions);
    const keepExisting = textChanged && next.length === 0 && (msg.reactions || []).length > 0;
    if (!keepExisting && JSON.stringify(normalizeReactions(msg.reactions || [])) !== JSON.stringify(next)) {
      msg.reactions = next;
      changed = true;
    }
  }
  if (payload.replyToText !== undefined) {
    const replyText = payload.replyToText ? String(payload.replyToText) : '';
    if ((msg.replyToText || '') !== replyText) { msg.replyToText = replyText; changed = true; }
    const replySender = payload.replyToSender ? String(payload.replyToSender) : '';
    if ((msg.replyToSender || '') !== replySender) { msg.replyToSender = replySender; changed = true; }
  }
  if (Object.prototype.hasOwnProperty.call(payload, 'albumId') ||
      Object.prototype.hasOwnProperty.call(payload, 'albumIndex') ||
      Object.prototype.hasOwnProperty.call(payload, 'albumCount')) {
    const albumId = payload.albumId ? String(payload.albumId) : null;
    const albumIndex = Number(payload.albumIndex) || 0;
    const albumCount = Number(payload.albumCount) || 0;
    if ((msg.albumId || null) !== albumId) { msg.albumId = albumId; changed = true; }
    if ((Number(msg.albumIndex) || 0) !== albumIndex) { msg.albumIndex = albumIndex; changed = true; }
    if ((Number(msg.albumCount) || 0) !== albumCount) { msg.albumCount = albumCount; changed = true; }
  }
  return changed;
}

function isStoredMessage(msg) {
  return msg && typeof msg.id === 'string' && typeof msg.text === 'string' &&
    typeof msg.sentAt === 'number' && typeof msg.outgoing === 'boolean';
}

function cacheSnapshot() {
  const conversations = [];
  for (const conv of state.conversations.values()) {
    const profile = sanitizeProfile(conv.profile);
    profile.avatarBase64 = '';
    profile.coverBase64 = '';
    conversations.push({
      profile,
      lastAt: conv.lastAt,
      messages: conv.messages.slice(-300).map((m) => ({
        id: m.id,
        text: m.text,
        kind: m.kind || 'text',
        sentAt: m.sentAt,
        outgoing: !!m.outgoing,
        status: m.status || '',
        caption: m.caption || '',
        rawText: m.rawText || '',
        reactions: Array.isArray(m.reactions) ? m.reactions.map((r) => ({ emoji: r.emoji, userId: r.userId })) : [],
        edited: !!m.edited,
        media: m.media ? mediaForCache(m.media) : null,
        replyToText: m.replyToText || null,
        replyToSender: m.replyToSender || null,
        albumId: m.albumId || null,
        albumIndex: Number(m.albumIndex) || 0,
        albumCount: Number(m.albumCount) || 0,
        isOnce: !!m.isOnce,
      })),
      archived: !!conv.archived,
      pinned: !!conv.pinned,
      muted: !!conv.muted,
      favorite: !!conv.favorite,
      alias: conv.alias || '',
      note: conv.note || '',
      aliasUpdatedAt: Number(conv.aliasUpdatedAt) || 0,
      noteUpdatedAt: Number(conv.noteUpdatedAt) || 0,
      favoriteUpdatedAt: Number(conv.favoriteUpdatedAt) || 0,
      pinnedUpdatedAt: Number(conv.pinnedUpdatedAt) || 0,
      hidden: !!conv.hidden,
    });
  }
  const drafts = {};
  for (const [key, value] of Object.entries(state.drafts || {})) {
    if (typeof value === 'string' && value.trim()) drafts[key] = value.slice(0, 4096);
  }
  return {
    v: 9,
    conversations,
    drafts,
    folders: sanitizeFolders(state.folders),
    blocked: Array.from(state.blocked || []),
    scheduledPrivateMessages: (state.scheduledPrivateMessages || []).filter((item) =>
      item && typeof item.id === 'string' && typeof item.conversationKey === 'string' &&
      typeof item.text === 'string' && Number(item.sendAtUnixMs) > 0).slice(0, 200).map((item) => ({
        id: item.id,
        conversationKey: item.conversationKey,
        sendAtUnixMs: Number(item.sendAtUnixMs) || 0,
        preview: String(item.preview || '').slice(0, 120),
        text: String(item.text || '').slice(0, 4096),
        isOnce: !!item.isOnce,
        replyToMessageId: item.replyToMessageId || '',
        replyToText: item.replyToText || '',
        replyToSender: item.replyToSender || '',
      })),
    storyInteractions: (state.storyInteractions || []).slice(-2000).map((item) => ({
      storyId: String(item.storyId || '').slice(0, 120),
      kind: String(item.kind || '').slice(0, 20),
      value: String(item.value || '').slice(0, 2000),
      author: String(item.author || '').slice(0, 80),
      sentAt: Number(item.sentAt) || 0,
      id: String(item.id || '').slice(0, 120),
    })),
    storyHighlights: (state.storyHighlights || []).slice(0, 60).map((item) => Object.assign({}, item)),
    aiSessions: (state.aiSessions || []).slice(0, 40).map((session) => ({
      id: session.id,
      title: String(session.title || 'Новый чат').slice(0, 120),
      isFavorite: !!session.isFavorite,
      style: String(session.style || 'default'),
      model: String(session.model || ''),
      updatedAt: Number(session.updatedAt) || 0,
      messages: (session.messages || []).slice(-200).map((m) => ({
        role: m.role === 'user' ? 'user' : 'assistant',
        content: String(m.content || ''),
        reasoning: typeof m.reasoning === 'string' ? m.reasoning : '',
        sentAt: Number(m.sentAt) || 0,
      })),
    })),
    recoveryCode: String(state.recoveryCode || '').slice(0, 256),
    callLogs: (state.callLogs || []).slice(0, 100).map((item) => ({
      callId: String(item.callId || '').slice(0, 120),
      peerUsername: String(item.peerUsername || '').slice(0, 80),
      peerUserId: String(item.peerUserId || '').slice(0, 120),
      direction: item.direction === 'in' ? 'in' : 'out',
      video: !!item.video,
      outcome: String(item.outcome || 'completed').slice(0, 24),
      isGroup: !!item.isGroup,
      startedAt: Number(item.startedAt) || 0,
      durationSec: Math.max(0, Number(item.durationSec) || 0),
    })),
    aiSettings: {
      provider: String(state.aiSettings.provider || 'ollama'),
      baseUrl: String(state.aiSettings.baseUrl || 'http://localhost:11434/v1'),
      apiKey: String(state.aiSettings.apiKey || ''),
      model: String(state.aiSettings.model || 'llama3.2'),
      style: String(state.aiSettings.style || 'default'),
    },
    customPacks: (state.customPacks || []).filter((pack) => pack && pack.id &&
      (pack.kind === 'gif' || pack.kind === 'sticker')).map((pack) => ({
        id: pack.id,
        name: String(pack.name || '').slice(0, 60),
        kind: pack.kind,
        items: (pack.items || []).slice(0, 100).map((item) => ({
          id: item.id,
          fileName: item.fileName || '',
          contentType: item.contentType || 'image/png',
          size: Number(item.size) || 0,
          key: item.key,
          nonce: item.nonce,
          tag: item.tag,
        })),
      })),
    scheduledSpacePosts: (state.scheduledSpacePosts || []).filter((post) =>
      post && typeof post.id === 'string' && typeof post.spaceId === 'string' &&
      post.cipher && typeof post.cipher.ciphertext === 'string').slice(0, 200).map((post) => ({
        id: post.id,
        spaceId: post.spaceId,
        topicId: post.topicId || null,
        sendAtUnixMs: Number(post.sendAtUnixMs) || 0,
        preview: String(post.preview || '').slice(0, 120),
        cipher: post.cipher,
      })),
    outbox: state.outbox.slice(-200).map((item) => ({
      id: item.id,
      conversationKey: item.conversationKey,
      text: item.text,
      sentAt: item.sentAt,
      payload: item.payload,
    })),
  };
}

function saveCacheSoon() {
  if (!state.cacheKey || !state.cacheDataKey) return;
  clearTimeout(state.saveTimer);
  state.saveTimer = setTimeout(() => { saveCacheNow().catch(() => {}); }, 250);
}

async function saveCacheNow() {
  if (!state.cacheKey || !state.cacheDataKey) return;
  clearTimeout(state.saveTimer);
  try {
    const payload = await SC.encryptCacheObject(state.cacheKey, cacheSnapshot());
    localStorage.setItem(state.cacheDataKey, payload);
  } catch {
    // Квота или приватный режим — история просто не сохранится.
  }
}

// ---------- Connection / profiles ----------
function setConnectionBadge(text, cls) {
  const badge = $('connBadge');
  badge.textContent = text;
  badge.className = 'conn-badge ' + cls;
}

function ensureProfileCache(profile) {
  const clean = sanitizeProfile(profile);
  const key = keyOf(clean.username);
  if (!key) return clean;
  const merged = mergeProfileFields(state.profiles.get(key) || {}, clean);
  state.profiles.set(key, merged);
  return merged;
}

function ensureConversation(profile, updateProfile = true) {
  const clean = ensureProfileCache(profile);
  const key = keyOf(clean.username);
  let conv = state.conversations.get(key);
  if (!conv) {
    conv = {
      key,
      profile: clean,
      messages: [],
      unread: 0,
      lastAt: 0,
      archived: false,
      pinned: false,
      muted: false,
      favorite: false,
      alias: '',
      note: '',
      aliasUpdatedAt: 0,
      noteUpdatedAt: 0,
      favoriteUpdatedAt: 0,
      pinnedUpdatedAt: 0,
      hidden: false,
    };
    state.conversations.set(key, conv);
  } else if (updateProfile) {
    conv.profile = mergeProfileFields(conv.profile, clean);
    state.profiles.set(key, conv.profile);
  }
  return conv;
}

async function fetchProfile(username) {
  const profile = await api('/api/users/' + encodeURIComponent(username));
  return ensureProfileCache(profile);
}

async function ensureProfile(username) {
  const key = keyOf(username);
  const cached = state.profiles.get(key);
  if (cached) return cached;
  return fetchProfile(username);
}

async function loadContacts() {
  const contacts = await api('/api/users/contacts');
  if (!Array.isArray(contacts)) return;
  for (const contact of contacts) {
    if (!contact || !contact.username) continue;
    ensureConversation(contact, true);
  }
}

async function connectHub() {
  if (!window.signalR) throw new Error('Библиотека SignalR не загружена.');
  const connection = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/chat', { accessTokenFactory: () => state.token })
    .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
    .configureLogging(signalR.LogLevel.Error)
    .build();
  state.hub = connection;
  state.incomingReady = new Promise((resolve) => { state.resolveIncomingReady = resolve; });

  connection.on('ReceiveEnvelope', (envelope) => {
    state.incomingQueue = state.incomingQueue
      .then(async () => {
        if (state.incomingReady) await state.incomingReady;
        await handleIncomingEnvelope(envelope);
      })
      .catch(() => {});
  });

  connection.on('PrivateMessageDeleted', (messageId) => {
    queueMicrotask(() => handleMessageDeleted(messageId));
  });

  connection.on('Typing', (username, activity) => {
    if (state.activeKey && keyOf(username) === state.activeKey && activity !== 'stopped') {
      const indicator = $('typingIndicator');
      indicator.textContent = `${username} печатает…`;
      indicator.hidden = false;
      clearTimeout(state.typingHideTimer);
      state.typingHideTimer = setTimeout(() => { indicator.hidden = true; }, 3500);
    }
  });

  connection.on('SyncAvailable', () => {
    scheduleHistorySync(900);
    scheduleSyncEvents(350);
    scheduleContactMetaSync(1000);
  });
  connection.on('ProfileUpdated', (profile) => {
    if (!profile || !profile.username) return;
    const clean = ensureProfileCache(profile);
    const key = keyOf(clean.username);
    if (state.user && key === keyOf(state.user.username)) {
      state.user = mergeProfileFields(state.user, clean);
      renderSelf();
    }
    const conv = state.conversations.get(key);
    if (conv) {
      conv.profile = mergeProfileFields(conv.profile, clean);
      state.profiles.set(key, conv.profile);
      renderConversations();
      if (state.activeKey === key) {
        fillAvatar($('chatAvatar'), displayName(conv.profile), conv.profile);
        $('chatName').textContent = displayName(conv.profile);
      }
    }
  });
  connection.on('SpaceMessage', (message) => { enqueueSpaceMessage(message).catch(() => {}); });
  connection.on('SpaceMessageUpdated', (message) => { enqueueSpaceMessage(message, true).catch(() => {}); });
  connection.on('SpaceMessageDeleted', (spaceId, messageId) => handleSpaceMessageDeleted(spaceId, messageId));
  connection.on('SpaceUpdated', (space) => {
    if (!space || !space.id) return;
    upsertSpace(space);
    renderSpaces();
    renderStoriesBar();
    if (state.activeSpaceId === space.id) {
      fillSpaceHeader(state.spaces.get(space.id));
      renderSpaceToolbar();
      if (!$('spaceManageOverlay').hidden && state.spaceManageSpaceId === space.id) {
        renderSpaceManageBody().catch(() => {});
      }
    }
  });
  connection.on('SpaceAdded', (space) => {
    if (!space || !space.id) return;
    upsertSpace(space);
    state.spaceKeys.delete(space.id);
    state.spaceTopics.delete(space.id);
    renderSpaces();
    renderStoriesBar();
    if (state.activeSpaceId === space.id) {
      fillSpaceHeader(state.spaces.get(space.id));
      loadSpaceMessages(space.id, state.activeTopicId || null).catch(() => {});
      ensureSpaceTopics(space.id, true).catch(() => {});
    }
  });
  connection.on('SpaceKeyRotated', (spaceId) => {
    if (!spaceId) return;
    state.spaceKeys.delete(spaceId);
    if (state.activeSpaceId === spaceId) loadSpaceMessages(spaceId, state.activeTopicId || null).catch(() => {});
  });
  connection.on('SpaceMemberNeedKey', (spaceId, userId, username) => {
    if (!spaceId || !userId || userId === state.user.id) return;
    if (state.spaceKeys.has(spaceId)) {
      provideSpaceKey(spaceId, userId, username).catch(() => {});
      return;
    }
    const targetSpace = state.spaces.get(spaceId);
    if (!isSpaceAdmin(targetSpace)) return;
    ensureSpaceKey(spaceId)
      .then((key) => { if (key) return provideSpaceKey(spaceId, userId, username); })
      .catch(() => {});
  });
  connection.on('TopicCreated', (topic) => {
    const clean = upsertSpaceTopic(topic);
    if (clean && state.activeSpaceId === clean.spaceId && state.spaceTopicsOpen) renderSpaceTopicsPanel();
  });
  connection.on('TopicUpdated', (topic) => {
    const clean = upsertSpaceTopic(topic);
    if (!clean) return;
    if (state.activeSpaceId === clean.spaceId) {
      if (state.activeTopicId === clean.id) {
        fillSpaceHeader(state.spaces.get(clean.spaceId));
        updateSpaceComposerState();
        renderMessages();
      }
      if (state.spaceTopicsOpen) renderSpaceTopicsPanel();
    }
  });
  connection.on('TopicDeleted', (spaceId, topicId) => {
    if (!spaceId || !topicId) return;
    upsertSpaceTopic({ id: topicId, spaceId }, true);
    if (state.activeSpaceId === spaceId) {
      if (state.activeTopicId === topicId) selectSpaceTopic(spaceId, null).catch(() => {});
      else if (state.spaceTopicsOpen) renderSpaceTopicsPanel();
    }
  });
  connection.on('JoinRequestReceived', (spaceId) => {
    showToast('Новая заявка на вступление в пространство', 'ok', 2400);
    if (!$('spaceManageOverlay').hidden && state.spaceManageSpaceId === spaceId) {
      renderSpaceManageBody().catch(() => {});
    }
  });
  connection.on('SpaceMessagesViewed', (spaceId, viewerId, ids) => {
    if (!spaceId || !viewerId || viewerId === state.user.id || !Array.isArray(ids) || ids.length === 0) return;
    const list = state.spaceMessages.get(spaceId);
    if (!list) return;
    let changed = false;
    for (const msg of list) {
      if (!msg || !ids.includes(msg.id)) continue;
      const dedupeKey = `${spaceId}|${viewerId}|${msg.id}`;
      if (state.spaceSeenViewers.has(dedupeKey)) continue;
      state.spaceSeenViewers.add(dedupeKey);
      msg.viewCount = (Number(msg.viewCount) || 0) + 1;
      changed = true;
    }
    if (changed && state.activeSpaceId === spaceId) renderMessages();
  });
  connection.on('CallSignal', (fromUserId, fromUsername, signal) => {
    callHandleSignal(fromUserId, fromUsername, signal).catch((err) => console.error('call signal handle failed', err && err.message ? err.message : err));
  });
  connection.on('JoinRequestResolved', (spaceId, approved, spaceName) => {
    const label = spaceName || 'Пространство';
    showToast(approved
      ? `Заявка принята: «${label}»`
      : `Заявка отклонена: «${label}»`, approved ? 'ok' : 'error', 2900);
    loadSpaces().catch(() => {});
    if (approved && spaceId) {
      setTimeout(() => { distributeSpaceKeys(spaceId).catch(() => {}); }, 900);
    }
  });
  connection.on('MessagesRead', (ids) => updateMessageStatus(ids, 'прочитано'));
  connection.on('MessagesDelivered', (ids) => updateMessageStatus(ids, 'доставлено'));

  connection.onreconnecting(() => setConnectionBadge('Переподключение…', 'reconnecting'));
  connection.onreconnected(async () => {
    setConnectionBadge('Онлайн', 'online');
    try { await loadContacts(); renderConversations(); } catch { /* ignore */ }
    try { await connection.invoke('SyncSpaceGroups'); await loadSpaces(); } catch { /* ignore */ }
    applyPresenceSetting();
    callUpdateHeaderButtons();
    flushOutbox().catch(() => {});
    flushScheduledSpacePosts().catch(() => {});
    flushScheduledPrivateMessages().catch(() => {});
    if (state.activeSpaceId) loadSpaceMessages(state.activeSpaceId, state.activeTopicId || null).catch(() => {});
    scheduleContactMetaSync(700);
    scheduleHistorySync(300);
    scheduleSyncEvents(200);
  });
  connection.onclose(() => setConnectionBadge('Нет связи', 'offline'));

  try {
    await connection.start();
    setConnectionBadge('Онлайн', 'online');
    try { await connection.invoke('SyncSpaceGroups'); } catch { /* ignore */ }
  } catch {
    setConnectionBadge('Нет связи', 'offline');
    throw new Error('Не удалось подключиться к серверу сообщений.');
  } finally {
    if (state.resolveIncomingReady) {
      state.resolveIncomingReady();
      state.resolveIncomingReady = null;
    }
  }
}

function formatPayloadText(payload) {
  const kind = String(payload.kind || 'text');
  const caption = (payload.caption || '').trim();
  if (kind === 'sticker') return String(payload.text || '');
  if (kind === 'poll') {
    const poll = parsePollData(payload.text);
    if (poll) return (poll.isQuiz ? '🧠 Викторина: ' : '📊 Опрос: ') + poll.question;
    return '📊 Опрос';
  }
  if (kind === 'pollvote') return 'Голос в опросе';
  if (kind === 'text') return String(payload.text || '');
  if (kind === 'image') return '📷 Фото' + (caption ? '\n' + caption : '');
  if (kind === 'voice') return '🎤 Голосовое сообщение';
  if (kind === 'video' || kind === 'videocircle') return '🎬 Видео' + (caption ? '\n' + caption : '');
  if (kind === 'file') {
    const name = payload.media && payload.media.fileName ? payload.media.fileName : 'Файл';
    return '📎 ' + name + (caption ? '\n' + caption : '');
  }
  return String(payload.text || '[Сообщение]');
}

function formatStoredMessageText(msg) {
  const kind = String(msg.kind || 'text');
  const caption = String(msg.caption || '').trim();
  const fileName = String(msg.fileName || '').trim();
  if (kind === 'sticker') return String(msg.text || msg.editedText || '');
  if (kind === 'image') return '📷 Фото' + (caption ? '\n' + caption : '');
  if (kind === 'voice') return '🎤 Голосовое сообщение';
  if (kind === 'video' || kind === 'videocircle') return '🎬 Видео' + (caption ? '\n' + caption : '');
  if (kind === 'file') return '📎 ' + (fileName || 'Файл') + (caption ? '\n' + caption : '');
  if (kind === 'poll') {
    const poll = parsePollData(msg.text || msg.editedText || '');
    return poll ? (poll.isQuiz ? '🧠 Викторина: ' : '📊 Опрос: ') + poll.question : '📊 Опрос';
  }
  if (kind === 'pollvote') return 'Голос в опросе';
  if (kind === 'call') return '📞 Звонок';
  return String(msg.text || msg.editedText || '');
}

function archiveStatusCode(msg) {
  const raw = String(msg.deliveryStatus || msg.status || '').toLowerCase();
  if (raw.includes('проч') || raw.includes('read')) return 'прочитано';
  if (raw.includes('отправ') || raw.includes('sent')) return 'отправлено';
  return 'доставлено';
}

function updateMessageStatus(ids, status) {
  if (!Array.isArray(ids) || ids.length === 0) return;
  const wanted = new Set(ids);
  let changed = false;
  for (const conv of state.conversations.values()) {
    for (const msg of conv.messages) {
      if (msg.outgoing && wanted.has(msg.id) && msg.status !== status) {
        msg.status = status;
        changed = true;
      }
    }
  }
  if (changed) {
    saveCacheSoon();
    if (state.activeKey) renderMessages();
  }
}

function mergeArchive(archive, applyMeta = true) {
  if (!archive || !Array.isArray(archive.conversations) || !state.user) return false;
  if (archive.username && keyOf(archive.username) !== keyOf(state.user.username)) return false;
  let changed = false;
  if (applyMeta && (Array.isArray(archive.chatFolders) || Array.isArray(archive.folders))) {
    const folders = sanitizeFolders(archive.chatFolders || archive.folders || []);
    if (JSON.stringify(folders) !== JSON.stringify(state.folders)) {
      state.folders = folders;
      changed = true;
      renderFolderTabs();
    }
  }
  for (const item of archive.conversations) {
    if (!item || !item.username) continue;
    const username = String(item.username).trim();
    if (!username || keyOf(username) === keyOf(state.user.username) ||
        keyOf(username) === keyOf(SELF_CHAT_USERNAME)) continue;
    const incomingProfile = sanitizeProfile({
      id: item.userId,
      username,
      nickname: item.nickname,
      tag: item.tag,
      encryptionPublicKey: item.encryptionPublicKey,
      signingPublicKey: item.signingPublicKey,
      fingerprint: item.fingerprint,
      avatarBase64: item.avatarBase64,
    });
    const conv = ensureConversation(incomingProfile, true);
    if (applyMeta) {
      const nextMeta = {
        archived: item.isArchived === undefined ? !!conv.archived : !!item.isArchived,
        pinned: item.isPinned === undefined ? !!conv.pinned : !!item.isPinned,
        muted: item.isMuted === undefined ? !!conv.muted : !!item.isMuted,
        favorite: item.isFavorite === undefined ? !!conv.favorite : !!item.isFavorite,
      };
      for (const [field, value] of Object.entries(nextMeta)) {
        if (!!conv[field] !== value) {
          conv[field] = value;
          changed = true;
        }
      }
    }
    const existingIds = new Set(conv.messages.map((m) => m.id));
    const incoming = [];
    for (const raw of (item.messages || [])) {
      if (!raw || !raw.id || raw.isDraft) continue;
      if (isStoryProtocolText(raw.text)) continue;
      const existingMsg = conv.messages.find((m) => m.id === raw.id);
      if (existingMsg) {
        let touched = false;
        const storedMedia = mapArchiveMedia(raw);
        if (storedMedia && !existingMsg.media) {
          existingMsg.media = storedMedia;
          existingMsg.kind = raw.kind || existingMsg.kind;
          existingMsg.text = formatStoredMessageText(raw);
          if (raw.caption) existingMsg.caption = String(raw.caption);
          touched = true;
        }
        if (!existingMsg.rawText && raw.text) { existingMsg.rawText = String(raw.text); touched = true; }
        if (raw.caption && !existingMsg.caption) { existingMsg.caption = String(raw.caption); touched = true; }
        if (raw.albumId && !existingMsg.albumId) {
          existingMsg.albumId = String(raw.albumId);
          existingMsg.albumIndex = Number(raw.albumIndex) || 0;
          existingMsg.albumCount = Number(raw.albumCount) || 0;
          touched = true;
        }
        if (raw.isEdited) {
          const editedText = String(raw.editedText || raw.text || '').trim();
          if (editedText && (existingMsg.rawText !== editedText || !existingMsg.edited)) {
            existingMsg.rawText = editedText;
            existingMsg.text = editedText;
            existingMsg.edited = true;
            touched = true;
          }
        }
        const storedReactions = parseReactions(raw.reactionsJson);
        if (storedReactions.length && !(existingMsg.reactions || []).length) {
          existingMsg.reactions = storedReactions;
          touched = true;
        }
        if (touched) changed = true;
        continue;
      }
      if (existingIds.has(raw.id)) continue;
      const sentAt = Number(raw.sentAtUnixMs) || 0;
      if (!sentAt) continue;
      const outgoing = !!raw.isMine;
      const message = {
        id: raw.id,
        text: formatStoredMessageText(raw),
        rawText: String(raw.text || ''),
        kind: raw.kind || 'text',
        sentAt,
        outgoing,
        status: outgoing ? archiveStatusCode(raw) : '',
        reactions: parseReactions(raw.reactionsJson),
        edited: !!raw.isEdited,
      };
      const media = mapArchiveMedia(raw);
      if (media) message.media = media;
      if (raw.caption) message.caption = String(raw.caption);
      if (raw.replyToText) message.replyToText = String(raw.replyToText);
      if (raw.replyToSender) message.replyToSender = String(raw.replyToSender);
      if (raw.albumId) {
        message.albumId = String(raw.albumId);
        message.albumIndex = Number(raw.albumIndex) || 0;
        message.albumCount = Number(raw.albumCount) || 0;
      }
      incoming.push(message);
      existingIds.add(raw.id);
    }
    if (incoming.length > 0) {
      conv.messages.push(...incoming);
      conv.messages.sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
      changed = true;
    }
    const maxAt = conv.messages.reduce((max, m) => Math.max(max, m.sentAt || 0), conv.lastAt || 0);
    if (maxAt > (conv.lastAt || 0)) {
      conv.lastAt = maxAt;
      changed = true;
    }
    state.profiles.set(conv.key, conv.profile);
    changed = true;
  }
  if (changed) {
    saveCacheSoon();
    renderConversations();
    refreshCallChatIfOpen();
    if (state.activeKey) renderMessages();
  }
  return changed;
}

async function syncHistoryFromServer() {
  if (!state.token || !state.identity || !state.user) return;
  if (state.syncingHistory) {
    state.syncAgain = true;
    return;
  }
  state.syncingHistory = true;
  const archiveVersionAtStart = state.archiveVersion;
  try {
    const bytes = await api('/api/users/me/history/sync', { bytes: true });
    if (!bytes || bytes.length === 0 || bytes.length > 32 * 1024 * 1024) return;
    const payload = new TextDecoder().decode(bytes);
    const json = await SC.decryptSyncText(state.identity, state.user.username, payload);
    const archive = JSON.parse(json);
    mergeArchive(archive, !state.archivePending && state.archiveVersion === archiveVersionAtStart);
  } catch {
    // История — не критичный для входа ресурс; повторим по событию SyncAvailable.
  } finally {
    state.syncingHistory = false;
    if (state.syncAgain) {
      state.syncAgain = false;
      setTimeout(() => { syncHistoryFromServer(); }, 700);
    }
  }
}

function scheduleHistorySync(delay = 900) {
  clearTimeout(state.historySyncTimer);
  state.historySyncTimer = setTimeout(() => { syncHistoryFromServer(); }, delay);
}

function syncCursorKey() {
  return 'scweb.sync.cursor.' + keyOf(state.user ? state.user.username : '');
}

function readSyncCursor() {
  try {
    const raw = localStorage.getItem(syncCursorKey());
    const value = Number(raw);
    return Number.isFinite(value) && value > 0 ? Math.floor(value) : 0;
  } catch {
    return 0;
  }
}

function writeSyncCursor(cursor) {
  try { localStorage.setItem(syncCursorKey(), String(cursor)); } catch { /* ignore */ }
}

async function processOutgoingSyncEvent(evt) {
  const selfCopy = JSON.parse(evt.payload);
  if (!selfCopy || typeof selfCopy !== 'object') return;
  if (selfCopy.senderId !== state.user.id || selfCopy.recipientId !== state.user.id) return;
  const payload = await SC.decryptEnvelope(selfCopy, state.identity, state.identity.signingPublicKey);
  if (isStoryProtocolText(payload && payload.text)) {
    recordStoryProtocol(payload.text, state.user.username, selfCopy.id, selfCopy.sentAtUnixMs);
    return;
  }
  const peerUsername = String(payload.syncPeerUsername || '').trim();
  const peerUserId = String(payload.syncPeerUserId || '').trim();
  if (!peerUsername || !peerUserId ||
      peerUserId === state.user.id || keyOf(peerUsername) === keyOf(state.user.username) ||
      peerUsername === 'Избранное') {
    return;
  }
  let profile = state.profiles.get(keyOf(peerUsername));
  if (!profile || profile.id !== peerUserId) {
    profile = await fetchProfile(peerUsername);
  }
  if (profile.id !== peerUserId) return;
  if (state.blocked.has(keyOf(profile.username))) return;
  const conv = ensureConversation(profile, true);
  const existing = conv.messages.find((item) => item.id === selfCopy.id);
  if (existing) {
    if (applyPayloadUpdate(existing, payload)) {
      saveCacheSoon();
      renderConversations();
      refreshCallChatIfOpen();
      if (state.activeKey === conv.key) renderMessages();
    }
    return;
  }
  const sentAt = Number(selfCopy.sentAtUnixMs) || Number(payload.sentAtUnixMs) || Number(evt.createdAtUnixMs) || Date.now();
  const media = mapPayloadMedia(payload.media);
  const message = {
    id: selfCopy.id,
    text: formatPayloadText(payload),
    rawText: String(payload.text || ''),
    kind: payload.kind || 'text',
    sentAt,
    outgoing: true,
    status: 'доставлено',
    caption: payload.caption ? String(payload.caption) : '',
    reactions: normalizeReactions(payload.reactions),
    edited: !!payload.isEdited,
    media,
  };
  if (payload.replyToText) message.replyToText = String(payload.replyToText);
  if (payload.replyToSender) message.replyToSender = String(payload.replyToSender);
  if (payload.albumId) {
    message.albumId = String(payload.albumId);
    message.albumIndex = Number(payload.albumIndex) || 0;
    message.albumCount = Number(payload.albumCount) || 0;
  }
  conv.messages.push(message);
  conv.messages.sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
  conv.lastAt = Math.max(conv.lastAt || 0, sentAt);
  state.profiles.set(conv.key, conv.profile);
  saveCacheSoon();
  renderConversations();
  if (state.activeKey === conv.key) renderMessages();
}

async function processSyncEvent(evt) {
  if (!evt || typeof evt !== 'object') return;
  if (evt.kind === 'incoming') {
    const envelope = JSON.parse(evt.payload);
    if (envelope && envelope.recipientId === state.user.id) {
      await handleIncomingEnvelope(envelope);
    }
    return;
  }
  if (evt.kind === 'outgoing') {
    await processOutgoingSyncEvent(evt);
  }
}

async function syncEventsFromServer() {
  if (!state.token || !state.identity || !state.user) return;
  if (state.syncingEvents) {
    state.syncEventsAgain = true;
    return;
  }
  state.syncingEvents = true;
  let cursor = readSyncCursor();
  try {
    for (let page = 0; page < 1000; page++) {
      if (!state.token) break;
      const response = await api(`/api/sync/events?afterSeq=${cursor}&limit=200`);
      if (!response) break;
      const events = Array.isArray(response.events) ? response.events.slice().sort((a, b) => a.seq - b.seq) : [];
      if (events.length === 0) {
        const latest = Number(response.latestSeq) || 0;
        if (latest > cursor) {
          cursor = latest;
          writeSyncCursor(cursor);
        }
        break;
      }
      let processedSeq = cursor;
      for (const evt of events) {
        try {
          await processSyncEvent(evt);
          if (evt.seq > processedSeq) processedSeq = evt.seq;
        } catch {
          if (processedSeq > cursor) {
            cursor = processedSeq;
            writeSyncCursor(cursor);
          }
          state.syncEventsAgain = true;
          return;
        }
      }
      if (processedSeq > cursor) {
        cursor = processedSeq;
        writeSyncCursor(cursor);
      }
      if (!response.hasMore || processedSeq <= cursor - 1) break;
      if (processedSeq === cursor && events.length < 200) break;
    }
  } catch {
    // Сеть недоступна — повторим при следующем SyncAvailable или по таймеру.
  } finally {
    state.syncingEvents = false;
    if (state.syncEventsAgain) {
      state.syncEventsAgain = false;
      scheduleSyncEvents(800);
    }
  }
}

function scheduleSyncEvents(delay = 500) {
  clearTimeout(state.syncEventsTimer);
  state.syncEventsTimer = setTimeout(() => { syncEventsFromServer(); }, delay);
}

async function handleIncomingEnvelope(envelope) {
  if (!envelope || !state.user || !state.identity) return;
  if (envelope.recipientId !== state.user.id || envelope.recipientUsername !== state.user.username) return;

  let profile;
  try {
    profile = await ensureProfile(envelope.senderUsername);
  } catch {
    return;
  }
  if (!profile || profile.id !== envelope.senderId) return;
  if (state.blocked.has(keyOf(profile.username))) {
    ackMessages([envelope.id]);
    return;
  }

  let payload;
  try {
    payload = await SC.decryptEnvelope(envelope, state.identity, profile.signingPublicKey);
  } catch {
    showToast('Не удалось проверить или расшифровать входящее сообщение.', 'error');
    return;
  }
  if (isStoryProtocolText(payload && payload.text)) {
    recordStoryProtocol(payload.text, envelope.senderUsername, envelope.id, envelope.sentAtUnixMs);
    ackMessages([envelope.id]);
    return;
  }

  const conv = ensureConversation(profile, false);
  const existing = conv.messages.find((m) => m.id === envelope.id);
  if (existing) {
    if (applyPayloadUpdate(existing, payload)) {
      saveCacheSoon();
      renderConversations();
      if (state.activeKey === conv.key) renderMessages();
    }
    ackMessages([envelope.id]);
    return;
  }

  const sentAt = Number(envelope.sentAtUnixMs) || Number(payload.sentAtUnixMs) || Date.now();
  const media = mapPayloadMedia(payload.media);
  const msg = {
    id: envelope.id,
    text: formatPayloadText(payload),
    rawText: String(payload.text || ''),
    kind: payload.kind || 'text',
    sentAt,
    outgoing: false,
    caption: payload.caption ? String(payload.caption) : '',
    reactions: normalizeReactions(payload.reactions),
    edited: false,
    media,
    isOnce: !!payload.isOnce,
  };
  if (payload.replyToText) msg.replyToText = String(payload.replyToText);
  if (payload.replyToSender) msg.replyToSender = String(payload.replyToSender);
  if (payload.albumId) {
    msg.albumId = String(payload.albumId);
    msg.albumIndex = Number(payload.albumIndex) || 0;
    msg.albumCount = Number(payload.albumCount) || 0;
  }
  conv.messages.push(msg);
  conv.lastAt = Math.max(conv.lastAt || 0, sentAt);
  const silent = msg.kind === 'pollvote';
  if (state.activeKey === conv.key) {
    conv.unread = 0;
  } else if (!silent && !conv.hidden) {
    conv.unread = (conv.unread || 0) + 1;
  }
  if (state.hub && state.hub.state === signalR.HubConnectionState.Connected) {
    ackMessages([envelope.id]);
  }
  saveCacheSoon();
  renderConversations();
  refreshCallChatIfOpen();
  if (state.activeKey === conv.key) renderMessages();
  if (!silent) notifyIncoming(conv, msg);
}

function ackMessages(ids) {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  state.hub.invoke('AckMessages', ids).catch(() => {});
}

function handleMessageDeleted(messageId) {
  let changed = false;
  for (const conv of state.conversations.values()) {
    const before = conv.messages.length;
    conv.messages = conv.messages.filter((m) => m.id !== messageId);
    if (conv.messages.length !== before) {
      changed = true;
      conv.lastAt = conv.messages.length ? Math.max(...conv.messages.map((m) => m.sentAt || 0)) : 0;
    }
  }
  if (changed) {
    saveCacheSoon();
    renderConversations();
    if (state.activeKey) renderMessages();
  }
}

// ---------- UI rendering ----------
function renderSelf() {
  if (!state.user) return;
  const nick = (state.user.nickname || '').trim();
  $('selfName').textContent = nick ? `${nick} · @${state.user.username}` : `@${state.user.username}`;
  $('selfFingerprint').textContent = 'Отпечаток: ' + (state.user.fingerprint || '—');
}

function avatarColor(key) {
  const colors = ['#2563eb', '#7c3aed', '#0891b2', '#059669', '#d97706', '#dc2626', '#4f46e5', '#0d9488'];
  let hash = 0;
  for (let i = 0; i < key.length; i++) hash = (hash * 31 + key.charCodeAt(i)) | 0;
  return colors[Math.abs(hash) % colors.length];
}

function avatarDataUrl(base64) {
  if (!base64) return null;
  const data = String(base64).trim();
  if (!data) return null;
  if (data.startsWith('data:image/')) return data;
  if (!/^[A-Za-z0-9+/=\s]+$/.test(data.slice(0, 200))) return null;
  const mime = data.startsWith('/9j/') ? 'image/jpeg' : data.startsWith('UklGR') ? 'image/webp' : 'image/png';
  return `data:${mime};base64,${data}`;
}

function fillAvatar(element, name, profile) {
  element.textContent = '';
  if (profile && keyOf(profile.username) === keyOf(SELF_CHAT_USERNAME)) {
    element.textContent = '⭐';
    element.style.background = 'linear-gradient(135deg, #f59e0b, #7c3aed)';
    return;
  }
  const letter = (name || '?').trim().slice(0, 1).toUpperCase() || '?';
  element.textContent = letter;
  element.style.background = avatarColor(profile && profile.username ? profile.username : (name || '?'));
  const url = profile ? avatarDataUrl(profile.avatarBase64) : null;
  if (url) {
    const img = document.createElement('img');
    img.alt = '';
    img.src = safeMediaUrl(url);
    img.addEventListener('error', () => { img.remove(); });
    element.appendChild(img);
  }
}

function makeAvatar(name, profile = null) {
  const el = document.createElement('div');
  el.className = 'avatar';
  fillAvatar(el, name, profile);
  return el;
}

function formatConvTime(ts) {
  if (!ts) return '';
  const d = new Date(ts);
  const now = new Date();
  const sameDay = d.toDateString() === now.toDateString();
  if (sameDay) return d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
  return d.toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit' });
}

function formatMsgTime(ts) {
  return new Date(ts).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
}

function formatDay(ts) {
  const d = new Date(ts);
  const today = new Date();
  const yesterday = new Date();
  yesterday.setDate(today.getDate() - 1);
  if (d.toDateString() === today.toDateString()) return 'Сегодня';
  if (d.toDateString() === yesterday.toDateString()) return 'Вчера';
  return d.toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit', year: 'numeric' });
}

function sanitizeFolders(list) {
  if (!Array.isArray(list)) return [];
  const reserved = new Set(FIXED_FOLDERS.map((f) => f.label.toLowerCase()));
  const seen = new Set();
  const out = [];
  for (const item of list) {
    if (!item || typeof item.name !== 'string') continue;
    const name = item.name.trim().slice(0, 32);
    if (!name) continue;
    const lower = name.toLowerCase();
    if (reserved.has(lower) || seen.has(lower)) continue;
    const usernames = Array.isArray(item.usernames)
      ? item.usernames.filter((u) => typeof u === 'string' && u.trim()).map((u) => u.trim())
      : [];
    out.push({
      name,
      icon: (typeof item.icon === 'string' && item.icon.trim() ? item.icon.trim() : '📁').slice(0, 4),
      color: typeof item.color === 'string' ? item.color : '',
      usernames,
    });
    seen.add(lower);
  }
  return out;
}

function isSelfConversation(conv) {
  return !!conv && !!conv.profile && keyOf(conv.profile.username) === keyOf(SELF_CHAT_USERNAME);
}

function ensureSelfConversation() {
  if (!state.user) return null;
  const profile = sanitizeProfile({
    id: state.user.id,
    username: SELF_CHAT_USERNAME,
    nickname: SELF_CHAT_USERNAME,
    tag: null,
    encryptionPublicKey: state.user.encryptionPublicKey || (state.identity && state.identity.encryptionPublicKey) || '',
    signingPublicKey: state.user.signingPublicKey || (state.identity && state.identity.signingPublicKey) || '',
    fingerprint: state.user.fingerprint || '',
    avatarBase64: '',
  });
  let conv = state.conversations.get(keyOf(SELF_CHAT_USERNAME));
  if (!conv) {
    conv = ensureConversation(profile, true);
  } else {
    conv.profile = mergeProfileFields(conv.profile, profile);
    state.profiles.set(conv.key, conv.profile);
  }
  conv.selfChat = true;
  conv.archived = false;
  return conv;
}

function getVisibleConversations() {
  const rawAll = Array.from(state.conversations.values());
  const tab = state.folderFilter || 'all';
  const all = tab === 'hidden'
    ? rawAll.filter((conv) => conv.hidden && state.hiddenUnlocked)
    : rawAll.filter((conv) => !conv.hidden);
  let items;
  if (tab === 'archive') {
    items = all.filter((conv) => !!conv.archived);
  } else {
    const regular = all.filter((conv) => !conv.archived);
    if (tab === 'unread') items = regular.filter((conv) => (conv.unread || 0) > 0);
    else if (tab === 'muted') items = regular.filter((conv) => !!conv.muted);
    else if (tab === 'all') items = regular;
    else {
      const folder = state.folders.find((f) => f.name.toLowerCase() === String(tab).toLowerCase());
      if (folder) {
        const members = new Set(folder.usernames.map((u) => keyOf(u)));
        items = regular.filter((conv) => members.has(conv.key));
      } else {
        items = regular;
      }
    }
  }
  return items.sort((a, b) => {
    const pinDiff = (b.pinned ? 1 : 0) - (a.pinned ? 1 : 0);
    if (pinDiff !== 0) return pinDiff;
    const timeDiff = (b.lastAt || 0) - (a.lastAt || 0);
    if (timeDiff !== 0) return timeDiff;
    return (a.profile.username || '').localeCompare(b.profile.username || '');
  });
}

function updateDocumentBadge() {
  let total = 0;
  for (const conv of state.conversations.values()) {
    if (!conv.archived && !conv.hidden) total += Math.max(0, Number(conv.unread) || 0);
  }
  for (const count of state.spaceUnread.values()) total += Math.max(0, Number(count) || 0);
  document.title = (total > 0 ? `(${Math.min(total, 99)}${total > 99 ? '+' : ''}) ` : '') + 'SecureChat Web';
}

function renderFolderTabs() {
  const tabs = $('folderTabs');
  if (!tabs) return;
  tabs.textContent = '';
  const rawAll = Array.from(state.conversations.values());
  const all = rawAll.filter((conv) => !conv.hidden);
  const hiddenCount = rawAll.filter((conv) => conv.hidden).length;
  const regular = all.filter((conv) => !conv.archived);
  const folders = state.folders;
  if (state.folderFilter !== 'all' && state.folderFilter !== 'hidden' &&
      !FIXED_FOLDERS.some((f) => f.id === state.folderFilter) &&
      !folders.some((f) => f.name.toLowerCase() === String(state.folderFilter).toLowerCase())) {
    state.folderFilter = 'all';
  }
  const addTab = (id, label, badge) => {
    const button = makeElement('button', 'folder-tab' + (state.folderFilter === id ? ' active' : ''), label + (badge > 0 ? ' · ' + badge : ''));
    button.type = 'button';
    button.dataset.folderId = id;
    button.addEventListener('click', () => selectFolder(id));
    tabs.appendChild(button);
  };
  addTab('all', 'Все', 0);
  addTab('unread', 'Непрочитанные', regular.filter((conv) => (conv.unread || 0) > 0).length);
  addTab('muted', 'Без звука', regular.filter((conv) => !!conv.muted).length);
  addTab('archive', 'Архив', all.filter((conv) => !!conv.archived).length);
  if (hiddenCount > 0) addTab('hidden', '🙈 Скрытые', hiddenCount);
  for (const folder of folders) {
    const members = new Set(folder.usernames.map((u) => keyOf(u)));
    const badge = regular.filter((conv) => members.has(conv.key) && (conv.unread || 0) > 0).length;
    addTab(folder.name, (folder.icon || '📁') + ' ' + folder.name, badge);
  }
  const manage = makeElement('button', 'folder-tab folder-tab-add', '＋');
  manage.type = 'button';
  manage.title = 'Настроить папки чатов';
  manage.setAttribute('aria-label', 'Настроить папки чатов');
  manage.addEventListener('click', () => openFolderManager());
  tabs.appendChild(manage);
}

function conversationPreviewText(msg) {
  if (!msg) return '';
  if (msg.isOnce) return '🔥 Одноразовое сообщение';
  return (msg.outgoing ? 'Вы: ' + msg.text : msg.text).replace(/\s+/g, ' ');
}

function renderConversations() {
  if (state.dossier && state.dossier.open) scheduleDossierRefresh();
  const list = $('conversationList');
  const empty = $('sidebarEmpty');
  if (!list) return;
  list.textContent = '';
  const items = getVisibleConversations();
  if (empty) {
    empty.hidden = items.length > 0;
    if (!items.length) {
      empty.textContent = '';
      const tab = state.folderFilter || 'all';
      let message = 'Пока нет чатов.';
      if (tab === 'archive') message = 'Архив пуст.';
      else if (tab === 'unread') message = 'Нет непрочитанных чатов.';
      else if (tab === 'muted') message = 'Нет чатов без звука.';
      else if (tab === 'hidden') message = 'Скрытых чатов нет.';
      else if (tab !== 'all') message = 'В этой папке пока нет чатов.';
      empty.appendChild(makeElement('p', null, message));
      if (tab === 'all') {
        empty.appendChild(makeElement('p', null, 'Найдите пользователя по имени или откройте «Избранное», чтобы сохранить заметки и файлы.'));
      }
    }
  }
  for (const conv of items) {
    const item = makeElement('div', 'conv-item' + (conv.key === state.activeKey && !state.activeSpaceId ? ' active' : ''));
    item.setAttribute('role', 'button');
    item.tabIndex = 0;
    const name = conversationName(conv);
    item.appendChild(makeAvatar(name, conv.profile));
    const main = makeElement('div', 'conv-main');
    const nameEl = makeElement('div', 'conv-name');
    let prefix = '';
    if (isSelfConversation(conv)) prefix += '⭐ ';
    if (conv.pinned) prefix += '📌 ';
    if (conv.favorite) prefix += '★ ';
    if (conv.archived) prefix += '🗄 ';
    nameEl.textContent = prefix + name;
    const preview = makeElement('div', 'conv-preview');
    const draft = state.drafts[conv.key];
    let last = null;
    for (let i = conv.messages.length - 1; i >= 0; i -= 1) {
      if (conv.messages[i].kind !== 'pollvote') { last = conv.messages[i]; break; }
    }
    if (state.settings.draftsInList !== false && draft && draft.trim()) {
      preview.textContent = 'Черновик: ' + draft.replace(/\s+/g, ' ');
      preview.classList.add('draft-preview');
    } else if (last) {
      const blockedPrefix = state.blocked.has(conv.key) ? '🚫 ' : '';
      preview.textContent = blockedPrefix + (conv.muted ? '🔇 ' : '') + conversationPreviewText(last);
    } else {
      preview.textContent = isSelfConversation(conv) ? 'Заметки и сохранённые сообщения' : 'Нет сообщений';
    }
    main.appendChild(nameEl);
    main.appendChild(preview);
    item.appendChild(main);
    const meta = makeElement('div', 'conv-meta');
    const time = makeElement('span', 'conv-time', formatConvTime(conv.lastAt));
    meta.appendChild(time);
    if (conv.unread > 0) {
      meta.appendChild(makeElement('span', 'unread', String(Math.min(conv.unread, 99))));
    }
    const menuBtn = makeElement('button', 'conv-menu-btn', '⋯');
    menuBtn.type = 'button';
    menuBtn.title = 'Действия с чатом';
    menuBtn.setAttribute('aria-label', 'Действия с чатом');
    menuBtn.addEventListener('click', (event) => {
      event.stopPropagation();
      openConversationMenu(conv, menuBtn);
    });
    meta.appendChild(menuBtn);
    item.appendChild(meta);
    item.addEventListener('click', () => openConversation(conv.key));
    item.addEventListener('keydown', (event) => {
      if (event.target !== item) return;
      if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        openConversation(conv.key);
      }
    });
    list.appendChild(item);
  }
  renderFolderTabs();
  updateDocumentBadge();
}

function selectFolder(id) {
  if (id === 'hidden') {
    if (!state.hiddenUnlocked) {
      promptUnlockHiddenChats().then((ok) => {
        if (!ok) return;
        state.hiddenUnlocked = true;
        selectFolder('hidden');
      }).catch(() => {});
      return;
    }
  } else if (state.folderFilter === 'hidden') {
    state.hiddenUnlocked = false;
    if (state.activeKey && state.conversations.get(state.activeKey)?.hidden) {
      state.activeKey = null;
      document.body.classList.remove('chat-open');
      $('chatView').hidden = true;
      $('emptyState').hidden = false;
    }
  }
  state.folderFilter = id || 'all';
  try { localStorage.setItem('scweb.folder.filter', state.folderFilter === 'hidden' ? 'all' : state.folderFilter); } catch { /* ignore */ }
  renderFolderTabs();
  renderConversations();
}

function scheduleArchiveUpload() {
  state.archiveVersion = (Number(state.archiveVersion) || 0) + 1;
  state.archivePending = true;
  clearTimeout(state.archiveUploadTimer);
  state.archiveUploadTimer = setTimeout(() => { uploadArchiveMetadata().catch(() => {}); }, 800);
}

async function uploadArchiveMetadata() {
  if (!state.token || !state.identity || !state.user) return;
  if (state.archiveUploading) {
    state.archiveUploadAgain = true;
    return;
  }
  state.archiveUploading = true;
  const version = state.archiveVersion;
  let failed = false;
  try {
    let archive = null;
    try {
      const bytes = await api('/api/users/me/history/sync', { bytes: true });
      if (bytes && bytes.length > 0 && bytes.length <= 32 * 1024 * 1024) {
        const text = new TextDecoder().decode(bytes);
        if (text) {
          archive = JSON.parse(await SC.decryptSyncText(state.identity, state.user.username, text));
        }
      }
    } catch { /* создадим новый архив */ }
    if (!archive || typeof archive !== 'object') archive = {};
    if (!Array.isArray(archive.conversations)) archive.conversations = [];
    archive.schemaVersion = archive.schemaVersion || 1;
    archive.username = state.user.username;
    archive.createdAtUnixMs = Date.now();
    archive.appVersion = APP_VERSION;
    if (!Array.isArray(archive.spaceMessages)) archive.spaceMessages = [];
    if (!archive.spaceTopicLastRead || typeof archive.spaceTopicLastRead !== 'object') archive.spaceTopicLastRead = {};
    if (!Array.isArray(archive.spaceMutedIds)) archive.spaceMutedIds = [];
    if (!Array.isArray(archive.spacePinnedIds)) archive.spacePinnedIds = [];
    for (const conv of state.conversations.values()) {
      if (isSelfConversation(conv)) continue;
      let item = archive.conversations.find((entry) => entry && keyOf(entry.username) === conv.key);
      if (!item) {
        item = {
          userId: conv.profile.id || '',
          username: conv.profile.username,
          nickname: conv.profile.nickname || '',
          tag: conv.profile.tag || conv.profile.username || '',
          encryptionPublicKey: conv.profile.encryptionPublicKey || '',
          signingPublicKey: conv.profile.signingPublicKey || '',
          fingerprint: conv.profile.fingerprint || '',
          avatarBase64: conv.profile.avatarBase64 || '',
          messages: [],
        };
        archive.conversations.push(item);
      }
      item.userId = item.userId || conv.profile.id || '';
      item.username = item.username || conv.profile.username;
      if (conv.profile.nickname) item.nickname = conv.profile.nickname;
      if (conv.profile.tag) item.tag = conv.profile.tag;
      if (conv.profile.encryptionPublicKey) item.encryptionPublicKey = conv.profile.encryptionPublicKey;
      if (conv.profile.signingPublicKey) item.signingPublicKey = conv.profile.signingPublicKey;
      if (conv.profile.fingerprint) item.fingerprint = conv.profile.fingerprint;
      if (!Array.isArray(item.messages)) item.messages = [];
      item.isArchived = !!conv.archived;
      item.isPinned = !!conv.pinned;
      item.isMuted = !!conv.muted;
      item.isFavorite = !!conv.favorite;
    }
    archive.chatFolders = sanitizeFolders(state.folders).map((folder) => ({
      name: folder.name,
      icon: folder.icon || '📁',
      color: folder.color || '',
      usernames: folder.usernames.slice(),
    }));
    const encrypted = await SC.encryptSyncText(state.identity, state.user.username, JSON.stringify(archive));
    const payload = new TextEncoder().encode(encrypted);
    if (payload.length > 32 * 1024 * 1024) throw new Error('Архив слишком большой для синхронизации.');
    const fingerprint = state.user.fingerprint || await SC.fingerprintFromPublicKey(state.identity.signingPublicKey);
    await api('/api/users/me/history/sync', {
      method: 'PUT',
      rawBody: payload,
      contentType: 'application/octet-stream',
      headers: { 'X-Identity-Fingerprint': fingerprint },
    });
  } catch (err) {
    failed = true;
    showToast(err && err.message ? err.message : 'Не удалось сохранить папки и архив на сервере.', 'error', 4500);
  } finally {
    state.archiveUploading = false;
    if (!failed && (state.archiveUploadAgain || version !== state.archiveVersion)) {
      state.archiveUploadAgain = false;
      clearTimeout(state.archiveUploadTimer);
      state.archiveUploadTimer = setTimeout(() => { uploadArchiveMetadata().catch(() => {}); }, 900);
    } else if (!failed && version === state.archiveVersion) {
      state.archivePending = false;
    }
  }
}

function setConversationFlag(conv, field, value) {
  if (!conv) return;
  if (field === 'archived' && isSelfConversation(conv)) {
    showToast('«Избранное» нельзя архивировать.', 'error', 2000);
    return;
  }
  if (field === 'muted' && isSelfConversation(conv)) return;
  conv[field] = !!value;
  const now = Date.now();
  if (field === 'favorite') {
    conv.favoriteUpdatedAt = now;
    scheduleContactMetaUpload();
  } else if (field === 'pinned') {
    conv.pinnedUpdatedAt = now;
    scheduleContactMetaUpload();
  }
  saveCacheSoon();
  scheduleArchiveUpload();
  renderConversations();
  if (state.activeKey === conv.key && !state.activeSpaceId) renderMessages();
  const labels = {
    archived: value ? 'Чат архивирован' : 'Чат разархивирован',
    pinned: value ? 'Чат закреплён' : 'Чат откреплён',
    muted: value ? 'Уведомления отключены' : 'Уведомления включены',
    favorite: value ? 'Контакт добавлен в избранное' : 'Контакт убран из избранного',
  };
  if (labels[field]) showToast(labels[field], 'ok', 1500);
}

function closeConversationMenu() {
  document.querySelectorAll('.conv-menu').forEach((menu) => menu.remove());
}

function openConversationMenu(conv, anchor) {
  closeConversationMenu();
  const menu = makeElement('div', 'conv-menu');
  menu.setAttribute('role', 'menu');
  const add = (label, handler, disabled = false) => {
    const button = makeElement('button', null, label);
    button.type = 'button';
    button.disabled = disabled;
    button.addEventListener('click', (event) => {
      event.stopPropagation();
      closeConversationMenu();
      handler();
    });
    menu.appendChild(button);
  };
  const self = isSelfConversation(conv);
  add(conv.pinned ? '📌 Открепить' : '📌 Закрепить', () => setConversationFlag(conv, 'pinned', !conv.pinned));
  if (!self) {
    add(conv.favorite ? '★ Убрать из избранного' : '☆ В избранное', () => setConversationFlag(conv, 'favorite', !conv.favorite));
    add(conv.muted ? '🔔 Включить звук' : '🔕 Без звука', () => setConversationFlag(conv, 'muted', !conv.muted));
    add(conv.archived ? '📤 Разархивировать' : '📦 В архив', () => setConversationFlag(conv, 'archived', !conv.archived));
    add(conv.hidden ? '🙈 Показать чат' : '🙈 Скрыть чат', () => setConversationHidden(conv, !conv.hidden));
    add('📝 Заметка и имя…', () => openContactMetaEditor(conv));
    add(state.blocked.has(conv.key) ? '✅ Разблокировать' : '🚫 Заблокировать', () => toggleBlockedConversation(conv));
  }
  add('📁 Папки чатов…', () => openFolderManager());
  document.body.appendChild(menu);
  const rect = anchor.getBoundingClientRect();
  const width = menu.offsetWidth || 220;
  const height = menu.offsetHeight || 200;
  menu.style.left = Math.max(8, Math.min(window.innerWidth - width - 8, rect.right - width)) + 'px';
  menu.style.top = Math.max(8, Math.min(window.innerHeight - height - 8, rect.bottom + 4)) + 'px';
}

// ---------- Папки чатов ----------
function openFolderManager(editName = null) {
  if (!state.user) return;
  state.folderEditing = editName ? state.folders.find((f) => f.name.toLowerCase() === String(editName).toLowerCase())?.name || null : null;
  $('folderOverlay').hidden = false;
  renderFolderManager();
}

function closeFolderManager() {
  $('folderOverlay').hidden = true;
  state.folderEditing = null;
}

function renderFolderManager() {
  const list = $('folderList');
  list.textContent = '';
  if (state.folders.length === 0) {
    list.appendChild(makeElement('p', 'settings-hint', 'Пользовательских папок пока нет. Создайте первую ниже.'));
  }
  for (const folder of state.folders) {
    const item = makeElement('div', 'folder-manager-item');
    const title = makeElement('span', null, `${folder.icon || '📁'} ${folder.name} · чатов: ${folder.usernames.length}`);
    const actions = makeElement('span');
    const edit = makeElement('button', null, 'Изменить');
    edit.type = 'button';
    edit.addEventListener('click', () => { state.folderEditing = folder.name; renderFolderManager(); });
    const remove = makeElement('button', 'danger', 'Удалить');
    remove.type = 'button';
    remove.addEventListener('click', () => deleteFolderByName(folder.name));
    actions.appendChild(edit);
    actions.appendChild(remove);
    item.appendChild(title);
    item.appendChild(actions);
    list.appendChild(item);
  }
  const editing = state.folderEditing ? state.folders.find((f) => f.name === state.folderEditing) : null;
  $('folderFormTitle').textContent = editing ? 'Изменить папку' : 'Новая папка';
  $('folderIconInput').value = editing ? (editing.icon || '📁') : '📁';
  $('folderNameInput').value = editing ? editing.name : '';
  $('folderDeleteBtn').hidden = !editing;
  $('folderStatus').textContent = '';
  $('folderStatus').className = 'settings-status';
  const chatList = $('folderChatList');
  chatList.textContent = '';
  const selected = new Set((editing ? editing.usernames : []).map((u) => keyOf(u)));
  const chats = Array.from(state.conversations.values())
    .filter((conv) => !isSelfConversation(conv))
    .sort((a, b) => displayName(a.profile).localeCompare(displayName(b.profile)));
  if (chats.length === 0) {
    chatList.appendChild(makeElement('p', 'settings-hint', 'Нет доступных чатов для добавления.'));
  }
  for (const conv of chats) {
    const label = makeElement('label', 'folder-chat-option');
    const checkbox = document.createElement('input');
    checkbox.type = 'checkbox';
    checkbox.value = conv.profile.username;
    checkbox.checked = selected.has(conv.key);
    const text = makeElement('span', null, displayName(conv.profile) + ' · @' + conv.profile.username);
    label.appendChild(checkbox);
    label.appendChild(text);
    chatList.appendChild(label);
  }
}

function saveFolderFromForm() {
  const name = $('folderNameInput').value.trim();
  const icon = ($('folderIconInput').value.trim() || '📁').slice(0, 4);
  const status = $('folderStatus');
  if (name.length < 1 || name.length > 32) {
    status.className = 'settings-status error';
    status.textContent = 'Название папки: от 1 до 32 символов.';
    return;
  }
  if (FIXED_FOLDERS.some((f) => f.label.toLowerCase() === name.toLowerCase())) {
    status.className = 'settings-status error';
    status.textContent = 'Это имя занято встроенной вкладкой.';
    return;
  }
  const clash = state.folders.find((f) => f.name.toLowerCase() === name.toLowerCase() && f.name !== state.folderEditing);
  if (clash) {
    status.className = 'settings-status error';
    status.textContent = 'Папка с таким названием уже есть.';
    return;
  }
  const usernames = Array.from($('folderChatList').querySelectorAll('input[type="checkbox"]:checked')).map((input) => input.value);
  const original = state.folderEditing;
  const folder = { name, icon, color: '', usernames };
  if (original) {
    const index = state.folders.findIndex((f) => f.name === original);
    if (index >= 0) state.folders[index] = folder;
    else state.folders.push(folder);
    if (String(state.folderFilter).toLowerCase() === original.toLowerCase()) state.folderFilter = name;
  } else {
    state.folders.push(folder);
  }
  state.folderEditing = name;
  saveCacheSoon();
  scheduleArchiveUpload();
  renderFolderTabs();
  renderConversations();
  renderFolderManager();
  $('folderStatus').className = 'settings-status ok';
  $('folderStatus').textContent = 'Папка сохранена.';
  showToast(original ? 'Папка обновлена' : 'Папка создана', 'ok', 1500);
}

function deleteFolderByName(name) {
  const index = state.folders.findIndex((f) => f.name === name);
  if (index < 0) return;
  if (!window.confirm(`Удалить папку «${name}»?`)) return;
  state.folders.splice(index, 1);
  if (state.folderEditing === name) state.folderEditing = null;
  if (String(state.folderFilter).toLowerCase() === String(name).toLowerCase()) state.folderFilter = 'all';
  saveCacheSoon();
  scheduleArchiveUpload();
  renderFolderTabs();
  renderConversations();
  if (!$('folderOverlay').hidden) renderFolderManager();
  showToast('Папка удалена', 'ok', 1500);
}

function notifyIncoming(conv, msg) {
  if (!state.settings.notify || (conv && conv.muted)) return;
  if (conv && (conv.hidden || state.blocked.has(conv.key))) return;
  if (state.activeKey === conv.key && !document.hidden) return;
  if (state.settings.sound) playNotificationSound();
  if (!('Notification' in window) || Notification.permission !== 'granted') return;
  try {
    const body = (state.settings.hideNotificationPreview || msg.isOnce)
      ? (msg.isOnce ? 'Одноразовое сообщение' : 'Новое сообщение')
      : (String(msg.text || '').replace(/\s+/g, ' ').trim().slice(0, 180) || 'Новое сообщение');
    const notification = new Notification(displayName(conv.profile), {
      body,
      tag: 'scweb-' + msg.id,
      icon: '/app/icons/icon-192.png',
      silent: true,
    });
    notification.onclick = () => {
      try { window.focus(); } catch { /* ignore */ }
      notification.close();
      openConversation(conv.key);
    };
  } catch { /* ignore */ }
}

function playNotificationSound() {
  try {
    const AudioCtor = window.AudioContext || window.webkitAudioContext;
    if (!AudioCtor) return;
    if (!state.audioCtx) state.audioCtx = new AudioCtor();
    const ctx = state.audioCtx;
    if (ctx.state === 'suspended') ctx.resume().catch(() => {});
    const now = ctx.currentTime;
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = 'sine';
    osc.frequency.setValueAtTime(880, now);
    osc.frequency.exponentialRampToValueAtTime(660, now + 0.12);
    gain.gain.setValueAtTime(0.0001, now);
    gain.gain.exponentialRampToValueAtTime(0.07, now + 0.01);
    gain.gain.exponentialRampToValueAtTime(0.0001, now + 0.17);
    osc.connect(gain).connect(ctx.destination);
    osc.start(now);
    osc.stop(now + 0.18);
  } catch { /* ignore */ }
}

function formatBytes(bytes) {
  const n = Number(bytes) || 0;
  if (n < 1024) return n + ' Б';
  if (n < 1024 * 1024) return (n / 1024).toFixed(n < 10240 ? 1 : 0) + ' КБ';
  return (n / (1024 * 1024)).toFixed(n < 10 * 1024 * 1024 ? 1 : 0) + ' МБ';
}

function mediaThumbUrl(media) {
  if (!media || !media.thumbnailBase64) return null;
  const mime = media.thumbnailContentType || 'image/jpeg';
  return `data:${mime};base64,${media.thumbnailBase64}`;
}

function setUploadStatus(label, percent, prefix = 'Загрузка') {
  $('uploadLabel').textContent = `${prefix} · ${label}`;
  $('uploadPercent').textContent = Math.round(percent) + '%';
  $('uploadBar').style.width = Math.max(0, Math.min(100, percent)) + '%';
  $('uploadStatus').hidden = false;
}

function hideUploadStatus() {
  $('uploadStatus').hidden = true;
  $('uploadBar').style.width = '0%';
}

async function uploadMediaChunks(mediaId, recipientId, ciphertext, hash, onProgress, spaceId = null) {
  const chunkSize = 1024 * 1024;
  const totalChunks = Math.ceil(ciphertext.length / chunkSize);
  const init = await api(`/api/media/${mediaId}/upload-init`, {
    method: 'POST',
    body: {
      size: ciphertext.length,
      totalChunks,
      hash,
      recipientId: spaceId ? null : recipientId,
      spaceId: spaceId || null,
    },
  });
  const received = new Set((init && init.received) || []);
  let doneBytes = 0;
  for (const index of received) {
    const start = index * chunkSize;
    doneBytes += Math.max(0, Math.min(chunkSize, ciphertext.length - start));
  }
  onProgress(Math.min(95, Math.floor(doneBytes * 95 / Math.max(1, ciphertext.length))));
  for (let i = 0; i < totalChunks; i++) {
    if (received.has(i)) continue;
    const start = i * chunkSize;
    const end = Math.min(ciphertext.length, start + chunkSize);
    const chunk = ciphertext.subarray(start, end);
    await api(`/api/media/${mediaId}/chunks/${i}`, {
      method: 'PUT',
      rawBody: chunk,
      contentType: 'application/octet-stream',
    });
    doneBytes += chunk.length;
    onProgress(Math.min(95, Math.floor(doneBytes * 95 / Math.max(1, ciphertext.length))));
  }
  await api(`/api/media/${mediaId}/upload-complete`, { method: 'POST' });
  onProgress(100);
}

async function makeImageThumbnail(file) {
  try {
    const bitmap = await createImageBitmap(file);
    const maxSide = 320;
    const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height));
    const width = Math.max(1, Math.round(bitmap.width * scale));
    const height = Math.max(1, Math.round(bitmap.height * scale));
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const ctx = canvas.getContext('2d');
    if (!ctx) return { width, height };
    ctx.drawImage(bitmap, 0, 0, width, height);
    if (typeof bitmap.close === 'function') bitmap.close();
    const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.72));
    if (!blob || blob.size > 48 * 1024) return { width, height };
    const bytes = new Uint8Array(await blob.arrayBuffer());
    return { width, height, thumbnailBase64: SC.b64(bytes), thumbnailContentType: 'image/jpeg' };
  } catch {
    return {};
  }
}

function openSelfMediaDb() {
  return new Promise((resolve, reject) => {
    if (!('indexedDB' in window)) {
      reject(new Error('IndexedDB недоступен.'));
      return;
    }
    const request = indexedDB.open('securechat-web-media', 2);
    request.onupgradeneeded = () => {
      const db = request.result;
      if (!db.objectStoreNames.contains('selfMedia')) db.createObjectStore('selfMedia');
      if (!db.objectStoreNames.contains('packFiles')) db.createObjectStore('packFiles');
    };
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error || new Error('Не удалось открыть хранилище.'));
  });
}

async function saveSelfMediaCiphertext(mediaId, ciphertext) {
  const db = await openSelfMediaDb();
  await new Promise((resolve, reject) => {
    const tx = db.transaction('selfMedia', 'readwrite');
    tx.objectStore('selfMedia').put(ciphertext, mediaId);
    tx.oncomplete = () => resolve();
    tx.onerror = () => reject(tx.error || new Error('Не удалось сохранить вложение.'));
    tx.onabort = () => reject(tx.error || new Error('Не удалось сохранить вложение.'));
  });
  db.close();
}

async function loadSelfMediaCiphertext(mediaId) {
  const db = await openSelfMediaDb();
  const value = await new Promise((resolve, reject) => {
    const tx = db.transaction('selfMedia', 'readonly');
    const request = tx.objectStore('selfMedia').get(mediaId);
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error || new Error('Не удалось прочитать вложение.'));
  });
  db.close();
  if (!value) throw new Error('Вложение не найдено в локальном хранилище.');
  return value instanceof Uint8Array ? value : new Uint8Array(value);
}

async function downloadMediaAndDecrypt(media) {
  if (media.local) {
    const ciphertext = await loadSelfMediaCiphertext(media.id);
    const plaintext = await SC.decryptMedia(ciphertext, media.id, media.key, media.nonce, media.tag);
    if (media.size > 0 && plaintext.length !== media.size) {
      throw new Error('Размер локального вложения не совпадает с заявленным.');
    }
    return plaintext;
  }
  const ciphertext = await api('/api/media/' + encodeURIComponent(media.id), { bytes: true });
  if (!ciphertext || ciphertext.length === 0) throw new Error('Вложение недоступно.');
  const plaintext = await SC.decryptMedia(ciphertext, media.id, media.key, media.nonce, media.tag);
  if (media.size > 0 && plaintext.length !== media.size) {
    throw new Error('Размер вложения не совпадает с заявленным.');
  }
  return plaintext;
}

async function ensureMediaLoaded(message, triggerDownload = false) {
  const media = message.media;
  if (!media) return;
  let url = state.mediaUrls.get(media.id);
  if (!url) {
    if (state.mediaLoading.has(media.id)) return;
    state.mediaLoading.add(media.id);
    renderMessages();
    try {
      const plaintext = await downloadMediaAndDecrypt(media);
      const blob = new Blob([plaintext], { type: media.contentType || 'application/octet-stream' });
      url = URL.createObjectURL(blob);
      state.mediaUrls.set(media.id, url);
      state.mediaFailed.delete(media.id);
    } catch (err) {
      state.mediaFailed.add(media.id);
      showToast(err && err.message ? err.message : 'Не удалось загрузить вложение.', 'error');
    } finally {
      state.mediaLoading.delete(media.id);
    }
  }
  if (url && triggerDownload) {
    const anchor = document.createElement('a');
    anchor.href = safeMediaUrl(url);
    anchor.download = media.fileName || 'file';
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
  }
  renderMessages();
  return url;
}

function renderMediaInto(container, msg, conv) {
  const media = msg.media;
  const wrap = document.createElement('div');
  wrap.className = 'msg-media';
  const loading = state.mediaLoading.has(media.id);
  const url = state.mediaUrls.get(media.id);
  const contentType = String(media.contentType || '');
  const kind = String(msg.kind || '');
  const isImage = kind === 'image' || contentType.startsWith('image/');
  const isAudio = contentType.startsWith('audio/') || kind === 'voice';
  const isVideoCircle = kind === 'videocircle';
  const isVideo = contentType.startsWith('video/') || isVideoCircle;

  if (isVideoCircle) {
    const circleWrap = document.createElement('div');
    circleWrap.className = 'media-circle-wrap';
    if (url) {
      const video = document.createElement('video');
      video.className = 'circle-video';
      video.src = safeMediaUrl(url);
      video.controls = true;
      video.playsInline = true;
      video.preload = 'metadata';
      video.addEventListener('click', (event) => event.stopPropagation());
      circleWrap.appendChild(video);
      circleWrap.appendChild(makeElement('span', 'circle-video-label', 'Видеокружок'));
    } else if (loading) {
      circleWrap.appendChild(makeElement('div', 'circle-video-placeholder', 'Загрузка…'));
    } else {
      const placeholder = makeElement('button', 'circle-video-placeholder');
      placeholder.type = 'button';
      placeholder.appendChild(makeElement('span', 'circle-play-icon', '▶'));
      placeholder.appendChild(makeElement('span', null, 'Видеокружок'));
      placeholder.addEventListener('click', (event) => {
        event.stopPropagation();
        ensureMediaLoaded(msg).catch(() => {});
      });
      circleWrap.appendChild(placeholder);
    }
    wrap.appendChild(circleWrap);
    container.appendChild(wrap);
    return;
  }

  if (isImage && (url || mediaThumbUrl(media))) {
    const img = document.createElement('img');
    img.className = 'media-thumb';
    img.alt = media.fileName || 'Фото';
    img.loading = 'lazy';
    img.src = safeMediaUrl(url || mediaThumbUrl(media));
    if (url) {
      const link = document.createElement('a');
      link.href = safeMediaUrl(url);
      link.target = '_blank';
      link.rel = 'noopener';
      link.appendChild(img);
      wrap.appendChild(link);
    } else {
      img.addEventListener('click', () => ensureMediaLoaded(msg));
      wrap.appendChild(img);
    }
    const actions = document.createElement('div');
    actions.className = 'media-actions';
    if (!url) {
      const show = document.createElement('button');
      show.type = 'button';
      show.className = 'media-btn';
      show.textContent = loading ? 'Загрузка…' : 'Открыть фото';
      show.disabled = loading;
      show.addEventListener('click', () => ensureMediaLoaded(msg));
      actions.appendChild(show);
    }
    const download = document.createElement('button');
    download.type = 'button';
    download.className = 'media-btn';
    download.textContent = 'Скачать';
    download.disabled = loading;
    download.addEventListener('click', () => ensureMediaLoaded(msg, true));
    actions.appendChild(download);
    wrap.appendChild(actions);
    container.appendChild(wrap);
    return;
  }

  const box = document.createElement('div');
  box.className = 'media-box';
  const icon = document.createElement('div');
  icon.className = 'media-icon';
  icon.textContent = isImage ? '🖼' : isAudio ? '🎵' : isVideo ? '🎬' : '📎';
  const meta = document.createElement('div');
  meta.className = 'media-meta';
  const name = document.createElement('div');
  name.className = 'media-name';
  name.textContent = media.fileName || 'Файл';
  const sub = document.createElement('div');
  sub.className = 'media-sub';
  sub.textContent = [formatBytes(media.size), contentType.split('/')[0]].filter(Boolean).join(' · ');
  meta.appendChild(name);
  meta.appendChild(sub);
  box.appendChild(icon);
  box.appendChild(meta);
  wrap.appendChild(box);

  const actions = document.createElement('div');
  actions.className = 'media-actions';
  const playable = isAudio || isVideo;
  if (playable) {
    const play = document.createElement('button');
    play.type = 'button';
    play.className = 'media-btn';
    const activeVideo = isVideo && state.video && state.video.mediaId === media.id;
    const playing = isVideo
      ? !!(activeVideo && state.videoElement && !state.videoElement.paused && !state.videoElement.ended)
      : !!(state.mini && state.mini.mediaId === media.id && state.miniElement && !state.miniElement.paused && !state.miniElement.ended);
    play.textContent = playing ? 'Пауза' : (loading ? 'Загрузка…' : (isAudio ? 'Прослушать' : 'Смотреть'));
    play.disabled = loading;
    play.addEventListener('click', () => {
      if (isVideo) {
        if (state.video && state.video.mediaId === media.id) {
          toggleVideoPlayback();
        } else {
          openVideoPlayer(conv, msg);
        }
        return;
      }
      if (state.mini && state.mini.mediaId === media.id) {
        toggleMiniPlayback();
        return;
      }
      openMiniPlayer(conv, msg);
    });
    actions.appendChild(play);
  } else if (!url) {
    const open = document.createElement('button');
    open.type = 'button';
    open.className = 'media-btn';
    open.textContent = loading ? 'Загрузка…' : 'Скачать';
    open.disabled = loading;
    open.addEventListener('click', () => ensureMediaLoaded(msg, true));
    actions.appendChild(open);
  }
  if (url) {
    const download = document.createElement('button');
    download.type = 'button';
    download.className = 'media-btn';
    download.textContent = 'Скачать';
    download.addEventListener('click', () => ensureMediaLoaded(msg, true));
    actions.appendChild(download);
  }
  if (actions.children.length) wrap.appendChild(actions);
  container.appendChild(wrap);
}

function scheduleAutoLoadImages() {
  clearTimeout(state.autoLoadTimer);
  const autoMode = state.settings.autoLoadMode || (state.settings.autoLoadMedia === false ? 'off' : 'all');
  if (autoMode === 'off' || !state.settings.autoLoadMedia) return;
  state.autoLoadTimer = setTimeout(() => {
    if (state.mediaLoading.size >= 2) {
      scheduleAutoLoadImages();
      return;
    }
    const messageLists = [];
    if (state.activeSpaceId) {
      const messages = state.spaceMessages.get(state.activeSpaceId) || [];
      messageLists.push(...messages.filter((m) => !m.decryptError));
    } else {
      const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
      if (!conv) return;
      messageLists.push(...conv.messages);
    }
    for (const msg of messageLists) {
      const media = msg.media;
      if (!media || !media.id) continue;
      if (msg.isOnce && !msg.outgoing) continue;
      const isImage = msg.kind === 'image' || String(media.contentType || '').startsWith('image/');
      if (autoMode === 'images' && !isImage) continue;
      const limit = isImage ? 15 * 1024 * 1024 : 20 * 1024 * 1024;
      if (state.mediaUrls.has(media.id) || state.mediaLoading.has(media.id) || state.mediaFailed.has(media.id)) continue;
      if (media.size > limit) continue;
      ensureMediaLoaded(msg).catch(() => {});
      break;
    }
  }, 80);
}

function startReply(conv, msg) {
  if (!conv || !msg) return;
  if (state.editing) cancelEdit(true);
  let preview = msg.isOnce ? '🔥 Одноразовое сообщение' : (msg.text || '');
  if (msg.media && !msg.isOnce) preview = msg.caption || msg.media.fileName || preview || 'Вложение';
  preview = String(preview).replace(/\s+/g, ' ').trim().slice(0, 240);
  const sender = msg.outgoing ? state.user.username : conv.profile.username;
  state.replyTo = {
    messageId: msg.id,
    text: preview,
    sender,
    fileName: msg.media ? (msg.media.fileName || '') : '',
  };
  $('replyPreview').textContent = `${sender}: ${preview}`;
  $('replyBar').hidden = false;
  try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
}

function cancelReply() {
  state.replyTo = null;
  state.spaceReply = null;
  $('replyBar').hidden = true;
  $('replyPreview').textContent = '';
}

function replyPayloadFields() {
  if (!state.replyTo) return {};
  const fields = {
    replyToMessageId: state.replyTo.messageId,
    replyToText: state.replyTo.text,
    replyToSender: state.replyTo.sender,
  };
  if (state.replyTo.fileName) fields.replyToFileName = state.replyTo.fileName;
  return fields;
}

async function copyMessageText(msg) {
  const text = String(msg.text || '');
  if (!text) return;
  try {
    await navigator.clipboard.writeText(text);
    showToast('Текст скопирован', 'ok', 1600);
  } catch {
    showToast('Не удалось скопировать.', 'error');
  }
}

async function deleteMessageForAll(conv, msg) {
  if (!isSelfConversation(conv) && (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected)) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  const ids = msg.albumId
    ? Array.from(new Set(conv.messages.filter((item) => item.albumId === msg.albumId).map((item) => item.id)))
    : [msg.id];
  const isAlbum = ids.length > 1;
  if (!window.confirm(isSelfConversation(conv)
    ? (isAlbum ? 'Удалить альбом из «Избранного»?' : 'Удалить сообщение из «Избранного»?')
    : (isAlbum ? 'Удалить альбом для всех участников чата?' : 'Удалить сообщение для всех участников чата?'))) return;
  try {
    if (!isSelfConversation(conv)) {
      for (const messageId of ids) {
        const ok = await state.hub.invoke('DeletePrivateMessage', messageId);
        if (!ok) throw new Error('Сервер не разрешил удалить сообщение.');
      }
    }
    conv.messages = conv.messages.filter((item) => !ids.includes(item.id));
    state.outbox = state.outbox.filter((item) => !ids.includes(item.id));
    if (state.selectionMode) clearSelectionState();
    conv.lastAt = conv.messages.reduce((max, item) => Math.max(max, item.sentAt || 0), 0);
    if (state.replyTo && ids.includes(state.replyTo.messageId)) cancelReply();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    showToast(isAlbum ? 'Альбом удалён' : 'Сообщение удалено', 'ok', 1600);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось удалить сообщение.', 'error');
  }
}

async function sendMessageStateUpdate(conv, msg, payload) {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    throw new Error('Нет подключения к серверу сообщений.');
  }
  let profile = conv.profile;
  if (!profile.id || !profile.encryptionPublicKey) {
    const fresh = await fetchProfile(profile.username);
    conv.profile = mergeProfileFields(conv.profile, fresh);
    profile = conv.profile;
  }
  const sentAtUnixMs = Date.now();
  const envelope = await SC.encryptMessage(
    state.identity,
    { id: state.user.id, username: state.user.username },
    { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
    { id: msg.id, sentAtUnixMs, text: payload.text || '', payload });
  const selfPayload = Object.assign({}, payload, {
    syncPeerUsername: profile.username,
    syncPeerUserId: profile.id,
  });
  const selfCopy = await SC.encryptMessage(
    state.identity,
    { id: state.user.id, username: state.user.username },
    { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
    { id: msg.id, sentAtUnixMs, text: payload.text || '', payload: selfPayload });
  const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
  if (!result || !result.accepted) {
    throw new Error((result && result.error) || 'Сервер отклонил обновление сообщения.');
  }
  msg.sentAt = msg.sentAt || sentAtUnixMs;
}

function buildMessageStatePayload(msg) {
  const payload = {
    text: msg.rawText || msg.text || '',
    caption: msg.caption || '',
    kind: msg.kind || 'text',
    sentAtUnixMs: Date.now(),
    reactions: normalizeReactions(msg.reactions || []),
  };
  if (msg.media) {
    const media = mapPayloadMedia(msg.media);
    if (media) payload.media = media;
  }
  if (msg.albumId) {
    payload.albumId = msg.albumId;
    payload.albumIndex = Number(msg.albumIndex) || 0;
    payload.albumCount = Number(msg.albumCount) || 0;
  }
  if (msg.replyToText) {
    payload.replyToMessageId = msg.replyToMessageId || '';
    payload.replyToText = msg.replyToText;
    payload.replyToSender = msg.replyToSender || '';
  }
  if (msg.isOnce) payload.isOnce = true;
  return payload;
}

function openReactionPicker(bubble, conv, msg) {
  document.querySelectorAll('.reaction-picker').forEach((el) => el.remove());
  const picker = document.createElement('div');
  picker.className = 'reaction-picker';
  for (const emoji of ['❤️', '👍', '😂', '🔥', '😮', '🙏']) {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'reaction-choice';
    button.textContent = emoji;
    button.addEventListener('click', (event) => {
      event.stopPropagation();
      picker.remove();
      toggleReaction(conv, msg, emoji);
    });
    picker.appendChild(button);
  }
  bubble.appendChild(picker);
}

async function toggleReaction(conv, msg, emoji) {
  if (state.busy) return;
  state.busy = true;
  const previous = normalizeReactions(msg.reactions || []);
  const mine = keyOf(state.user.username);
  const hasMine = previous.some((r) => r.emoji === emoji && keyOf(r.userId) === mine);
  let next;
  if (hasMine) {
    next = previous.filter((r) => !(r.emoji === emoji && keyOf(r.userId) === mine));
  } else {
    next = previous.filter((r) => keyOf(r.userId) !== mine);
    next.push({ emoji, userId: state.user.username });
  }
  msg.reactions = next;
  renderMessages();
  saveCacheSoon();
  if (isSelfConversation(conv)) {
    state.busy = false;
    return;
  }
  try {
    await sendMessageStateUpdate(conv, msg, buildMessageStatePayload(msg));
  } catch (err) {
    msg.reactions = previous;
    renderMessages();
    showToast(err && err.message ? err.message : 'Не удалось отправить реакцию.', 'error');
  } finally {
    state.busy = false;
  }
}

function renderReactionsInto(bubble, conv, msg) {
  const list = normalizeReactions(msg.reactions || []);
  if (list.length === 0) return;
  const byEmoji = new Map();
  const mine = keyOf(state.user.username);
  for (const item of list) {
    const entry = byEmoji.get(item.emoji) || { count: 0, active: false };
    entry.count += 1;
    if (keyOf(item.userId) === mine) entry.active = true;
    byEmoji.set(item.emoji, entry);
  }
  const wrap = document.createElement('div');
  wrap.className = 'msg-reactions';
  for (const [emoji, info] of byEmoji.entries()) {
    const pill = document.createElement('button');
    pill.type = 'button';
    pill.className = 'reaction-pill' + (info.active ? ' active' : '');
    pill.textContent = `${emoji} ${info.count}`;
    pill.title = info.active ? 'Убрать реакцию' : 'Поставить реакцию';
    pill.addEventListener('click', (event) => {
      event.stopPropagation();
      toggleReaction(conv, msg, emoji);
    });
    wrap.appendChild(pill);
  }
  bubble.appendChild(wrap);
}

function startEdit(conv, msg) {
  if (!conv || !canEditDirectMessage(msg)) return;
  cancelReply();
  resetViewOnce();
  const captionMode = !!(msg.media && msg.media.id);
  const original = captionMode ? (msg.caption || '') : (msg.rawText || msg.text || '');
  state.editing = { messageId: msg.id, conversationKey: conv.key, original, captionMode };
  $('editPreview').textContent = (captionMode ? 'Подпись: ' : '') + (original || 'Без подписи').slice(0, 220);
  $('editBar').hidden = false;
  $('messageInput').value = original;
  autoResizeInput();
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  for (const id of ['pollBtn', 'videoCircleBtn', 'viewOnceBtn', 'scheduleMsgBtn']) {
    const button = $(id);
    if (button) button.disabled = true;
  }
  try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
}

function cancelEdit(clearInput = true) {
  state.editing = null;
  state.spaceEditing = null;
  $('editBar').hidden = true;
  $('editPreview').textContent = '';
  if (state.activeSpaceId) {
    updateSpaceComposerState();
  } else {
    const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
    if (conv) updateBlockedControls(conv);
    else resetComposerActionButtons();
  }
  if (clearInput) {
    $('messageInput').value = '';
    autoResizeInput();
  }
}

async function submitEdit(conv, newText) {
  const editing = state.editing;
  const message = editing ? conv.messages.find((item) => item.id === editing.messageId) : null;
  if (!editing || !message) { cancelEdit(true); return; }
  const captionMode = !!editing.captionMode || !!(message.media && message.media.id);
  const value = String(newText || '');
  if (!captionMode && !value.trim()) {
    showToast('Текст сообщения не может быть пустым.', 'error', 2200);
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  const oldText = message.text;
  const oldRaw = message.rawText;
  const oldCaption = message.caption;
  const oldEdited = message.edited;
  const oldAt = message.sentAt;
  try {
    if (captionMode) {
      message.caption = value.slice(0, 1024);
      message.edited = true;
      message.text = formatPayloadText({
        kind: message.kind || 'file',
        text: message.rawText || '',
        caption: message.caption,
        media: message.media ? { id: message.media.id, fileName: message.media.fileName } : null,
      });
    } else {
      message.text = value;
      message.rawText = value;
    }
    if (isSelfConversation(conv)) {
      message.edited = true;
      cancelEdit(true);
      cancelReply();
      saveCacheSoon();
      renderConversations();
      renderMessages();
      showToast(captionMode ? 'Подпись изменена' : 'Сообщение изменено', 'ok', 1600);
      return;
    }
    message.edited = false; // будет выставлено после успешной отправки
    const payload = buildMessageStatePayload(message);
    await sendMessageStateUpdate(conv, message, payload);
    message.edited = true;
    message.sentAt = oldAt;
    cancelEdit(true);
    cancelReply();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    showToast(captionMode ? 'Подпись изменена' : 'Сообщение изменено', 'ok', 1600);
  } catch (err) {
    message.text = oldText;
    message.rawText = oldRaw;
    message.caption = oldCaption;
    message.edited = oldEdited;
    renderMessages();
    showToast(err && err.message ? err.message : 'Не удалось изменить сообщение.', 'error');
  } finally {
    state.busy = false;
    $('sendBtn').disabled = false;
    $('attachBtn').disabled = !!state.editing;
    $('voiceBtn').disabled = !!state.editing;
    $('messageInput').disabled = false;
    if (state.activeKey) $('messageInput').focus({ preventScroll: true });
  }
}

function renderMessageTools(conv, msg, bubble) {
  const tools = document.createElement('div');
  tools.className = 'msg-tools';
  const addTool = (label, title, handler) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'msg-tool-btn';
    button.textContent = label;
    button.title = title;
    button.setAttribute('aria-label', title);
    button.addEventListener('click', (event) => {
      event.stopPropagation();
      handler();
    });
    tools.appendChild(button);
  };
  addTool('↩', 'Ответить', () => startReply(conv, msg));
  addTool('☺', 'Реакция', () => openReactionPicker(bubble, conv, msg));
  if (!msg.isOnce) addTool('➦', 'Переслать', () => openForwardPicker(conv, msg));
  if (canEditDirectMessage(msg)) {
    addTool('✎', 'Редактировать', () => startEdit(conv, msg));
  }
  if (!msg.media && !msg.isOnce && msg.text) addTool('⧉', 'Копировать', () => copyMessageText(msg));
  if (!msg.isOnce && msg.kind !== 'pollvote' &&
      (msg.text || msg.caption || (msg.media && msg.media.fileName))) {
    addTool('🤖', 'Спросить AI', () => askAiAboutMessage(conv, msg));
  }
  if (msg.outgoing) addTool('🗑', 'Удалить для всех', () => deleteMessageForAll(conv, msg));
  return tools;
}

function formatRecordTime(ms) {
  const total = Math.max(0, Math.floor(ms / 1000));
  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, '0')}`;
}

function stopRecordTracks() {
  if (state.recordStream) {
    try { state.recordStream.getTracks().forEach((track) => track.stop()); } catch { /* ignore */ }
    state.recordStream = null;
  }
}

function resetRecorderUi() {
  clearInterval(state.recordTimer);
  state.recordTimer = null;
  state.recorder = null;
  state.recordChunks = [];
  state.recordMime = '';
  stopRecordTracks();
  $('recordBar').hidden = true;
  $('messageInput').disabled = false;
  $('sendBtn').disabled = false;
  $('attachBtn').disabled = false;
  $('voiceBtn').disabled = false;
}

async function handleRecorderStopped() {
  const sendAfterStop = state.recordSendAfterStop;
  const durationMs = Math.max(1, Date.now() - state.recordStartedAt);
  const mime = state.recordMime || 'audio/webm';
  const chunks = state.recordChunks.slice();
  resetRecorderUi();
  state.recordSendAfterStop = false;
  if (!sendAfterStop || chunks.length === 0) return;
  const blob = new Blob(chunks, { type: mime.split(';')[0] || 'audio/webm' });
  if (blob.size === 0) return;
  if (durationMs < 500) {
    showToast('Слишком короткая запись.', 'error');
    return;
  }
  const ext = mime.includes('mp4') ? 'm4a' : mime.includes('ogg') ? 'ogg' : 'webm';
  const fileName = `voice-${Date.now()}.${ext}`;
  const file = new File([blob], fileName, { type: mime.split(';')[0] || 'audio/webm' });
  await sendFile(file, { kind: 'voice', durationMs });
}

async function startVoiceRecording() {
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  const space = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
  if ((!conv && !(space && space.canPost)) || state.busy || state.recorder) return;
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || typeof MediaRecorder === 'undefined') {
    showToast('Запись голоса не поддерживается этим браузером.', 'error');
    return;
  }
  try {
    const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
    const candidates = ['audio/mp4', 'audio/webm;codecs=opus', 'audio/webm', 'audio/ogg;codecs=opus'];
    const mime = candidates.find((type) => MediaRecorder.isTypeSupported(type)) || '';
    const recorder = mime ? new MediaRecorder(stream, { mimeType: mime }) : new MediaRecorder(stream);
    state.recordStream = stream;
    state.recorder = recorder;
    state.recordChunks = [];
    state.recordMime = recorder.mimeType || mime || 'audio/webm';
    state.recordStartedAt = Date.now();
    state.recordSendAfterStop = false;
    recorder.addEventListener('dataavailable', (event) => {
      if (event.data && event.data.size > 0) state.recordChunks.push(event.data);
    });
    recorder.addEventListener('stop', () => { handleRecorderStopped().catch(() => {}); });
    recorder.start(250);
    $('recordBar').hidden = false;
    $('recordTimer').textContent = '0:00';
    $('messageInput').disabled = true;
    $('sendBtn').disabled = true;
    $('attachBtn').disabled = true;
    $('voiceBtn').disabled = true;
    clearInterval(state.recordTimer);
    state.recordTimer = setInterval(() => {
      if (!state.recorder) return;
      const elapsed = Date.now() - state.recordStartedAt;
      $('recordTimer').textContent = formatRecordTime(elapsed);
      if (elapsed >= 120000) finishVoiceRecording(true);
    }, 250);
  } catch {
    stopRecordTracks();
    showToast('Нет доступа к микрофону.', 'error');
  }
}

function finishVoiceRecording(send) {
  const recorder = state.recorder;
  if (!recorder) return;
  state.recordSendAfterStop = !!send;
  if (recorder.state !== 'inactive') {
    try { recorder.stop(); return; } catch { /* fallthrough */ }
  }
  handleRecorderStopped().catch(() => {});
}

function cancelVoiceRecording() {
  const recorder = state.recorder;
  state.recordSendAfterStop = false;
  if (recorder && recorder.state !== 'inactive') {
    try { recorder.stop(); return; } catch { /* fallthrough */ }
  }
  resetRecorderUi();
}

function formatPlaybackTime(seconds) {
  const value = Number.isFinite(seconds) && seconds > 0 ? Math.floor(seconds) : 0;
  return `${Math.floor(value / 60)}:${String(value % 60).padStart(2, '0')}`;
}

function updateMiniUi() {
  const element = state.miniElement;
  if (!state.mini || !element) return;
  const duration = Number.isFinite(element.duration) && element.duration > 0 ? element.duration : 0;
  const current = Number.isFinite(element.currentTime) ? element.currentTime : 0;
  $('miniTime').textContent = `${formatPlaybackTime(current)} / ${formatPlaybackTime(duration)}`;
  const seek = $('miniSeek');
  if (document.activeElement !== seek) {
    seek.value = duration > 0 ? String(Math.round(current / duration * 1000)) : '0';
  }
  $('miniPlayPause').textContent = element.paused || element.ended ? '▶' : '❚❚';
  $('miniPlayPause').setAttribute('aria-label', element.paused ? 'Воспроизвести' : 'Пауза');
}

function toggleMiniPlayback() {
  const element = state.miniElement;
  if (!state.mini || !element) return;
  if (element.paused || element.ended) {
    element.play().catch(() => {});
  } else {
    element.pause();
  }
}

async function openMiniPlayer(conv, msg) {
  const media = msg && msg.media;
  if (!media || !media.id) return;
  if (state.mini && state.mini.mediaId === media.id) {
    toggleMiniPlayback();
    return;
  }
  let url = state.mediaUrls.get(media.id);
  if (!url) {
    url = await ensureMediaLoaded(msg);
  }
  if (!url) return;
  const contentType = String(media.contentType || '');
  const kind = String(msg.kind || '');
  const isVideo = contentType.startsWith('video/') || kind === 'video' || kind === 'videocircle';
  const video = $('miniVideo');
  const audio = $('miniAudio');
  try { video.pause(); audio.pause(); } catch { /* ignore */ }
  video.removeAttribute('src'); audio.removeAttribute('src');
  const element = isVideo ? video : audio;
  state.mini = {
    mediaId: media.id,
    messageId: msg.id,
    conversationKey: conv ? conv.key : state.activeKey,
    title: media.fileName || (isVideo ? 'Видео' : (kind === 'voice' ? 'Голосовое сообщение' : 'Аудио')),
    isVideo,
    url,
  };
  state.miniElement = element;
  $('miniTitle').textContent = state.mini.title;
  $('miniAudioIcon').textContent = isVideo ? '🎬' : (kind === 'voice' ? '🎤' : '🎵');
  video.hidden = !isVideo;
  $('miniFull').hidden = !isVideo;
  element.src = safeMediaUrl(url);
  $('miniPlayer').hidden = false;
  element.load();
  $('miniSeek').value = '0';
  updateMiniUi();
  renderMessages();
  try { await element.play(); } catch { /* автозапуск может требовать повторного клика */ }
  updateMiniUi();
}

function openDetachedVideoWindow() {
  const existing = state.detachedPopup;
  if (existing && existing.window && !existing.window.closed) {
    try { existing.window.focus(); } catch { /* ignore */ }
    return existing.window;
  }
  let win = null;
  try {
    win = window.open(
      '/app/player.html?embedded=1',
      'scweb-video-player',
      'popup=yes,width=1040,height=760,resizable=yes,scrollbars=no');
  } catch {
    win = null;
  }
  if (!win) {
    state.detachedPopup = null;
    return null;
  }
  state.detachedPopup = { window: win, ready: false, payload: null, mediaId: '' };
  try { win.focus(); } catch { /* ignore */ }
  return win;
}

function sendToDetachedPlayer(payload, mediaId = '') {
  const entry = state.detachedPopup;
  if (!entry || !entry.window || entry.window.closed) return false;
  entry.mediaId = mediaId;
  if (entry.ready) {
    entry.payload = null;
    try {
      entry.window.postMessage({ type: 'sc-player-load', ...payload }, window.location.origin);
      entry.window.focus();
      return true;
    } catch {
      return false;
    }
  }
  entry.payload = payload;
  try { entry.window.postMessage({ type: 'sc-player-ping' }, window.location.origin); } catch { /* окно ещё загружается */ }
  return true;
}

function initDetachedPlayerBridge() {
  window.addEventListener('message', (event) => {
    if (event.origin !== window.location.origin) return;
    const entry = state.detachedPopup;
    if (!entry || !entry.window || event.source !== entry.window) return;
    const data = event.data || {};
    if (data.type === 'sc-player-ready') {
      entry.ready = true;
      if (entry.payload) {
        const payload = entry.payload;
        entry.payload = null;
        try {
          entry.window.postMessage({ type: 'sc-player-load', ...payload }, window.location.origin);
        } catch { /* ignore */ }
      }
    }
  });
}

async function openVideoPlayer(conv, msg, options = {}) {
  const media = msg && msg.media;
  if (!media || !media.id) return;
  if (state.videoOpening === media.id) return;
  const allowDetached = options.detached !== false;
  const existing = state.detachedPopup;
  if (allowDetached && existing && existing.window && !existing.window.closed && existing.mediaId === media.id) {
    try { existing.window.focus(); return; } catch { /* ignore */ }
  }
  state.videoOpening = media.id;
  try {
    let popup = null;
    if (allowDetached) popup = openDetachedVideoWindow();
    if (popup && state.detachedPopup) state.detachedPopup.mediaId = media.id;
    let url = state.mediaUrls.get(media.id);
    if (!url) url = await ensureMediaLoaded(msg);
    if (!url) {
      if (popup && state.detachedPopup && !state.detachedPopup.ready) {
        try { popup.close(); } catch { /* ignore */ }
        state.detachedPopup = null;
      }
      return;
    }
    if (popup) {
      const payload = {
        url,
        title: media.fileName || 'Видео',
        brand: 'SecureChat',
        startTime: 0,
        autoplay: true,
      };
      if (sendToDetachedPlayer(payload, media.id)) {
        if (state.video) closeVideoPlayer();
        if (state.miniElement) { try { state.miniElement.pause(); } catch { /* ignore */ } }
        renderMessages();
        return;
      }
      try { popup.close(); } catch { /* ignore */ }
      state.detachedPopup = null;
    }
    if (state.miniElement) { try { state.miniElement.pause(); } catch { /* ignore */ } }
    const video = $('webVideoPlayer');
  try { video.pause(); } catch { /* ignore */ }
  video.removeAttribute('src');
  state.video = {
    mediaId: media.id,
    messageId: msg.id,
    conversationKey: conv ? conv.key : state.activeKey,
    title: media.fileName || 'Видео',
    url,
  };
  state.videoElement = video;
  video.src = safeMediaUrl(url);
  $('videoOverlay').hidden = false;
  video.load();
  updateVideoUi();
  renderMessages();
  try { await video.play(); } catch { /* ignore */ }
  updateVideoUi();
  } finally {
    if (state.videoOpening === media.id) state.videoOpening = null;
  }
}

function closeVideoPlayer() {
  const video = $('webVideoPlayer');
  try { video.pause(); } catch { /* ignore */ }
  video.removeAttribute('src');
  try { video.load(); } catch { /* ignore */ }
  state.video = null;
  state.videoElement = null;
  $('videoOverlay').hidden = true;
  if ($('vcCur')) $('vcCur').textContent = '0:00';
  if ($('vcDur')) $('vcDur').textContent = '-0:00';
  if ($('vcPlay')) $('vcPlay').textContent = '▶';
  if (state.activeKey) renderMessages();
}

function updateVideoUi() {
  const video = state.videoElement;
  if (!state.video || !video) return;
  const duration = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : 0;
  const current = Number.isFinite(video.currentTime) ? video.currentTime : 0;
  $('vcCur').textContent = formatPlaybackTime(current);
  $('vcDur').textContent = '-' + formatPlaybackTime(Math.max(0, duration - current));
  const seek = $('vcSeek');
  if (document.activeElement !== seek) {
    seek.value = duration > 0 ? String(Math.round(current / duration * 1000)) : '0';
  }
  $('vcPlay').textContent = video.paused || video.ended ? '▶' : '❚❚';
  $('vcPlay').setAttribute('aria-label', video.paused ? 'Воспроизвести' : 'Пауза');
  $('vcMute').textContent = video.muted || video.volume === 0 ? '🔇' : '🔊';
  $('vcVol').value = String(video.muted ? 0 : video.volume);
  $('vcSpeed').textContent = String(video.playbackRate).replace('.', ',') + '×';
}

function toggleVideoPlayback() {
  const video = state.videoElement;
  if (!state.video || !video) return;
  if (video.paused || video.ended) {
    video.play().catch(() => {});
  } else {
    video.pause();
  }
}

function initVideoPlayer() {
  const video = $('webVideoPlayer');
  const overlay = $('videoOverlay');
  for (const name of ['loadedmetadata', 'durationchange', 'timeupdate', 'seeking', 'seeked']) {
    video.addEventListener(name, updateVideoUi);
  }
  video.addEventListener('play', () => { updateVideoUi(); if (state.activeKey) renderMessages(); });
  video.addEventListener('pause', () => { updateVideoUi(); if (state.activeKey) renderMessages(); });
  video.addEventListener('ended', () => { updateVideoUi(); if (state.activeKey) renderMessages(); });
  video.addEventListener('volumechange', updateVideoUi);
  video.addEventListener('click', toggleVideoPlayback);
  $('vcPlay').addEventListener('click', toggleVideoPlayback);
  $('vcMute').addEventListener('click', () => {
    video.muted = !video.muted;
    if (!video.muted && video.volume === 0) video.volume = 0.6;
    updateVideoUi();
  });
  $('vcVol').addEventListener('input', () => {
    video.volume = Math.max(0, Math.min(1, Number($('vcVol').value)));
    if (video.volume > 0) video.muted = false;
    try { localStorage.setItem('scweb.video.volume', String(video.volume)); } catch { /* ignore */ }
    updateVideoUi();
  });
  const rates = [0.5, 1, 1.25, 1.5, 2];
  $('vcSpeed').addEventListener('click', () => {
    const current = Number(video.playbackRate) || 1;
    const index = rates.findIndex((r) => Math.abs(r - current) < 0.01);
    video.playbackRate = rates[(index + 1) % rates.length];
    updateVideoUi();
  });
  $('vcSeek').addEventListener('input', () => {
    const duration = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : 0;
    if (duration > 0) {
      video.currentTime = Number($('vcSeek').value) / 1000 * duration;
      updateVideoUi();
    }
  });
  $('vcFs').addEventListener('click', () => {
    if (document.fullscreenElement) {
      document.exitFullscreen().catch(() => {});
    } else if (overlay.requestFullscreen) {
      overlay.requestFullscreen().catch(() => {});
    } else if (video.webkitEnterFullscreen) {
      video.webkitEnterFullscreen();
    }
  });
  if (!document.pictureInPictureEnabled || typeof video.requestPictureInPicture !== 'function') {
    $('vcPip').hidden = true;
  } else {
    $('vcPip').addEventListener('click', () => {
      if (document.pictureInPictureElement) {
        document.exitPictureInPicture().catch(() => {});
      } else {
        video.requestPictureInPicture().catch(() => {});
      }
    });
  }
  $('videoClose').addEventListener('click', closeVideoPlayer);
  $('vcPopout').addEventListener('click', () => {
    if (!state.video || !state.videoElement) return;
    const popup = openDetachedVideoWindow();
    if (!popup) {
      showToast('Разрешите всплывающие окна для сайта, чтобы открыть плеер в отдельном окне.', 'error', 4500);
      return;
    }
    const video = state.videoElement;
    const startTime = Number.isFinite(video.currentTime) ? video.currentTime : 0;
    const wasPlaying = !video.paused && !video.ended;
    const payload = {
      url: state.video.url || video.currentSrc || video.src,
      title: state.video.title || 'Видео',
      brand: 'SecureChat',
      startTime,
      autoplay: wasPlaying,
    };
    if (!sendToDetachedPlayer(payload, state.video.mediaId)) return;
    closeVideoPlayer();
  });
  overlay.addEventListener('click', (event) => {
    if (event.target === overlay) closeVideoPlayer();
  });
  document.addEventListener('keydown', (event) => {
    if (!state.video || overlay.hidden) return;
    if (event.key === 'Escape') {
      event.preventDefault();
      closeVideoPlayer();
    } else if (event.code === 'Space') {
      event.preventDefault();
      toggleVideoPlayback();
    } else if (event.code === 'ArrowLeft') {
      video.currentTime = Math.max(0, video.currentTime - 5);
    } else if (event.code === 'ArrowRight') {
      video.currentTime = Math.min(Number.isFinite(video.duration) ? video.duration : video.currentTime + 5, video.currentTime + 5);
    }
  });
  try {
    const saved = Number(localStorage.getItem('scweb.video.volume'));
    if (Number.isFinite(saved) && saved >= 0 && saved <= 1) video.volume = saved;
  } catch { /* ignore */ }
}

function closeMiniPlayer() {
  const video = $('miniVideo');
  const audio = $('miniAudio');
  try { video.pause(); audio.pause(); } catch { /* ignore */ }
  video.removeAttribute('src'); audio.removeAttribute('src');
  try { video.load(); audio.load(); } catch { /* ignore */ }
  state.mini = null;
  state.miniElement = null;
  $('miniPlayer').hidden = true;
  $('miniTime').textContent = '0:00 / 0:00';
  $('miniSeek').value = '0';
  $('miniPlayPause').textContent = '▶';
  if (state.activeKey) renderMessages();
}

function initMiniPlayer() {
  const video = $('miniVideo');
  const audio = $('miniAudio');
  for (const element of [video, audio]) {
    element.addEventListener('loadedmetadata', updateMiniUi);
    element.addEventListener('durationchange', updateMiniUi);
    element.addEventListener('timeupdate', updateMiniUi);
    element.addEventListener('play', () => { updateMiniUi(); if (state.activeKey) renderMessages(); });
    element.addEventListener('pause', () => { updateMiniUi(); if (state.activeKey) renderMessages(); });
    element.addEventListener('ended', () => { updateMiniUi(); if (state.activeKey) renderMessages(); });
    element.addEventListener('error', () => {
      if (state.mini && state.miniElement === element) {
        showToast('Не удалось воспроизвести файл.', 'error');
      }
    });
  }
  $('miniPlayPause').addEventListener('click', toggleMiniPlayback);
  $('miniVideo').addEventListener('click', toggleMiniPlayback);
  $('miniClose').addEventListener('click', closeMiniPlayer);
  $('miniFull').addEventListener('click', () => {
    if (!state.mini || !state.mini.isVideo) return;
    if (document.fullscreenElement) {
      document.exitFullscreen().catch(() => {});
    } else if ($('miniVideo').requestFullscreen) {
      $('miniVideo').requestFullscreen().catch(() => {});
    }
  });
  $('miniSeek').addEventListener('input', () => {
    const element = state.miniElement;
    if (!element) return;
    const duration = Number.isFinite(element.duration) && element.duration > 0 ? element.duration : 0;
    if (duration > 0) {
      element.currentTime = Number($('miniSeek').value) / 1000 * duration;
    }
  });
}

async function sendSelfFile(file, options = {}) {
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || !isSelfConversation(conv) || state.busy) return;
  if (!file || file.size <= 0) {
    showToast('Файл пуст или недоступен.', 'error');
    return;
  }
  if (file.size > 150 * 1024 * 1024) {
    showToast('Максимальный размер файла — 150 МБ.', 'error', 5000);
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  const isVoice = options.kind === 'voice';
  const viewOnce = !!options.isOnce || (!!state.viewOnceNext && Number(options.albumCount || 0) <= 1);
  const caption = isVoice ? ''
    : (Object.prototype.hasOwnProperty.call(options, 'captionOverride')
      ? String(options.captionOverride || '').slice(0, 1024)
      : $('messageInput').value.trim().slice(0, 1024));
  const contentType = file.type || 'application/octet-stream';
  const fileName = String(file.name || (contentType.startsWith('image/') ? 'image' : isVoice ? 'voice.webm' : 'file')).slice(0, 200);
  const replySnapshot = options.suppressReply || !state.replyTo ? null : {
    replyToText: state.replyTo.text,
    replyToSender: state.replyTo.sender,
  };
  const albumId = Number(options.albumCount) > 1 ? String(options.albumId || '') : '';
  const albumIndex = albumId ? (Number(options.albumIndex) || 0) : 0;
  const albumCount = albumId ? Number(options.albumCount) : 0;
  try {
    setUploadStatus(fileName, 10, 'Шифрование');
    let bytes = new Uint8Array(await file.arrayBuffer());
    const plainSize = bytes.length;
    const mediaId = SC.newGuid();
    const encrypted = await SC.encryptMedia(bytes, mediaId);
    bytes = null;
    setUploadStatus(fileName, 65, 'Сохранение');
    await saveSelfMediaCiphertext(mediaId, encrypted.ciphertext);
    const isImage = !isVoice && contentType.startsWith('image/');
    const kind = options.kind || (isImage ? 'image' : 'file');
    const thumb = isImage && !viewOnce ? await makeImageThumbnail(file) : {};
    const mediaPayload = {
      id: mediaId,
      fileName,
      contentType,
      size: plainSize,
      key: encrypted.key,
      nonce: encrypted.nonce,
      tag: encrypted.tag,
      width: thumb.width || 0,
      height: thumb.height || 0,
      durationMs: isVoice ? (Number(options.durationMs) || 0) : 0,
      thumbnailBase64: thumb.thumbnailBase64 || null,
      thumbnailContentType: thumb.thumbnailContentType || null,
      local: true,
    };
    const sentAtUnixMs = Date.now();
    const text = isVoice ? 'Голосовое сообщение' : isImage ? 'Фото' : fileName;
    const localUrl = URL.createObjectURL(file);
    state.mediaUrls.set(mediaId, localUrl);
    const localMessage = {
      id: SC.newId(),
      text: formatPayloadText({ kind, text, caption, media: mediaPayload }),
      rawText: text,
      kind,
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: 'сохранено',
      caption,
      reactions: [],
      edited: false,
      media: mapPayloadMedia(mediaPayload),
    };
    if (albumId) {
      localMessage.albumId = albumId;
      localMessage.albumIndex = albumIndex;
      localMessage.albumCount = albumCount;
    }
    if (replySnapshot) {
      localMessage.replyToText = replySnapshot.replyToText;
      localMessage.replyToSender = replySnapshot.replyToSender;
    }
    conv.messages.push(localMessage);
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    if (!options.preserveInput) {
      $('messageInput').value = '';
      delete state.drafts[conv.key];
      autoResizeInput();
    }
    cancelReply();
    resetViewOnce();
    setUploadStatus(fileName, 100, 'Сохранение');
    saveCacheSoon();
    renderConversations();
    renderMessages();
    if (!options.suppressToast) showToast('Сохранено в «Избранном»', 'ok', 1800);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось сохранить вложение.', 'error', 4500);
  } finally {
    state.busy = false;
    hideUploadStatus();
    $('sendBtn').disabled = false;
    $('attachBtn').disabled = false;
    $('voiceBtn').disabled = false;
    $('messageInput').disabled = false;
    if (state.activeKey) {
      try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
    }
  }
}

async function sendFile(file, options = {}) {
  if (state.activeSpaceId) {
    await sendSpaceFile(file, options);
    return;
  }
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv) return;
  if (!isSelfConversation(conv) && state.blocked.has(conv.key)) {
    showToast('Пользователь заблокирован. Разблокируйте его в меню чата.', 'error', 2600);
    return;
  }
  if (state.busy) {
    showToast('Дождитесь завершения текущей отправки.', 'error');
    return;
  }
  if (!file || file.size <= 0) {
    showToast('Файл пуст или недоступен.', 'error');
    return;
  }
  const maxBytes = 150 * 1024 * 1024;
  if (file.size > maxBytes) {
    showToast('Максимальный размер файла — 150 МБ (как в приложениях для ПК и Android).', 'error', 5500);
    return;
  }
  if (isSelfConversation(conv)) {
    await sendSelfFile(file, options);
    return;
  }
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  const isVoice = options.kind === 'voice';
  const viewOnce = !!options.isOnce || (!!state.viewOnceNext && Number(options.albumCount || 0) <= 1);
  const caption = isVoice ? ''
    : (Object.prototype.hasOwnProperty.call(options, 'captionOverride')
      ? String(options.captionOverride || '').slice(0, 1024)
      : $('messageInput').value.trim().slice(0, 1024));
  const contentType = file.type || 'application/octet-stream';
  const fileName = String(file.name || (contentType.startsWith('image/') ? 'image' : isVoice ? 'voice.webm' : 'file')).slice(0, 200);
  const replySnapshot = options.suppressReply || !state.replyTo ? null : {
    replyToText: state.replyTo.text,
    replyToSender: state.replyTo.sender,
  };
  const albumId = Number(options.albumCount) > 1 ? String(options.albumId || '') : '';
  const albumIndex = albumId ? (Number(options.albumIndex) || 0) : 0;
  const albumCount = albumId ? Number(options.albumCount) : 0;
  try {
    setUploadStatus(fileName, 0, 'Подготовка');
    let profile = conv.profile;
    if (!profile.id || !profile.encryptionPublicKey || !profile.signingPublicKey) {
      const fresh = await fetchProfile(profile.username);
      conv.profile = mergeProfileFields(conv.profile, fresh);
      profile = conv.profile;
    }
    let bytes = new Uint8Array(await file.arrayBuffer());
    const plainSize = bytes.length;
    const mediaId = SC.newGuid();
    const encrypted = await SC.encryptMedia(bytes, mediaId);
    bytes = null;
    setUploadStatus(fileName, 5, 'Шифрование');
    const hash = await SC.sha256Hex(encrypted.ciphertext);
    await uploadMediaChunks(mediaId, profile.id, encrypted.ciphertext, hash,
      (percent) => setUploadStatus(fileName, percent, 'Загрузка'));
    const isImage = !isVoice && contentType.startsWith('image/');
    const kind = options.kind || (isImage ? 'image' : 'file');
    const thumb = isImage && !viewOnce ? await makeImageThumbnail(file) : {};
    const mediaPayload = {
      id: mediaId,
      fileName,
      contentType,
      size: plainSize,
      key: encrypted.key,
      nonce: encrypted.nonce,
      tag: encrypted.tag,
      width: thumb.width || 0,
      height: thumb.height || 0,
      durationMs: isVoice ? (Number(options.durationMs) || 0) : 0,
      thumbnailBase64: thumb.thumbnailBase64 || null,
      thumbnailContentType: thumb.thumbnailContentType || null,
    };
    const sentAtUnixMs = Date.now();
    const id = SC.newId();
    const text = isVoice ? 'Голосовое сообщение' : isImage ? 'Фото' : fileName;
    const payload = Object.assign(
      { text, caption, kind, sentAtUnixMs, media: mediaPayload },
      options.suppressReply ? {} : replyPayloadFields());
    if (viewOnce) payload.isOnce = true;
    if (albumId) {
      payload.albumId = albumId;
      payload.albumIndex = albumIndex;
      payload.albumCount = albumCount;
    }
    const envelope = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
      { id, sentAtUnixMs, text, payload });
    const selfPayload = Object.assign({}, payload, {
      syncPeerUsername: profile.username,
      syncPeerUserId: profile.id,
    });
    const selfCopy = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
      { id, sentAtUnixMs, text, payload: selfPayload });
    const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
    if (!result || !result.accepted) {
      throw new Error((result && result.error) || 'Сервер отклонил сообщение.');
    }
    const localUrl = URL.createObjectURL(file);
    state.mediaUrls.set(mediaId, localUrl);
    const preview = isVoice
      ? '🎤 Голосовое сообщение' + (replySnapshot ? '' : '')
      : (isImage ? '📷 Фото' : '📎 ' + fileName) + (caption ? '\n' + caption : '');
    const localMessage = {
      id,
      text: preview,
      rawText: text,
      kind,
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: 'доставлено',
      caption,
      reactions: [],
      edited: false,
      isOnce: viewOnce,
      media: mapPayloadMedia(mediaPayload),
    };
    if (albumId) {
      localMessage.albumId = albumId;
      localMessage.albumIndex = albumIndex;
      localMessage.albumCount = albumCount;
    }
    if (replySnapshot) {
      localMessage.replyToText = replySnapshot.replyToText;
      localMessage.replyToSender = replySnapshot.replyToSender;
    }
    conv.messages.push(localMessage);
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    if (!options.preserveInput) {
      $('messageInput').value = '';
      delete state.drafts[conv.key];
      autoResizeInput();
    }
    cancelReply();
    if (viewOnce) resetViewOnce();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    if (!options.suppressToast) {
      showToast(viewOnce ? 'Одноразовое вложение отправлено'
        : isVoice ? 'Голосовое отправлено'
        : kind === 'videocircle' ? 'Видеокружок отправлен'
        : 'Вложение отправлено', 'ok', 1800);
    }
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить вложение.', 'error', 5000);
  } finally {
    state.busy = false;
    hideUploadStatus();
    $('sendBtn').disabled = false;
    $('attachBtn').disabled = false;
    $('voiceBtn').disabled = false;
    $('messageInput').disabled = false;
    if (state.activeKey) {
      try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
    }
  }
}

async function sendFiles(fileList) {
  const files = Array.from(fileList || []).filter((file) => file && file.size > 0);
  if (files.length === 0) return;
  if (files.length > 10) {
    showToast('В одном альбоме можно отправить не более 10 вложений.', 'error', 4500);
    return;
  }
  if (state.viewOnceNext && files.length > 1) {
    showToast('Одноразовым можно отправить только одно вложение.', 'error', 3400);
    return;
  }
  if (files.length === 1) {
    await sendFile(files[0]);
    return;
  }
  if (state.busy) {
    showToast('Дождитесь завершения текущей отправки.', 'error');
    return;
  }
  const albumId = SC.newId();
  const caption = $('messageInput').value.trim().slice(0, 1024);
  let sent = 0;
  for (let index = 0; index < files.length; index += 1) {
    while (state.busy) {
      await new Promise((resolve) => setTimeout(resolve, 40));
    }
    const before = state.activeKey ? (state.conversations.get(state.activeKey)?.messages.length || 0) : 0;
    await sendFile(files[index], {
      albumId,
      albumIndex: index,
      albumCount: files.length,
      captionOverride: index === 0 ? caption : '',
      suppressReply: index > 0,
      suppressToast: true,
    });
    const after = state.activeKey ? (state.conversations.get(state.activeKey)?.messages.length || 0) : before;
    if (after > before) sent += 1;
  }
  if (sent > 0) showToast('Альбом отправлен', 'ok', 1800);
}

// ---------- Поиск по чату ----------
function messageSearchHaystack(msg) {
  if (msg.isOnce && !msg.outgoing) return '';
  return [msg.text, msg.rawText, msg.caption, msg.media && msg.media.fileName]
    .filter((v) => typeof v === 'string' && v)
    .join('\n')
    .toLowerCase();
}

function updateSearchCount(count) {
  const countEl = $('chatSearchCount');
  if (!countEl) return;
  if (!state.searchQuery.trim()) { countEl.textContent = ''; return; }
  if (!count) { countEl.textContent = '0'; return; }
  const index = Math.min(Math.max(0, state.searchIndex), count - 1);
  countEl.textContent = `${index + 1}/${count}`;
}

function openChatSearch() {
  if (!state.activeKey) return;
  $('chatSearchBar').hidden = false;
  const input = $('chatSearchInput');
  try { input.focus({ preventScroll: true }); input.select(); } catch { /* ignore */ }
  if (state.searchQuery) renderMessages();
}

function closeChatSearch(skipRender = false) {
  state.searchQuery = '';
  state.searchMatches = [];
  state.searchIndex = 0;
  const input = $('chatSearchInput');
  if (input) input.value = '';
  const countEl = $('chatSearchCount');
  if (countEl) countEl.textContent = '';
  const bar = $('chatSearchBar');
  if (bar) bar.hidden = true;
  if (!skipRender && state.activeKey) renderMessages();
}

function navigateSearch(delta) {
  if (!state.searchMatches.length) return;
  state.searchIndex = (state.searchIndex + delta + state.searchMatches.length) % state.searchMatches.length;
  renderMessages();
}

// ---------- Пересылка сообщений ----------
function forwardPreviewText(msg) {
  if (!msg) return '';
  if (msg.isOnce) return '🔥 Одноразовое сообщение';
  if (msg.media) {
    const name = msg.media.fileName || 'Вложение';
    const caption = String(msg.caption || '').trim();
    return (caption ? name + ' — ' + caption : name).slice(0, 400);
  }
  return String(msg.rawText || msg.text || '').replace(/\s+/g, ' ').trim().slice(0, 400);
}

function closeForwardPicker() {
  state.forwarding = null;
  $('forwardOverlay').hidden = true;
  $('forwardPreview').textContent = '';
  $('forwardList').textContent = '';
}

function renderForwardList(query = '') {
  const list = $('forwardList');
  list.textContent = '';
  const needle = String(query || '').trim().toLowerCase();
  const items = Array.from(state.conversations.values())
    .filter((conv) => conv.profile && conv.profile.id && conv.profile.encryptionPublicKey && conv.profile.signingPublicKey)
    .filter((conv) => !state.blocked.has(conv.key))
    .filter((conv) => {
      if (!needle) return true;
      const hay = [displayName(conv.profile), conv.profile.username, conv.profile.tag].filter(Boolean).join(' ').toLowerCase();
      return hay.includes(needle);
    })
    .sort((a, b) => (b.lastAt || 0) - (a.lastAt || 0) || displayName(a.profile).localeCompare(displayName(b.profile)));
  if (items.length === 0) {
    const empty = makeElement('div', 'forward-empty', state.conversations.size === 0
      ? 'Нет доступных чатов. Сначала найдите пользователя через поиск в левой панели.'
      : 'Чаты не найдены.');
    list.appendChild(empty);
    return;
  }
  for (const conv of items) {
    const button = makeElement('button', 'forward-item');
    button.type = 'button';
    button.disabled = !!state.busy;
    button.appendChild(makeAvatar(displayName(conv.profile), conv.profile));
    const main = makeElement('div', 'forward-main');
    main.appendChild(makeElement('div', 'forward-title', displayName(conv.profile)));
    const tag = conv.profile.tag ? '@' + conv.profile.tag : '@' + conv.profile.username;
    main.appendChild(makeElement('div', 'forward-sub', tag));
    button.appendChild(main);
    button.addEventListener('click', () => { forwardToConversation(conv).catch(() => {}); });
    list.appendChild(button);
  }
}

function openForwardPicker(conv, msg) {
  if (!conv || !msg) return;
  state.forwarding = { conversationKey: conv.key, messageId: msg.id };
  $('forwardPreview').textContent = forwardPreviewText(msg);
  $('forwardSearch').value = '';
  renderForwardList('');
  $('forwardOverlay').hidden = false;
  setTimeout(() => { try { $('forwardSearch').focus({ preventScroll: true }); } catch { /* ignore */ } }, 30);
}

async function forwardToConversation(target) {
  const fwd = state.forwarding;
  if (!fwd || !target || state.busy) return;
  if (state.blocked.has(target.key)) {
    showToast('Пользователь заблокирован — пересылка невозможна.', 'error', 2600);
    return;
  }
  const sourceConv = state.conversations.get(fwd.conversationKey);
  const sourceMsg = sourceConv ? sourceConv.messages.find((item) => item.id === fwd.messageId) : null;
  if (!sourceMsg) {
    closeForwardPicker();
    showToast('Исходное сообщение не найдено.', 'error');
    return;
  }
  const targetSelf = isSelfConversation(target);
  if (!targetSelf && (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected)) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  renderForwardList($('forwardSearch').value);
  try {
    let profile = target.profile;
    if (!targetSelf && (!profile.id || !profile.encryptionPublicKey || !profile.signingPublicKey)) {
      const fresh = await fetchProfile(profile.username);
      target.profile = mergeProfileFields(target.profile, fresh);
      profile = target.profile;
    }
    const sentAtUnixMs = Date.now();
    const id = SC.newId();
    const sourceKind = String(sourceMsg.kind || 'text');
    let payload;
    let localMessage;
    if (sourceMsg.media && sourceMsg.media.id) {
      const sourceMedia = sourceMsg.media;
      const fileName = sourceMedia.fileName || 'Файл';
      setUploadStatus(fileName, 5, 'Подготовка пересылки');
      const plaintext = await downloadMediaAndDecrypt(sourceMedia);
      const newMediaId = SC.newGuid();
      const encrypted = await SC.encryptMedia(plaintext, newMediaId);
      if (targetSelf) {
        setUploadStatus(fileName, 70, 'Сохранение');
        await saveSelfMediaCiphertext(newMediaId, encrypted.ciphertext);
      } else {
        const hash = await SC.sha256Hex(encrypted.ciphertext);
        await uploadMediaChunks(newMediaId, profile.id, encrypted.ciphertext, hash,
          (percent) => setUploadStatus(fileName, percent, 'Пересылка'));
      }
      const mediaPayload = {
        id: newMediaId,
        fileName,
        contentType: sourceMedia.contentType || 'application/octet-stream',
        size: plaintext.length,
        key: encrypted.key,
        nonce: encrypted.nonce,
        tag: encrypted.tag,
        width: Number(sourceMedia.width) || 0,
        height: Number(sourceMedia.height) || 0,
        durationMs: Number(sourceMedia.durationMs) || 0,
        thumbnailBase64: sourceMedia.thumbnailBase64 || null,
        thumbnailContentType: sourceMedia.thumbnailContentType || null,
        local: targetSelf,
      };
      const contentType = mediaPayload.contentType;
      const kind = ['image', 'video', 'videocircle', 'voice', 'file'].includes(sourceKind)
        ? sourceKind
        : (contentType.startsWith('image/') ? 'image' : contentType.startsWith('video/') ? 'video' : 'file');
      const text = sourceMsg.rawText || (kind === 'image' ? 'Фото'
        : kind === 'voice' ? 'Голосовое сообщение'
        : (kind === 'video' || kind === 'videocircle') ? 'Видео' : fileName);
      const caption = sourceMsg.caption || '';
      payload = { text, kind, sentAtUnixMs, caption, media: mediaPayload };
      const localUrl = URL.createObjectURL(new Blob([plaintext], { type: contentType }));
      state.mediaUrls.set(newMediaId, localUrl);
      localMessage = {
        id,
        text: formatPayloadText(payload),
        rawText: text,
        kind,
        sentAt: sentAtUnixMs,
        outgoing: true,
        status: targetSelf ? 'сохранено' : 'доставлено',
        caption,
        reactions: [],
        edited: false,
        media: mapPayloadMedia(mediaPayload),
      };
    } else {
      const text = String(sourceMsg.rawText || sourceMsg.text || '').trim();
      if (!text) throw new Error('Это сообщение нельзя переслать.');
      const kind = (sourceKind === 'sticker' || sourceKind === 'poll') ? sourceKind : 'text';
      payload = { text, kind, sentAtUnixMs };
      localMessage = {
        id,
        text: formatPayloadText(payload),
        rawText: text,
        kind,
        sentAt: sentAtUnixMs,
        outgoing: true,
        status: targetSelf ? 'сохранено' : 'доставлено',
        reactions: [],
        edited: false,
      };
    }
    if (targetSelf) {
      target.messages.push(localMessage);
      target.messages.sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
      target.lastAt = Math.max(target.lastAt || 0, sentAtUnixMs);
      saveCacheSoon();
      renderConversations();
      if (state.activeKey === target.key) renderMessages();
      closeForwardPicker();
      showToast('Сохранено в «Избранном»', 'ok', 1800);
      return;
    }
    const envelope = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
      { id, sentAtUnixMs, text: payload.text, payload });
    const selfPayload = Object.assign({}, payload, {
      syncPeerUsername: profile.username,
      syncPeerUserId: profile.id,
    });
    const selfCopy = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
      { id, sentAtUnixMs, text: payload.text, payload: selfPayload });
    const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
    if (!result || !result.accepted) {
      throw new Error((result && result.error) || 'Сервер отклонил сообщение.');
    }
    target.messages.push(localMessage);
    target.messages.sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
    target.lastAt = Math.max(target.lastAt || 0, sentAtUnixMs);
    saveCacheSoon();
    renderConversations();
    if (state.activeKey === target.key) renderMessages();
    closeForwardPicker();
    showToast('Сообщение переслано', 'ok', 1800);
  } catch (err) {
    renderForwardList($('forwardSearch').value);
    showToast(err && err.message ? err.message : 'Не удалось переслать сообщение.', 'error', 5000);
  } finally {
    state.busy = false;
    hideUploadStatus();
    $('sendBtn').disabled = false;
    $('attachBtn').disabled = !!state.editing || !!state.forwarding;
    $('voiceBtn').disabled = !!state.editing;
    $('messageInput').disabled = false;
  }
}

function pollField(object, ...names) {
  for (const name of names) {
    if (object && object[name] !== undefined && object[name] !== null) return object[name];
  }
  return undefined;
}

function parseJsonFlexible(value) {
  if (value && typeof value === 'object') return value;
  if (typeof value !== 'string' || !value.trim()) return null;
  try {
    let parsed = JSON.parse(value);
    if (typeof parsed === 'string') {
      try { parsed = JSON.parse(parsed); } catch { /* ignore */ }
    }
    return parsed;
  } catch {
    return null;
  }
}

function normalizePollIndexes(indexes, count = Number.MAX_SAFE_INTEGER) {
  if (!Array.isArray(indexes)) return [];
  const out = [];
  for (const raw of indexes) {
    const index = Number(raw);
    if (!Number.isInteger(index) || index < 0 || index >= count) continue;
    if (!out.includes(index)) out.push(index);
  }
  out.sort((a, b) => a - b);
  return out;
}

function stablePollId(question, options) {
  const text = question + '\n' + options.join('\n');
  let hash = 2166136261;
  for (let i = 0; i < text.length; i += 1) {
    hash ^= text.charCodeAt(i);
    hash = Math.imul(hash, 16777619);
  }
  return 'poll-' + (hash >>> 0).toString(16);
}

function parsePollData(value) {
  let object = parseJsonFlexible(value);
  if (!object || typeof object !== 'object') return null;
  let guard = 0;
  while (guard < 4 && object && typeof object === 'object' &&
         !pollField(object, 'Options', 'options') &&
         (pollField(object, 'poll') || pollField(object, 'data'))) {
    object = pollField(object, 'poll') || pollField(object, 'data');
    if (typeof object === 'string') object = parseJsonFlexible(object);
    guard += 1;
  }
  if (!object || typeof object !== 'object') return null;
  const question = String(pollField(object, 'Question', 'question') || '').trim();
  if (!question) return null;
  const rawOptions = pollField(object, 'Options', 'options');
  const options = [];
  if (Array.isArray(rawOptions)) {
    for (const item of rawOptions) {
      const text = typeof item === 'string'
        ? item
        : String(pollField(item, 'Text', 'text', 'Option', 'option') || '');
      if (text.trim()) options.push(text.trim());
    }
  } else if (rawOptions && typeof rawOptions === 'object') {
    for (const item of Object.values(rawOptions)) {
      const text = typeof item === 'string' ? item : String(pollField(item, 'Text', 'text') || '');
      if (text.trim()) options.push(text.trim());
    }
  }
  if (options.length === 0) return null;
  let id = String(pollField(object, 'Id', 'id', 'PollId', 'pollId') || '').trim();
  if (!id) id = stablePollId(question, options);
  const isQuiz = !!pollField(object, 'IsQuiz', 'isQuiz');
  const allowMultiple = !!pollField(object, 'AllowMultiple', 'allowMultiple', 'Multiple', 'multiple');
  const revealRaw = pollField(object, 'RevealAfterVote', 'revealAfterVote');
  const revealAfterVote = revealRaw === undefined ? true : !!revealRaw;
  const rawCorrect = pollField(object, 'CorrectOptionIndexes', 'correctOptionIndexes', 'CorrectIndexes', 'correctIndexes', 'Correct', 'correct');
  const correctIndexes = normalizePollIndexes(Array.isArray(rawCorrect) ? rawCorrect : (rawCorrect !== undefined ? [rawCorrect] : []), options.length);
  return { id, question, options, isQuiz, allowMultiple, revealAfterVote, correctIndexes };
}

function parsePollVote(value) {
  const object = parseJsonFlexible(value);
  if (!object || typeof object !== 'object') return null;
  const pollId = String(pollField(object, 'PollId', 'pollId') || '').trim();
  if (!pollId) return null;
  const rawIndexes = pollField(object, 'OptionIndexes', 'optionIndexes');
  let indexes;
  if (Array.isArray(rawIndexes)) {
    indexes = normalizePollIndexes(rawIndexes);
  } else {
    const index = Number(pollField(object, 'OptionIndex', 'optionIndex'));
    indexes = Number.isInteger(index) && index >= 0 ? [index] : [];
  }
  return { pollId, indexes };
}

function computePollTally(conv, poll) {
  const votes = new Map();
  const pollVoteMessages = conv.messages
    .filter((m) => m.kind === 'pollvote')
    .slice()
    .sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
  for (const message of pollVoteMessages) {
    const vote = parsePollVote(message.rawText || message.text);
    if (!vote || keyOf(vote.pollId) !== keyOf(poll.id)) continue;
    const voter = message.outgoing ? state.user.username : conv.profile.username;
    const voterKey = keyOf(voter);
    const indexes = normalizePollIndexes(vote.indexes, poll.options.length);
    if (indexes.length === 0) votes.delete(voterKey);
    else votes.set(voterKey, indexes);
  }
  const counts = new Array(poll.options.length).fill(0);
  let voterCount = 0;
  for (const indexes of votes.values()) {
    if (indexes.length === 0) continue;
    voterCount += 1;
    for (const index of indexes) {
      if (index >= 0 && index < counts.length) counts[index] += 1;
    }
  }
  const percents = counts.map((count) => voterCount > 0 ? Math.round(count * 1000 / voterCount) / 10 : 0);
  const mySelection = votes.get(keyOf(state.user.username)) || [];
  return { votes, counts, percents, voterCount, mySelection, hasVoted: mySelection.length > 0 };
}

function gradeQuiz(poll, selectedIndexes) {
  if (!poll.isQuiz) return '';
  const selected = normalizePollIndexes(selectedIndexes, poll.options.length);
  if (selected.length === 0) return 'unanswered';
  const correct = normalizePollIndexes(poll.correctIndexes, poll.options.length);
  if (correct.length === 0) return 'incorrect';
  if (!poll.allowMultiple) {
    return selected.length === 1 && correct.length === 1 && selected[0] === correct[0] ? 'correct' : 'incorrect';
  }
  return selected.length === correct.length && selected.every((value, index) => value === correct[index])
    ? 'correct' : 'incorrect';
}

function renderPollInto(bubble, conv, pollMessage, poll, options = {}) {
  bubble.classList.add('poll-msg');
  const card = makeElement('div', 'poll-card-inner');
  const isCreator = options.isCreator !== undefined ? !!options.isCreator : !!pollMessage.outgoing;
  const tally = options.tally || computePollTally(conv, poll);
  const vote = typeof options.onVote === 'function'
    ? options.onVote
    : (indexes) => { sendPollVote(conv, pollMessage, poll, indexes).catch(() => {}); };
  const revealed = isCreator || (tally.hasVoted && poll.revealAfterVote !== false);
  if (poll.isQuiz || poll.allowMultiple) {
    const badge = poll.isQuiz
      ? (poll.allowMultiple ? 'Викторина · несколько ответов' : 'Викторина')
      : 'Несколько ответов';
    card.appendChild(makeElement('div', 'poll-badge', badge));
  }
  card.appendChild(makeElement('div', 'poll-question', poll.question));
  let picks = state.pollPicks.get(pollMessage.id);
  if (!(picks instanceof Set)) {
    picks = new Set(tally.mySelection);
    state.pollPicks.set(pollMessage.id, picks);
  }
  const optionsWrap = makeElement('div', 'poll-options');
  for (let index = 0; index < poll.options.length; index += 1) {
    const selected = poll.allowMultiple ? picks.has(index) : tally.mySelection.includes(index);
    const isCorrect = poll.isQuiz && poll.correctIndexes.includes(index);
    const wrongSelected = poll.isQuiz && revealed && !isCorrect && tally.mySelection.includes(index);
    const option = makeElement('button', 'poll-option');
    option.type = 'button';
    if (selected) option.classList.add('selected');
    if (revealed && isCorrect) option.classList.add('correct');
    if (wrongSelected) option.classList.add('wrong');
    if (revealed) {
      const bar = makeElement('div', 'poll-option-bar');
      bar.style.width = Math.max(0, Math.min(100, tally.percents[index] || 0)) + '%';
      option.appendChild(bar);
    }
    const top = makeElement('div', 'poll-option-top');
    const text = makeElement('span', 'poll-option-text', poll.options[index]);
    if (poll.isQuiz && revealed && isCorrect) text.appendChild(makeElement('span', 'poll-option-mark', ' ✓'));
    else if (poll.isQuiz && revealed && wrongSelected) text.appendChild(makeElement('span', 'poll-option-mark', ' ✗'));
    top.appendChild(text);
    if (revealed) {
      top.appendChild(makeElement('span', 'poll-option-percent', `${tally.counts[index]} · ${String(tally.percents[index]).replace('.', ',')}%`));
    }
    option.appendChild(top);
    option.addEventListener('click', (event) => {
      event.stopPropagation();
      if (poll.allowMultiple) {
        if (picks.has(index)) picks.delete(index);
        else picks.add(index);
        state.pollPicks.set(pollMessage.id, picks);
        renderMessages();
      } else {
        vote([index]);
      }
    });
    optionsWrap.appendChild(option);
  }
  card.appendChild(optionsWrap);
  const footer = makeElement('div', 'poll-footer');
  const total = makeElement('span', null, 'Всего голосов: ' + tally.voterCount);
  footer.appendChild(total);
  if (poll.isQuiz && revealed && tally.hasVoted) {
    const grade = gradeQuiz(poll, tally.mySelection);
    if (grade === 'correct' || grade === 'incorrect') {
      footer.appendChild(makeElement('span', 'poll-quiz-result ' + (grade === 'correct' ? 'correct' : 'wrong'), grade === 'correct' ? 'Верно!' : 'Неверно'));
    }
  }
  if (poll.allowMultiple) {
    const submit = makeElement('button', 'poll-vote-btn', tally.hasVoted ? 'Изменить голос' : 'Голосовать');
    submit.type = 'button';
    submit.disabled = picks.size === 0;
    submit.addEventListener('click', (event) => {
      event.stopPropagation();
      if (picks.size === 0) return;
      const values = Array.from(picks).sort((a, b) => a - b);
      vote(values);
    });
    footer.appendChild(submit);
  }
  card.appendChild(footer);
  bubble.appendChild(card);
}

function groupMessagesForRender(messages, query) {
  if (query) return messages.map((message) => ({ albumId: null, messages: [message] }));
  const groups = [];
  for (const message of messages) {
    const albumId = message.albumId && message.media ? String(message.albumId) : null;
    if (albumId) {
      const last = groups[groups.length - 1];
      if (last && last.albumId === albumId) {
        last.messages.push(message);
      } else {
        groups.push({ albumId, messages: [message] });
      }
    } else {
      groups.push({ albumId: null, messages: [message] });
    }
  }
  for (const group of groups) {
    if (!group.albumId) continue;
    group.messages.sort((a, b) => (Number(a.albumIndex) || 0) - (Number(b.albumIndex) || 0) || (a.sentAt - b.sentAt));
  }
  return groups;
}

function renderAlbumInto(bubble, conv, messages) {
  bubble.classList.add('album-msg');
  const grid = makeElement('div', 'album-grid count-' + Math.min(messages.length, 4));
  for (const message of messages) {
    const tile = makeElement('div', 'album-tile');
    if (message.media && message.media.id) renderMediaInto(tile, message, conv);
    else tile.appendChild(makeElement('div', 'album-caption', message.text || ''));
    grid.appendChild(tile);
  }
  bubble.appendChild(grid);
  const caption = messages.map((m) => m.caption || '').find((value) => value.trim());
  if (caption) bubble.appendChild(makeElement('div', 'album-caption', caption));
}

function renderMessages() {
  refreshCallChatIfOpen();
  if (state.activeSpaceId) {
    renderSpaceMessages();
    return;
  }
  const container = $('messages');
  container.textContent = '';
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv) return;
  if (!state.activeSpaceId && state.blocked.has(conv.key)) {
    container.appendChild(makeElement('div', 'blocked-banner',
      '🚫 Пользователь заблокирован. Разблокируйте его в меню чата «⋯», чтобы отправлять сообщения и получать новые.'));
  }
  const baseMessages = conv.messages.filter((m) => m.kind !== 'pollvote');
  if (baseMessages.length === 0) {
    state.searchMatches = [];
    updateSearchCount(0);
    const empty = document.createElement('div');
    empty.className = 'messages-empty';
    empty.textContent = 'Сообщений пока нет. Напишите первым — сообщение будет зашифровано в браузере.';
    container.appendChild(empty);
    return;
  }
  const query = state.searchQuery.trim().toLowerCase();
  const visibleMessages = query
    ? baseMessages.filter((m) => messageSearchHaystack(m).includes(query))
    : baseMessages;
  state.searchMatches = query ? visibleMessages.map((m) => m.id) : [];
  if (state.searchIndex >= visibleMessages.length) state.searchIndex = 0;
  updateSearchCount(visibleMessages.length);
  if (query && visibleMessages.length === 0) {
    const empty = document.createElement('div');
    empty.className = 'messages-empty';
    empty.textContent = 'По запросу ничего не найдено.';
    container.appendChild(empty);
    return;
  }
  const currentSearchId = query ? state.searchMatches[state.searchIndex] : null;
  const jumpId = state.focusMessageId || currentSearchId;
  const groups = groupMessagesForRender(visibleMessages, query);
  let currentDay = null;
  for (const group of groups) {
    const msg = group.messages[0];
    const isAlbum = group.messages.length > 1;
    const isCurrent = jumpId && group.messages.some((item) => item.id === jumpId);
    const selectionActive = state.selectionMode;
    const groupSelected = selectionActive && group.messages.every((item) => state.selectedIds.has(item.id));
    const day = formatDay(msg.sentAt);
    if (day !== currentDay) {
      currentDay = day;
      const sep = document.createElement('div');
      sep.className = 'day-sep';
      sep.textContent = day;
      container.appendChild(sep);
    }
    const incomingViewOnce = !!msg.isOnce && !msg.outgoing;
    const bubble = document.createElement('div');
    bubble.className = 'msg ' + (msg.outgoing ? 'out' : 'in') +
      (isAlbum ? ' album-msg' : '') +
      (msg.isOnce ? ' view-once-msg' : '') +
      (!isAlbum && msg.kind === 'sticker' && !msg.media ? ' sticker-msg' : '') +
      (selectionActive ? ' selectable' : '') +
      (groupSelected ? ' selected-msg' : '') +
      (isCurrent ? ' search-current' : '');
    bubble.dataset.messageId = msg.id;
    if (selectionActive) {
      bubble.appendChild(makeElement('div', 'msg-select-box', groupSelected ? '✓' : ''));
      bubble.addEventListener('click', (event) => {
        if (!state.selectionMode) return;
        event.preventDefault();
        event.stopPropagation();
        const ids = group.messages.map((item) => item.id);
        const allSelected = ids.every((id) => state.selectedIds.has(id));
        if (allSelected) ids.forEach((id) => state.selectedIds.delete(id));
        else ids.forEach((id) => state.selectedIds.add(id));
        updateSelectionUi();
        renderMessages();
      }, true);
    }
    if (msg.replyToText) {
      const quote = document.createElement('div');
      quote.className = 'msg-reply';
      const who = msg.replyToSender ? msg.replyToSender + ': ' : '';
      quote.textContent = who + msg.replyToText;
      bubble.appendChild(quote);
    }
    if (incomingViewOnce) {
      const card = makeElement('div', 'view-once-card');
      card.appendChild(makeElement('div', 'view-once-icon', '🔥'));
      card.appendChild(makeElement('div', 'view-once-title', 'Одноразовое сообщение'));
      const openBtn = makeElement('button', 'view-once-open-btn', '👁 Открыть один раз');
      openBtn.type = 'button';
      openBtn.addEventListener('click', (event) => {
        event.stopPropagation();
        openViewOnceMessage(conv, msg).catch(() => {});
      });
      card.appendChild(openBtn);
      bubble.appendChild(card);
    } else if (msg.isOnce) {
      bubble.appendChild(makeElement('div', 'view-once-badge', '🔥 Одноразовое · исчезнет после просмотра'));
      if (isAlbum) {
        renderAlbumInto(bubble, conv, group.messages);
      } else if (msg.kind === 'sticker' && !msg.media) {
        bubble.appendChild(makeElement('div', 'sticker-glyph', msg.text || msg.rawText || ''));
      } else if (msg.kind === 'poll') {
        const poll = parsePollData(msg.rawText || msg.text);
        if (poll) renderPollInto(bubble, conv, msg, poll);
        else bubble.appendChild(makeElement('div', 'msg-text', '📊 Опрос'));
      } else if (msg.media && msg.media.id) {
        renderMediaInto(bubble, msg, conv);
      } else {
        const text = document.createElement('div');
        text.className = 'msg-text';
        text.textContent = msg.text;
        bubble.appendChild(text);
      }
    } else if (isAlbum) {
      renderAlbumInto(bubble, conv, group.messages);
    } else if (msg.kind === 'sticker' && !msg.media) {
      bubble.appendChild(makeElement('div', 'sticker-glyph', msg.text || msg.rawText || ''));
    } else if (msg.kind === 'poll') {
      const poll = parsePollData(msg.rawText || msg.text);
      if (poll) renderPollInto(bubble, conv, msg, poll);
      else bubble.appendChild(makeElement('div', 'msg-text', '📊 Опрос'));
    } else if (msg.media && msg.media.id) {
      renderMediaInto(bubble, msg, conv);
    } else {
      const text = document.createElement('div');
      text.className = 'msg-text';
      text.textContent = msg.text;
      bubble.appendChild(text);
    }
    if (!incomingViewOnce && !isAlbum && msg.caption) {
      const caption = document.createElement('div');
      caption.className = 'msg-caption';
      caption.textContent = msg.caption;
      bubble.appendChild(caption);
    }
    renderReactionsInto(bubble, conv, msg);
    const foot = document.createElement('div');
    foot.className = 'msg-foot';
    const time = document.createElement('div');
    time.className = 'msg-time' + (msg.outgoing && msg.status === 'ожидает отправки' ? ' msg-status-queued' : '');
    time.textContent = formatMsgTime(msg.sentAt) +
      (msg.edited ? ' · изм.' : '') +
      (msg.outgoing ? ' · ' + (msg.status || 'доставлено') : '');
    foot.appendChild(time);
    foot.appendChild(renderMessageTools(conv, msg, bubble));
    bubble.appendChild(foot);
    container.appendChild(bubble);
  }
  requestAnimationFrame(() => {
    if (jumpId) {
      const hit = container.querySelector('.msg.search-current');
      if (hit) {
        try { hit.scrollIntoView({ block: 'center', behavior: 'smooth' }); }
        catch { container.scrollTop = Math.max(0, hit.offsetTop - container.clientHeight / 2); }
        return;
      }
    }
    container.scrollTop = container.scrollHeight;
  });
  scheduleAutoLoadImages();
}

function openConversation(key) {
  const conv = state.conversations.get(key);
  if (!conv) return;
  closeDossierPanel();
  closeSpaceComments();
  closeSpaceMentionMenu();
  const previousKey = state.activeKey;
  if (previousKey && !state.editing) {
    const previousValue = $('messageInput').value;
    if (previousValue.trim()) state.drafts[previousKey] = previousValue.slice(0, 4096);
    else delete state.drafts[previousKey];
  }
  if (state.recorder) cancelVoiceRecording();
  closeChatSearch(true);
  closeEmojiPanel();
  closeScheduleMessageOverlay();
  resetViewOnce();
  clearSelectionState();
  cancelReply();
  cancelEdit(true);
  state.activeSpaceId = null;
  state.activeTopicId = null;
  state.spaceTopicsOpen = false;
  state.spaceEditing = null;
  state.spaceReply = null;
  state.spaceManageSpaceId = null;
  state.activeKey = key;
  state.focusSpaceMessageId = null;
  $('spaceToolbar').hidden = true;
  $('spaceTopicsPanel').hidden = true;
  if ($('spaceScheduleBtn')) $('spaceScheduleBtn').hidden = true;
  const selfChatButtons = isSelfConversation(conv);
  if ($('viewOnceBtn')) { $('viewOnceBtn').hidden = selfChatButtons; $('viewOnceBtn').disabled = false; }
  if ($('videoCircleBtn')) { $('videoCircleBtn').hidden = selfChatButtons; $('videoCircleBtn').disabled = false; }
  if ($('scheduleMsgBtn')) { $('scheduleMsgBtn').hidden = false; $('scheduleMsgBtn').disabled = false; }
  if ($('chatDossierBtn')) $('chatDossierBtn').hidden = false;
  $('chatAvatar').classList.add('clickable');
  $('chatName').classList.add('clickable');
  renderSpaces();
  if ($('multiSelectBtn')) $('multiSelectBtn').disabled = false;
  callUpdateControls(conv);
  conv.unread = 0;
  $('emptyState').hidden = true;
  $('chatView').hidden = false;
  $('typingIndicator').hidden = true;
  const avatarEl = $('chatAvatar');
  avatarEl.className = 'avatar';
  fillAvatar(avatarEl, conversationName(conv), conv.profile);
  $('chatName').textContent = conversationName(conv);
  if (isSelfConversation(conv)) {
    $('chatSub').textContent = 'Сохранённые сообщения · локально в этом браузере';
    $('e2eePill').textContent = '🔒 Локально';
  } else {
    updateActiveChatHeader(conv);
    $('e2eePill').textContent = '🔒 E2EE';
  }
  $('messageInput').value = state.drafts[key] || '';
  $('messageInput').placeholder = 'Сообщение…';
  $('messageInput').disabled = false;
  $('sendBtn').disabled = false;
  $('attachBtn').disabled = false;
  $('voiceBtn').disabled = false;
  if ($('pollBtn')) $('pollBtn').disabled = false;
  updateBlockedControls(conv);
  autoResizeInput();
  document.body.classList.add('chat-open');
  renderConversations();
  renderMessages();
  renderScheduledPrivateBar();
  saveCacheSoon();
  const readIds = conv.messages.filter((m) => !m.outgoing && m.kind !== 'pollvote').map((m) => m.id);
  if (readIds.length && state.settings.sendReadReceipts !== false) {
    if (state.hub && state.hub.state === signalR.HubConnectionState.Connected) {
      state.hub.invoke('ReadMessages', readIds).catch(() => {});
    }
  }
  setTimeout(() => { try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ } }, 50);
}

function closeConversationOnMobile() {
  closeDossierPanel();
  closeEmojiPanel();
  closeScheduleMessageOverlay();
  resetViewOnce();
  cancelCircleRecording(true);
  if (state.activeKey && !state.editing) {
    const value = $('messageInput').value;
    if (value.trim()) state.drafts[state.activeKey] = value.slice(0, 4096);
    else delete state.drafts[state.activeKey];
    saveCacheSoon();
  }
  closeChatSearch(true);
  const hadSpace = !!state.activeSpaceId;
  state.activeSpaceId = null;
  state.activeTopicId = null;
  state.activeKey = null;
  state.spaceEditing = null;
  state.spaceReply = null;
  state.spaceTopicsOpen = false;
  state.spaceManageSpaceId = null;
  $('spaceToolbar').hidden = true;
  $('spaceTopicsPanel').hidden = true;
  $('spaceManageOverlay').hidden = true;
  if ($('spaceScheduleBtn')) $('spaceScheduleBtn').hidden = true;
  document.body.classList.remove('chat-open');
  $('chatView').hidden = true;
  $('emptyState').hidden = false;
  if (hadSpace) renderSpaces();
  renderConversations();
  renderScheduledPrivateBar();
}

function autoResizeInput() {
  const input = $('messageInput');
  input.style.height = '0px';
  input.style.height = Math.min(Math.max(input.scrollHeight, 42), 132) + 'px';
}

async function sendActiveMessage() {
  if (state.activeSpaceId) {
    await sendActiveSpaceMessage();
    return;
  }
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || state.busy) return;
  if (!isSelfConversation(conv) && state.blocked.has(conv.key)) {
    showToast('Пользователь заблокирован. Разблокируйте его в меню чата.', 'error', 2600);
    return;
  }
  const input = $('messageInput');
  const text = input.value.trim();
  if (state.editing) {
    await submitEdit(conv, text);
    return;
  }
  if (!text) return;
  if (isSelfConversation(conv)) {
    const replyFields = replyPayloadFields();
    const replySnapshot = state.replyTo ? {
      replyToText: state.replyTo.text,
      replyToSender: state.replyTo.sender,
    } : null;
    const sentAtUnixMs = Date.now();
    const localMessage = {
      id: SC.newId(),
      text,
      rawText: text,
      kind: 'text',
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: 'сохранено',
      reactions: [],
      edited: false,
    };
    if (replySnapshot) {
      localMessage.replyToText = replySnapshot.replyToText;
      localMessage.replyToSender = replySnapshot.replyToSender;
    }
    conv.messages.push(localMessage);
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    input.value = '';
    delete state.drafts[conv.key];
    autoResizeInput();
    cancelReply();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    return;
  }
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    const replyFields = replyPayloadFields();
    const replySnapshot = state.replyTo ? {
      replyToText: state.replyTo.text,
      replyToSender: state.replyTo.sender,
    } : null;
    const sentAtUnixMs = Date.now();
    const id = SC.newId();
    const viewOnce = !!state.viewOnceNext;
    const payload = Object.assign({ text, kind: 'text', sentAtUnixMs }, replyFields,
      viewOnce ? { isOnce: true } : {});
    const queued = {
      id,
      text,
      rawText: text,
      kind: 'text',
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: 'ожидает отправки',
      reactions: [],
      edited: false,
    };
    if (viewOnce) queued.isOnce = true;
    if (replySnapshot) {
      queued.replyToText = replySnapshot.replyToText;
      queued.replyToSender = replySnapshot.replyToSender;
    }
    conv.messages.push(queued);
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    state.outbox.push({ id, conversationKey: conv.key, text, sentAt: sentAtUnixMs, payload });
    input.value = '';
    delete state.drafts[conv.key];
    autoResizeInput();
    cancelReply();
    resetViewOnce();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    showToast('Нет сети — сообщение поставлено в очередь', 'ok', 2300);
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  try {
    let profile = conv.profile;
    if (!profile.id || !profile.encryptionPublicKey || !profile.signingPublicKey) {
      const fresh = await fetchProfile(profile.username);
      conv.profile = mergeProfileFields(conv.profile, fresh);
      profile = conv.profile;
      renderConversations();
      fillAvatar($('chatAvatar'), displayName(conv.profile), conv.profile);
      $('chatName').textContent = displayName(conv.profile);
    }
    const sentAtUnixMs = Date.now();
    const id = SC.newId();
    const viewOnce = !!state.viewOnceNext;
    const replyFields = replyPayloadFields();
    const replySnapshot = state.replyTo ? {
      replyToText: state.replyTo.text,
      replyToSender: state.replyTo.sender,
    } : null;
    const messagePayload = Object.assign({ text, kind: 'text', sentAtUnixMs }, replyFields,
      viewOnce ? { isOnce: true } : {});
    const envelope = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
      { id, sentAtUnixMs, text, payload: messagePayload });
    const selfPayload = Object.assign({}, messagePayload, {
      syncPeerUsername: profile.username,
      syncPeerUserId: profile.id,
    });
    const selfCopy = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
      { id, sentAtUnixMs, payload: selfPayload });
    const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
    if (!result || !result.accepted) {
      throw new Error((result && result.error) || 'Сервер отклонил сообщение.');
    }
    const localMessage = {
      id,
      text,
      rawText: text,
      kind: 'text',
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: 'доставлено',
      reactions: [],
      edited: false,
    };
    if (viewOnce) localMessage.isOnce = true;
    if (replySnapshot) {
      localMessage.replyToText = replySnapshot.replyToText;
      localMessage.replyToSender = replySnapshot.replyToSender;
    }
    conv.messages.push(localMessage);
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    input.value = '';
    delete state.drafts[conv.key];
    autoResizeInput();
    cancelReply();
    resetViewOnce();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    if (viewOnce) showToast('Одноразовое сообщение отправлено', 'ok', 1700);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить сообщение.', 'error');
  } finally {
    state.busy = false;
    $('sendBtn').disabled = false;
    $('attachBtn').disabled = false;
    $('voiceBtn').disabled = false;
    $('messageInput').disabled = false;
    if (state.activeKey) $('messageInput').focus({ preventScroll: true });
  }
}

// ---------- Session flow ----------
async function resetForAuth() {
  clearTimeout(state.saveTimer);
  clearTimeout(state.autoLogoutTimer);
  state.autoLogoutTimer = null;
  clearTimeout(state.contactMetaTimer);
  clearTimeout(state.contactMetaSyncTimer);
  state.contactMetaTimer = null;
  state.contactMetaSyncTimer = null;
  clearInterval(state.spaceScheduledTimer);
  state.spaceScheduledTimer = null;
  cancelQrPairing();
  if (state.pinResolver) {
    try { state.pinResolver(); } catch { /* ignore */ }
    state.pinResolver = null;
  }
  document.querySelectorAll('.contact-editor-overlay,.pin-dialog-overlay').forEach((node) => node.remove());
  document.body.classList.remove('privacy-blurred');
  clearTimeout(state.typingTimer);
  clearTimeout(state.typingHideTimer);
  clearTimeout(state.historySyncTimer);
  state.historySyncTimer = null;
  clearTimeout(state.syncEventsTimer);
  state.syncEventsTimer = null;
  clearInterval(state.syncPollTimer);
  state.syncPollTimer = null;
  state.syncingHistory = false;
  state.syncAgain = false;
  state.syncingEvents = false;
  state.syncEventsAgain = false;
  closeVideoPlayer();
  state.videoOpening = null;
  closeMiniPlayer();
  if (state.detachedPopup) {
    try { if (!state.detachedPopup.window.closed) state.detachedPopup.window.close(); } catch { /* ignore */ }
    state.detachedPopup = null;
  }
  closeForwardPicker();
  closeDossierPanel();
  closeSpaceComments();
  closeSpaceMentionMenu();
  state.spaceSeenViewers.clear();
  closeSpaceComments();
  closeSpaceMentionMenu();
  if ($('chatDossierBtn')) $('chatDossierBtn').hidden = true;
  closeSettings();
  closeChatSearch(true);
  closePollCreate();
  closeEmojiPanel();
  closeGlobalSearch();
  clearSelectionState();
  closeStoryViewer();
  closeStoryCompose();
  closeSpaceCreate();
  closeFolderManager();
  closeConversationMenu();
  clearTimeout(state.archiveUploadTimer);
  state.archiveUploadTimer = null;
  state.archiveUploading = false;
  state.archiveUploadAgain = false;
  state.archivePending = false;
  clearInterval(state.storyPollTimer);
  state.storyPollTimer = null;
  for (const url of state.mediaUrls.values()) {
    try { URL.revokeObjectURL(url); } catch { /* ignore */ }
  }
  state.mediaUrls.clear();
  state.mediaLoading.clear();
  state.mediaFailed.clear();
  clearTimeout(state.autoLoadTimer);
  state.autoLoadTimer = null;
  cancelReply();
  state.recordSendAfterStop = false;
  cancelEdit(true);
  if (state.recorder) {
    try { state.recorder.stop(); } catch { /* ignore */ }
  }
  resetRecorderUi();
  hideUploadStatus();
  $('fileInput').value = '';
  if (state.hub) {
    try { await state.hub.stop(); } catch { /* ignore */ }
  }
  state.token = null;
  state.user = null;
  state.identity = null;
  state.password = null;
  state.hub = null;
  state.incomingReady = null;
  state.resolveIncomingReady = null;
  state.incomingQueue = Promise.resolve();
  state.profiles.clear();
  state.conversations.clear();
  state.activeKey = null;
  state.cacheKey = null;
  state.cacheSaltKey = null;
  state.cacheDataKey = null;
  state.busy = false;
  state.drafts = {};
  state.settingsAvatarDraft = undefined;
  state.settingsCoverDraft = undefined;
  state.viewOnceNext = false;
  state.viewOnceOpening = null;
  cancelCircleRecording(true);
  state.scheduledPrivateMessages = [];
  state.scheduleMessageDraft = '';
  state.flushingScheduledPrivate = false;
  state.customPacks = [];
  revokePackUrls();
  state.forwarding = null;
  state.searchQuery = '';
  state.searchMatches = [];
  state.searchIndex = 0;
  state.folderFilter = 'all';
  state.pollPicks.clear();
  state.emojiPanelOpen = false;
  state.emojiTab = 'emoji';
  state.emojiCategory = 0;
  state.pollOptionRows = [];
  state.outbox = [];
  state.flushingOutbox = false;
  state.selectionMode = false;
  state.selectedIds.clear();
  state.focusMessageId = null;
  state.focusSpaceMessageId = null;
  state.blocked.clear();
  state.hiddenUnlocked = false;
  state.folders = [];
  state.spaceTopics = new Map();
  state.spaceTopicsOpen = false;
  state.spaceMembers = new Map();
  state.spaceManageSpaceId = null;
  state.spaceEditing = null;
  state.spaceReply = null;
  state.scheduledSpacePosts = [];
  state.activeTopicId = null;
  state.qr = null;
  state.videoOpening = null;
  state.dossier.tab = 'profile';
  state.dossier.filter = 'all';
  state.dossier.query = '';
  state.dossier.grid = false;
  state.dossier.open = false;
  state.dossier.photoQueueRunning = false;
  state.dossier.conversationKey = '';
  clearTimeout(state.dossierRefreshTimer);
  state.dossierRefreshTimer = null;
  state.folderEditing = null;
  state.archiveVersion = 0;
  state.spaces.clear();
  state.spaceKeys.clear();
  state.spaceMessages.clear();
  state.spaceUnread.clear();
  state.spaceMessagesLoading.clear();
  state.activeSpaceId = null;
  state.activeTopicId = null;
  state.stories = [];
  state.storyViewer = null;
  state.storyComposeImage = null;
  state.storyComposeVideo = '';
  state.storyComposeVideoContentType = '';
  if (state.storyVideoUrl) { try { URL.revokeObjectURL(state.storyVideoUrl); } catch { /* ignore */ } state.storyVideoUrl = null; }
  state.storyExcluded = [];
  state.storyExcludedDraft = [];
  state.storyInteractions = [];
  state.storyHighlights = [];
  state.storyPaused = false;
  if (state.aiAbort) { try { state.aiAbort.abort(); } catch { /* ignore */ } state.aiAbort = null; }
  state.aiSessions = [];
  state.aiActiveId = '';
  state.aiBusy = false;
  state.aiStream = null;
  state.aiSearch = '';
  state.aiSettings = {
    provider: 'ollama',
    baseUrl: 'http://localhost:11434/v1',
    apiKey: '',
    model: 'llama3.2',
    style: 'default',
  };
  callCleanup();
  state.callLogs = [];
  state.recoveryCode = '';
  state.pendingRecoveryCode = '';
  state.preLoginRecoveryCode = null;
  state.pendingIdentity = null;
  $('recoveryOverlay').hidden = true;
  document.title = 'SecureChat Web';
  $('forwardOverlay').hidden = true;
  $('scheduleMessageOverlay').hidden = true;
  $('circleRecorderOverlay').hidden = true;
  $('scheduledPrivateBar').hidden = true;
  $('settingsOverlay').hidden = true;
  $('aiOverlay').hidden = true;
  $('aiSettingsOverlay').hidden = true;
  $('callOverlay').hidden = true;
  $('callIncomingOverlay').hidden = true;
  $('callLogOverlay').hidden = true;
  $('pollOverlay').hidden = true;
  resetViewOnce();
  $('emojiPanel').hidden = true;
  $('multiSelectBar').hidden = true;
  $('globalSearchOverlay').hidden = true;
  $('folderOverlay').hidden = true;
  $('spaceCreateOverlay').hidden = true;
  $('storyCompose').hidden = true;
  $('storyViewer').hidden = true;
  $('chatSearchBar').hidden = true;
  document.body.classList.remove('chat-open');
  $('conversationList').textContent = '';
  $('messages').textContent = '';
  $('chatView').hidden = true;
  $('emptyState').hidden = false;
  $('appView').hidden = true;
  $('authView').hidden = false;
  resetAuthFormUi();
  restoreRememberedUsername(true);
}

// ---------- Восстановление по сид-коду и импорт ключей ----------
function openRecoveryOverlay() {
  showAuthError('');
  $('recoveryUsername').value = ($('loginUsername') && $('loginUsername').value.trim()) || '';
  $('recoveryCodeInput').value = '';
  $('recoveryNewPassword').value = '';
  $('recoveryConfirmPassword').value = '';
  $('recoveryStatus').textContent = '';
  $('recoveryStatus').className = 'settings-status';
  $('recoveryOverlay').hidden = false;
  setTimeout(() => {
    try { ($('recoveryUsername').value ? $('recoveryCodeInput') : $('recoveryUsername')).focus({ preventScroll: true }); }
    catch { /* ignore */ }
  }, 30);
}

function closeRecoveryOverlay() {
  $('recoveryOverlay').hidden = true;
}

function setRecoveryStatus(message, kind = '') {
  const el = $('recoveryStatus');
  el.className = 'settings-status' + (kind ? ' ' + kind : '');
  el.textContent = message || '';
}

async function handleRecoverySubmit(event) {
  if (event) event.preventDefault();
  if ($('recoverySubmit').disabled) return;
  const username = $('recoveryUsername').value.trim();
  const recoveryCode = $('recoveryCodeInput').value.trim();
  const password = $('recoveryNewPassword').value;
  const confirm = $('recoveryConfirmPassword').value;
  if (!username || !recoveryCode) {
    setRecoveryStatus('Введите логин и сид-код.', 'error');
    return;
  }
  if (password.length < 8) {
    setRecoveryStatus('Новый пароль должен содержать не менее 8 символов.', 'error');
    return;
  }
  if (password !== confirm) {
    setRecoveryStatus('Пароли не совпадают.', 'error');
    return;
  }
  $('recoverySubmit').disabled = true;
  $('recoveryClose').disabled = true;
  $('recoveryCancel').disabled = true;
  setRecoveryStatus('Сброс пароля…', '');
  try {
    const newAuthSecret = await SC.deriveAuthSecret(password, username);
    const resp = await api('/api/auth/recover', {
      method: 'POST',
      auth: false,
      body: { username, recoveryCode, newAuthSecret },
    });
    const newCode = resp && resp.recoveryCode ? String(resp.recoveryCode) : '';
    closeRecoveryOverlay();
    $('loginUsername').value = username;
    persistRememberedUsername(username);
    $('loginPassword').value = '';
    $('loginConfirm').value = '';
    if (newCode) {
      state.preLoginRecoveryCode = { username: keyOf(username), code: newCode };
      await showRecoveryModal(newCode, username);
    }
    showAuthError('Пароль изменён. Войдите с новым паролем.', 'info');
  } catch (err) {
    setRecoveryStatus(err && err.message ? err.message : 'Не удалось сбросить пароль.', 'error');
  } finally {
    $('recoverySubmit').disabled = false;
    $('recoveryClose').disabled = false;
    $('recoveryCancel').disabled = false;
  }
}

async function handleRestoreKeysClick() {
  if (state.busy) return;
  showAuthError('');
  const username = $('loginUsername').value.trim();
  const payload = $('restoreKeyInput').value.trim();
  const backupPassword = $('restoreKeyPassword').value;
  if (!username || !payload || !backupPassword) {
    showAuthError('Введите логин, бэкап и пароль к бэкапу.');
    return;
  }
  if (!/^[A-Za-z0-9_]{3,32}$/.test(username)) {
    showAuthError('Имя пользователя: 3–32 символа, только латиница, цифры и «_».');
    return;
  }
  try {
    const wrapper = await SC.decryptIdentityBackup(payload, backupPassword);
    if (keyOf(wrapper.username || '') !== keyOf(username)) {
      throw new Error('Бэкап от другого аккаунта.');
    }
    const identity = normalizePairingIdentity(wrapper.identity);
    if (!identity) throw new Error('Бэкап ключей неполный.');
    state.pendingIdentity = { username: keyOf(username), identity };
    $('restoreKeyInput').value = '';
    $('restoreKeyPassword').value = '';
    showAuthError('Ключи восстановлены. Теперь можно войти.', 'info');
  } catch (err) {
    showAuthError('Не удалось восстановить ключи: ' + (err && err.message ? err.message : 'ошибка.'));
  }
}

// ---------- QR-привязка нового устройства ----------
function propCI(object, ...names) {
  if (!object || typeof object !== 'object') return undefined;
  for (const name of names) {
    if (object[name] !== undefined && object[name] !== null) return object[name];
  }
  const wanted = names.map((name) => name.toLowerCase());
  for (const [key, value] of Object.entries(object)) {
    if (wanted.includes(key.toLowerCase()) && value !== undefined && value !== null) return value;
  }
  return undefined;
}

function normalizePairingIdentity(raw) {
  if (!raw || typeof raw !== 'object') return null;
  const encryptionPublicKey = String(propCI(raw, 'encryptionPublicKey') || '').trim();
  const encryptionPrivateKey = String(propCI(raw, 'encryptionPrivateKey') || '').trim();
  const signingPublicKey = String(propCI(raw, 'signingPublicKey') || '').trim();
  const signingPrivateKey = String(propCI(raw, 'signingPrivateKey') || '').trim();
  if (!encryptionPublicKey || !encryptionPrivateKey || !signingPublicKey || !signingPrivateKey) return null;
  return { encryptionPublicKey, encryptionPrivateKey, signingPublicKey, signingPrivateKey };
}

function delayMs(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function validatePairingToken(token, userId, sessionId) {
  const parts = String(token || '').split('.');
  if (parts.length < 2) throw new Error('Некорректный токен привязки.');
  let raw = parts[1].replace(/-/g, '+').replace(/_/g, '/');
  while (raw.length % 4 !== 0) raw += '=';
  let payload;
  try {
    const binary = atob(raw);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i += 1) bytes[i] = binary.charCodeAt(i);
    payload = JSON.parse(new TextDecoder().decode(bytes));
  } catch {
    throw new Error('Некорректный токен привязки.');
  }
  if (String(payload.sub || '') !== String(userId || '') ||
      String(payload.sid || '') !== String(sessionId || '')) {
    throw new Error('Токен привязки не соответствует сессии.');
  }
  if (payload.exp && Number(payload.exp) * 1000 <= Date.now()) {
    throw new Error('Срок действия привязки истёк.');
  }
}

function cancelQrPairing(deleteRemote = true) {
  state.qrSeq = (Number(state.qrSeq) || 0) + 1;
  const current = state.qr;
  state.qr = null;
  if (!current) return;
  clearInterval(current.countdownTimer);
  if (deleteRemote && current.session && current.session.pairingId && current.session.pollSecret) {
    try {
      fetch('/api/device-pairing/requests/' + encodeURIComponent(current.session.pairingId), {
        method: 'DELETE',
        headers: { 'X-Pairing-Secret': current.session.pollSecret },
        keepalive: true,
        credentials: 'omit',
      }).catch(() => {});
    } catch { /* ignore */ }
  }
}

function closeQrOverlay(cancelRemote = true) {
  cancelQrPairing(cancelRemote === true);
  $('qrOverlay').hidden = true;
}

function setQrStatus(message, kind = '') {
  const status = $('qrStatus');
  status.className = 'settings-status' + (kind ? ' ' + kind : '');
  status.textContent = message || '';
}

function updateQrCountdown(expiresAtUnixMs) {
  const remaining = Math.max(0, Math.ceil((Number(expiresAtUnixMs) - Date.now()) / 1000));
  $('qrCountdown').textContent = remaining > 0 ? `QR действует ещё ${remaining} с` : 'QR-код истёк';
  return remaining;
}

function showQrExpired() {
  if (!state.qr) return;
  setQrStatus('Срок действия QR истёк. Создайте новый код.', 'error');
  $('qrCountdown').textContent = '';
  $('qrCanvas').hidden = true;
  $('qrPlaceholder').hidden = false;
  $('qrPlaceholder').textContent = 'Срок действия QR истёк';
  $('qrRetry').hidden = false;
  $('qrCopy').hidden = true;
  $('qrSas').hidden = true;
  $('qrSasConfirm').hidden = true;
}

async function startQrPairing() {
  cancelQrPairing(true);
  $('qrCanvas').hidden = true;
  $('qrPlaceholder').hidden = false;
  $('qrPlaceholder').textContent = 'Создание QR-кода…';
  $('qrRetry').hidden = true;
  $('qrCopy').hidden = true;
  $('qrSas').hidden = true;
  $('qrSasConfirm').hidden = true;
  $('qrCountdown').textContent = '';
  setQrStatus('Создание QR-кода…', '');
  const generation = (Number(state.qrSeq) || 0) + 1;
  state.qrSeq = generation;
  try {
    const ephemeral = await SC.createPairingEphemeralKey();
    const pollSecret = SC.b64(SC.randomBytes(32));
    const pollSecretHash = await SC.sha256Base64(SC.unb64(pollSecret));
    const created = await api('/api/device-pairing/requests', {
      method: 'POST',
      auth: false,
      body: {
        ephemeralPublicKey: ephemeral.publicKey,
        pollSecretHash,
        device: deviceInfo(),
      },
    });
    if (!created || !created.pairingId) throw new Error('Сервер не создал запрос привязки.');
    if (state.qrSeq !== generation || $('qrOverlay').hidden) {
      try {
        fetch('/api/device-pairing/requests/' + encodeURIComponent(created.pairingId), {
          method: 'DELETE', headers: { 'X-Pairing-Secret': pollSecret }, keepalive: true, credentials: 'omit',
        }).catch(() => {});
      } catch { /* ignore */ }
      return;
    }
    const session = {
      pairingId: String(created.pairingId),
      expiresAtUnixMs: Number(created.expiresAtUnixMs) || (Date.now() + 180000),
      pollIntervalMs: Math.max(1000, Number(created.pollIntervalMs) || 1000),
      privateKey: ephemeral.keyPair.privateKey,
      publicKey: ephemeral.publicKey,
      pollSecret,
    };
    const qrText = SC.buildPairingQrText(SERVER_ORIGIN, session.pairingId, session.publicKey);
    const qrState = { generation, session, qrText, pending: null, countdownTimer: null };
    state.qr = qrState;
    qrState.countdownTimer = setInterval(() => {
      if (state.qr === qrState) updateQrCountdown(session.expiresAtUnixMs);
    }, 500);
    const canvas = $('qrCanvas');
    renderQrToCanvas(canvas, qrText, { scale: 6, quiet: 4 });
    canvas.hidden = false;
    $('qrPlaceholder').hidden = true;
    $('qrCopy').hidden = false;
    updateQrCountdown(session.expiresAtUnixMs);
    setQrStatus('Ожидание подтверждения на доверенном устройстве…', '');
    await pollQrPairing(qrState);
  } catch (err) {
    if (state.qr && state.qr.generation === generation) state.qr = null;
    $('qrCanvas').hidden = true;
    $('qrPlaceholder').hidden = false;
    $('qrPlaceholder').textContent = 'Не удалось создать QR';
    $('qrRetry').hidden = false;
    setQrStatus(err && err.message ? err.message : 'Не удалось создать QR-код привязки.', 'error');
  }
}

async function pollQrPairing(qrState) {
  const session = qrState.session;
  while (state.qr === qrState && !qrState.pending) {
    if (Date.now() >= session.expiresAtUnixMs) {
      showQrExpired();
      return;
    }
    await delayMs(session.pollIntervalMs);
    if (state.qr !== qrState || qrState.pending) return;
    if (Date.now() >= session.expiresAtUnixMs) {
      showQrExpired();
      return;
    }
    let response;
    try {
      response = await fetch('/api/device-pairing/requests/' + encodeURIComponent(session.pairingId), {
        method: 'GET',
        headers: { 'X-Pairing-Secret': session.pollSecret },
        cache: 'no-store',
        credentials: 'omit',
      });
    } catch {
      setQrStatus('Нет соединения. Повторная проверка…', '');
      continue;
    }
    if (response.status === 404 || response.status === 410) {
      showQrExpired();
      return;
    }
    if (!response.ok) {
      setQrStatus('Повторная проверка…', '');
      continue;
    }
    let data = null;
    try { data = await response.json(); } catch { data = null; }
    if (!data || !data.status) continue;
    if (data.status === 'pending') {
      setQrStatus('Ожидание подтверждения на доверенном устройстве…', '');
      continue;
    }
    if (data.status === 'approved') {
      setQrStatus('Запрос подтверждён, ожидаем зашифрованные ключи…', '');
      continue;
    }
    if (data.status === 'ready' && data.bundle) {
      setQrStatus('Подтверждение получено. Расшифровка…', '');
      try {
        const json = await SC.decryptPairingBundle(
          session.privateKey, session.publicKey, data.bundle, session.pairingId);
        const bundle = JSON.parse(json);
        const identity = normalizePairingIdentity(propCI(bundle, 'identity'));
        if (!identity) throw new Error('Данные привязки не содержат ключей идентичности.');
        const token = String(propCI(bundle, 'token') || '');
        const userId = String(propCI(bundle, 'userId') || '');
        const sessionId = String(propCI(bundle, 'sessionId') || '');
        if (!token || !userId || !sessionId) throw new Error('Данные привязки неполные.');
        validatePairingToken(token, userId, sessionId);
        const sas = await SC.derivePairingSas(
          session.privateKey, session.publicKey, data.bundle.ephemeralPublicKey, session.pairingId);
        qrState.pending = { bundle, identity, token, userId, sessionId, sas };
        clearInterval(qrState.countdownTimer);
        qrState.countdownTimer = null;
        $('qrCountdown').textContent = '';
        $('qrSas').textContent = 'Код сверки: ' + sas;
        $('qrSas').hidden = false;
        $('qrSasConfirm').hidden = false;
        $('qrRetry').hidden = false;
        $('qrCopy').hidden = true;
        setQrStatus('Сравните код сверки с кодом на доверенном устройстве и подтвердите вход.', 'ok');
        return;
      } catch (err) {
        setQrStatus(err && err.message ? err.message : 'Не удалось расшифровать данные привязки.', 'error');
        $('qrRetry').hidden = false;
        return;
      }
    }
  }
}

async function completeQrPairingLogin() {
  const qrState = state.qr;
  const pending = qrState && qrState.pending;
  if (!pending) return;
  const button = $('qrSasConfirm');
  if (button.disabled) return;
  button.disabled = true;
  try {
    setQrStatus('Проверка профиля на сервере…', '');
    const profile = await api('/api/users/me', { token: pending.token, auth: false });
    if (!profile || String(profile.id) !== pending.userId ||
        keyOf(profile.username) !== keyOf(propCI(pending.bundle, 'username'))) {
      throw new Error('Профиль на сервере не совпадает с данными привязки.');
    }
    if (String(profile.encryptionPublicKey) !== pending.identity.encryptionPublicKey ||
        String(profile.signingPublicKey) !== pending.identity.signingPublicKey) {
      throw new Error('Ключи на сервере не совпадают с переданными ключами. Привязка отклонена.');
    }
    const fingerprint = await SC.fingerprintFromPublicKey(pending.identity.signingPublicKey);
    if (profile.fingerprint && String(profile.fingerprint).toUpperCase() !== fingerprint.toUpperCase()) {
      throw new Error('Отпечаток ключа не совпадает с профилем.');
    }
    const auth = { token: pending.token, user: profile, sessionId: pending.sessionId };
    closeQrOverlay(false);
    await startSession(auth, pending.identity, null);
    showToast('Устройство привязано. Код сверки подтверждён.', 'ok', 3200);
  } catch (err) {
    setQrStatus(err && err.message ? err.message : 'Не удалось завершить привязку.', 'error');
    $('qrRetry').hidden = false;
  } finally {
    button.disabled = false;
  }
}

async function startSession(auth, identity, password) {
  state.token = auth.token;
  state.user = auth.user;
  state.identity = identity;
  state.password = password;

  await initCache(password);
  if (state.pendingRecoveryCode) {
    state.recoveryCode = state.pendingRecoveryCode;
    state.pendingRecoveryCode = '';
    saveCacheSoon();
  }
  for (const inputId of ['loginPassword', 'loginConfirm', 'restoreKeyInput', 'restoreKeyPassword']) {
    const input = $(inputId);
    if (input) input.value = '';
  }
  state.pendingIdentity = null;
  try {
    await loadContacts();
  } catch { /* ignore; чаты можно добавить вручную */ }
  ensureSelfConversation();

  $('authView').hidden = true;
  $('appView').hidden = false;
  showAuthError('');
  $('modalBackdrop').hidden = true;
  renderSelf();
  renderFolderTabs();
  renderConversations();
  renderStoriesBar();
  renderSpaces();
  await syncHistoryFromServer();
  await syncContactMetaFromServer();
  setConnectionBadge('Подключение…', 'reconnecting');
  try {
    await connectHub();
    await applyPresenceSetting();
    await flushOutbox();
  } catch (err) {
    showToast(err.message || 'Нет связи с сервером сообщений.', 'error', 6000);
  }
  await loadSpaces();
  await loadStories();
  await processPendingInvite().catch(() => {});
  await processPendingCallLink().catch(() => {});
  startScheduledSpacePostTimer();
  flushScheduledSpacePosts().catch(() => {});
  flushScheduledPrivateMessages().catch(() => {});
  renderScheduledPrivateBar();
  clearInterval(state.storyPollTimer);
  state.storyPollTimer = setInterval(() => {
    if (state.token) loadStories().catch(() => {});
  }, 60000);
  await syncEventsFromServer();
  clearInterval(state.syncPollTimer);
  state.syncPollTimer = setInterval(() => {
    if (state.token) syncEventsFromServer().catch(() => {});
  }, 20000);
  resetAutoLogoutTimer();
  applyPrivacyBlur();
  requestAnimationFrame(() => { $('messageInput').focus({ preventScroll: true }); });
}

async function handleLogin(event) {
  if (event) event.preventDefault();
  if (state.busy) return;
  showAuthError('');
  const username = $('loginUsername').value.trim();
  const password = $('loginPassword').value;
  if (!/^[A-Za-z0-9_]{3,32}$/.test(username)) {
    showAuthError('Имя пользователя: 3–32 символа, только латиница, цифры и «_».');
    return;
  }
  if (password.length < 8) {
    showAuthError('Пароль должен содержать не менее 8 символов.');
    return;
  }
  setAuthBusy(true, 'Вход…');
  try {
    const authSecret = await SC.deriveAuthSecret(password, username);
    const auth = await api('/api/auth/login', {
      method: 'POST',
      auth: false,
      body: { username, authSecret, device: deviceInfo() },
    });
    const imported = state.pendingIdentity && state.pendingIdentity.username === keyOf(username)
      ? state.pendingIdentity.identity
      : null;
    let identity = null;
    let usedImported = false;
    if (imported) {
      if (imported.signingPublicKey !== auth.user.signingPublicKey ||
          imported.encryptionPublicKey !== auth.user.encryptionPublicKey) {
        throw new Error('Импортированные ключи не совпадают с ключами аккаунта.');
      }
      identity = imported;
      usedImported = true;
    } else {
      const backupBytes = await api('/api/users/me/identity', { token: auth.token, bytes: true });
      if (!backupBytes || backupBytes.length === 0) {
        throw new Error('На сервере нет зашифрованной копии ключей. Импортируйте бэкап SCKEY1 или войдите по QR с доверенного устройства.');
      }
      const backupText = new TextDecoder().decode(backupBytes);
      let wrapper;
      try {
        wrapper = await SC.decryptIdentityBackup(backupText, password);
      } catch (err) {
        throw new Error((err && err.message ? err.message : 'Не удалось расшифровать ключи.') +
          ' Если пароль был сброшен по сид-коду, импортируйте бэкап SCKEY1 или войдите по QR с доверенного устройства.');
      }
      if (keyOf(wrapper.username || '') !== keyOf(auth.user.username)) {
        throw new Error('Резервная копия ключей относится к другому аккаунту.');
      }
      identity = wrapper.identity;
      if (identity.signingPublicKey !== auth.user.signingPublicKey ||
          identity.encryptionPublicKey !== auth.user.encryptionPublicKey) {
        throw new Error('Ключи в резервной копии не совпадают с ключами аккаунта.');
      }
    }
    if (usedImported) {
      try {
        const backup = await SC.encryptIdentityBackup(identity, auth.user.username, password);
        const fingerprint = await SC.fingerprintFromPublicKey(identity.signingPublicKey);
        await api('/api/users/me/identity', {
          method: 'PUT',
          token: auth.token,
          rawBody: new TextEncoder().encode(backup),
          contentType: 'application/octet-stream',
          headers: { 'X-Identity-Fingerprint': fingerprint },
        });
      } catch {
        showToast('Ключи восстановлены, но обновить копию на сервере не удалось.', 'error', 5000);
      }
    }
    if (auth.recoveryCode) {
      state.pendingRecoveryCode = String(auth.recoveryCode);
      await showRecoveryModal(auth.recoveryCode, auth.user.username);
    } else if (state.preLoginRecoveryCode && state.preLoginRecoveryCode.username === keyOf(auth.user.username)) {
      state.pendingRecoveryCode = state.preLoginRecoveryCode.code;
      state.preLoginRecoveryCode = null;
    }
    persistRememberedUsername(auth.user.username);
    await startSession(auth, identity, password);
  } catch (err) {
    showAuthError(err && err.message ? err.message : 'Не удалось войти.');
  } finally {
    setAuthBusy(false);
  }
}

async function handleRegister(event) {
  if (event) event.preventDefault();
  if (state.busy) return;
  showAuthError('');
  const username = $('loginUsername').value.trim();
  const password = $('loginPassword').value;
  const password2 = $('loginConfirm').value;
  if (!/^[A-Za-z0-9_]{3,32}$/.test(username)) {
    showAuthError('Имя пользователя: 3–32 символа, латиница, цифры и «_».');
    return;
  }
  if (password.length < 8) {
    showAuthError('Пароль должен быть не короче 8 символов.');
    return;
  }
  if (password !== password2) {
    showAuthError('Пароли не совпадают.');
    return;
  }
  setAuthBusy(true, 'Создание аккаунта и ключей…');
  try {
    const identity = await SC.generateIdentityKeys();
    const authSecret = await SC.deriveAuthSecret(password, username);
    const auth = await api('/api/auth/register', {
      method: 'POST',
      auth: false,
      body: {
        username,
        authSecret,
        encryptionPublicKey: identity.encryptionPublicKey,
        signingPublicKey: identity.signingPublicKey,
        device: deviceInfo(),
      },
    });
    const backup = await SC.encryptIdentityBackup(identity, auth.user.username, password);
    const fingerprint = await SC.fingerprintFromPublicKey(identity.signingPublicKey);
    try {
      await api('/api/users/me/identity', {
        method: 'PUT',
        token: auth.token,
        rawBody: new TextEncoder().encode(backup),
        contentType: 'application/octet-stream',
        headers: { 'X-Identity-Fingerprint': fingerprint },
      });
    } catch {
      showToast('Не удалось сохранить резервную копию ключей на сервере.', 'error', 6000);
    }
    if (auth.recoveryCode) {
      state.pendingRecoveryCode = String(auth.recoveryCode);
      await showRecoveryModal(auth.recoveryCode, auth.user.username);
    }
    persistRememberedUsername(auth.user.username);
    await startSession(auth, identity, password);
  } catch (err) {
    showAuthError(err && err.message ? err.message : 'Не удалось зарегистрироваться.');
  } finally {
    setAuthBusy(false);
  }
}

async function handleLogout() {
  if (state.settings.clearCacheOnLogout) {
    try { if (state.cacheDataKey) localStorage.removeItem(state.cacheDataKey); } catch { /* ignore */ }
  } else {
    try { await saveCacheNow(); } catch { /* ignore */ }
  }
  try {
    if (state.token) await api('/api/auth/logout', { method: 'POST' });
  } catch { /* ignore */ }
  await resetForAuth();
}

async function handleNewChat(event) {
  event.preventDefault();
  const raw = $('newChatInput').value.trim().replace(/^@/, '');
  if (!raw) return;
  if (!/^[A-Za-z0-9_]{3,32}$/.test(raw)) {
    showToast('Некорректное имя пользователя.', 'error');
    return;
  }
  try {
    const profile = await fetchProfile(raw);
    if (profile.id === state.user.id) {
      showToast('Это ваш профиль.', 'error');
      return;
    }
    const conv = ensureConversation(profile, true);
    $('newChatInput').value = '';
    saveCacheSoon();
    renderConversations();
    openConversation(conv.key);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Пользователь не найден.', 'error');
  }
}

// ---------- Пространства ----------
const SPACE_TYPE_LABELS = { group: 'Группа', channel: 'Канал', community: 'Сообщество', forum: 'Форум' };
const SPACE_TYPE_ICONS = { group: '👥', channel: '📢', community: '🌐', forum: '💬' };

function normalizeSpace(space) {
  if (!space || !space.id) return null;
  return {
    id: String(space.id),
    name: String(space.name || 'Пространство'),
    type: String(space.type || 'group'),
    description: String(space.description || ''),
    avatarBase64: typeof space.avatarBase64 === 'string' ? space.avatarBase64 : '',
    isPublic: !!space.isPublic,
    isHidden: !!space.isHidden,
    ownerId: String(space.ownerId || ''),
    ownerUsername: String(space.ownerUsername || ''),
    myRole: String(space.myRole || ''),
    canPost: !!space.canPost,
    memberCount: Number(space.memberCount) || 0,
    topicCount: Number(space.topicCount) || 0,
    signMessages: !!space.signMessages,
    lastMessageAtUnixMs: Number(space.lastMessageAtUnixMs) || 0,
    lastMessageText: String(space.lastMessageText || ''),
    callsEnabled: space.callsEnabled !== false,
  };
}

function isSpaceMember(space) {
  return !!(space && space.myRole);
}

function upsertSpace(space) {
  const clean = normalizeSpace(space);
  if (!clean) return null;
  const existing = state.spaces.get(clean.id) || {};
  const hadMembership = !!existing.myRole;
  const merged = Object.assign({}, existing, clean);
  // ?????? ????????? SpaceUpdated ??? ??????? (MyRole ????) ? ?? ?????? ???? ????????.
  if (hadMembership && !clean.myRole) {
    merged.myRole = existing.myRole;
    merged.canPost = existing.canPost;
  }
  if (!clean.lastMessageAtUnixMs && existing.lastMessageAtUnixMs) {
    merged.lastMessageAtUnixMs = existing.lastMessageAtUnixMs;
    merged.lastMessageText = existing.lastMessageText || '';
  }
  state.spaces.set(clean.id, merged);
  return merged;
}

function fillSpaceAvatar(element, space) {
  element.textContent = '';
  element.style.background = '';
  const url = space && space.avatarBase64 ? avatarDataUrl(space.avatarBase64) : null;
  if (url) {
    const img = document.createElement('img');
    img.alt = '';
    img.src = safeMediaUrl(url);
    img.addEventListener('error', () => {
      img.remove();
      element.textContent = SPACE_TYPE_ICONS[space.type] || '👥';
    });
    element.appendChild(img);
    return;
  }
  element.textContent = SPACE_TYPE_ICONS[space.type] || '👥';
}

async function loadSpaces() {
  if (!state.token || !state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    renderSpaces();
    return;
  }
  try {
    const spaces = await state.hub.invoke('ListSpaces');
    state.spaces = new Map();
    for (const space of (spaces || [])) upsertSpace(space);
  } catch { /* ignore */ }
  renderSpaces();
  renderStoriesBar();
}

function renderSpaces() {
  const section = $('spacesSection');
  const list = $('spaceList');
  if (!section || !list) return;
  section.hidden = false;
  list.textContent = '';
  const items = Array.from(state.spaces.values()).sort((a, b) => {
    const memberDiff = (isSpaceMember(b) ? 1 : 0) - (isSpaceMember(a) ? 1 : 0);
    if (memberDiff !== 0) return memberDiff;
    const timeDiff = (b.lastMessageAtUnixMs || 0) - (a.lastMessageAtUnixMs || 0);
    if (timeDiff !== 0) return timeDiff;
    return a.name.localeCompare(b.name);
  });
  if (items.length === 0) {
    list.appendChild(makeElement('p', 'settings-hint', 'Пространств пока нет. Создайте группу, канал, сообщество или форум.'));
    return;
  }
  for (const space of items) {
    const member = isSpaceMember(space);
    const item = makeElement('button', 'space-item' + (state.activeSpaceId === space.id ? ' active' : ''));
    item.type = 'button';
    const icon = makeElement('div', 'space-icon');
    fillSpaceAvatar(icon, space);
    item.appendChild(icon);
    const main = makeElement('div', 'space-main');
    const typeLabel = SPACE_TYPE_LABELS[space.type] || 'Пространство';
    main.appendChild(makeElement('div', 'space-name', space.name));
    const sub = [typeLabel, space.memberCount + ' участн.'].join(' · ');
    main.appendChild(makeElement('div', 'space-sub', member ? sub : 'Открытое · ' + sub));
    item.appendChild(main);
    if (member) {
      const unread = state.spaceUnread.get(space.id) || 0;
      if (unread > 0) item.appendChild(makeElement('span', 'space-badge', String(Math.min(unread, 99))));
    } else {
      item.appendChild(makeElement('span', 'space-join', space.isPublic ? 'Вступить' : 'Заявка'));
    }
    item.addEventListener('click', () => {
      if (member) openSpace(space.id).catch(() => {});
      else if (space.isPublic) joinSpace(space.id).catch(() => {});
      else requestJoinSpace(space.id).catch(() => {});
    });
    list.appendChild(item);
  }
}

async function ensureSpaceKey(spaceId) {
  const cached = state.spaceKeys.get(spaceId);
  if (cached) return cached;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return null;
  try {
    const envelope = await state.hub.invoke('GetSpaceKey', spaceId);
    if (envelope) {
      const key = await SC.decryptSpaceKeyEnvelope(envelope, spaceId, state.user.id, state.identity);
      state.spaceKeys.set(spaceId, key);
      return key;
    }
  } catch { /* ключ ещё не выдан */ }
  try { await state.hub.invoke('RequestSpaceKey', spaceId); } catch { /* ignore */ }
  return null;
}

async function provideSpaceKey(spaceId, userId, username) {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  if (!state.user || userId === state.user.id) return;
  const key = state.spaceKeys.get(spaceId);
  if (!key) return;
  try {
    let profile = null;
    if (username) {
      try {
        profile = await ensureProfile(username);
        if (!profile || profile.id !== userId) profile = await fetchProfile(username);
      } catch { profile = null; }
    }
    if (!profile || profile.id !== userId || !profile.encryptionPublicKey) return;
    const envelope = await SC.encryptSpaceKeyEnvelope(key, spaceId, userId, profile.encryptionPublicKey);
    await state.hub.invoke('SaveSpaceMemberKey', spaceId, userId, JSON.stringify(envelope));
  } catch { /* ignore */ }
}

async function distributeSpaceKeys(spaceId) {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  const key = state.spaceKeys.get(spaceId);
  if (!key) return;
  try {
    const missing = await state.hub.invoke('GetSpaceMembersWithoutKey', spaceId);
    if (!Array.isArray(missing) || missing.length === 0) return;
    const users = await api('/api/users');
    const byId = new Map((users || []).map((user) => [user.id, user]));
    const envelopes = {};
    for (const userId of missing.slice(0, 200)) {
      const user = byId.get(userId);
      if (!user || !user.encryptionPublicKey) continue;
      const envelope = await SC.encryptSpaceKeyEnvelope(key, spaceId, userId, user.encryptionPublicKey);
      envelopes[userId] = JSON.stringify(envelope);
    }
    if (Object.keys(envelopes).length > 0) {
      await state.hub.invoke('SaveSpaceMemberKeys', spaceId, envelopes);
    }
  } catch { /* ignore */ }
}

function isSpaceAdmin(space) {
  return !!space && (space.myRole === 'owner' || space.myRole === 'admin');
}

function spaceSupportsTopics(space) {
  return !!space && (space.type === 'forum' || space.type === 'community' || space.type === 'channel');
}

function askTextDialog(title, options = {}) {
  return new Promise((resolve) => {
    document.querySelectorAll('.text-dialog-overlay').forEach((node) => node.remove());
    const overlay = makeElement('div', 'picker-overlay text-dialog-overlay');
    const card = makeElement('div', 'picker-card');
    const head = makeElement('div', 'picker-head');
    head.appendChild(makeElement('h2', null, title));
    const close = makeElement('button', 'icon-btn', '✕');
    close.type = 'button';
    head.appendChild(close);
    card.appendChild(head);
    if (options.hint) card.appendChild(makeElement('p', 'settings-hint', options.hint));
    const input = options.multiline ? document.createElement('textarea') : document.createElement('input');
    if (options.multiline) {
      input.rows = 3;
    } else {
      input.type = 'text';
    }
    input.maxLength = Number(options.maxLength) || 200;
    input.value = options.value || '';
    input.placeholder = options.placeholder || '';
    input.autocomplete = 'off';
    card.appendChild(input);
    const status = makeElement('div', 'settings-status');
    card.appendChild(status);
    const actions = makeElement('div', 'settings-actions');
    const ok = makeElement('button', 'primary-btn', options.confirmText || 'Сохранить');
    ok.type = 'button';
    const cancel = makeElement('button', 'ghost-btn text-dialog-cancel', 'Отмена');
    cancel.type = 'button';
    actions.appendChild(ok);
    actions.appendChild(cancel);
    card.appendChild(actions);
    overlay.appendChild(card);
    document.body.appendChild(overlay);
    let done = false;
    const finish = (value) => {
      if (done) return;
      done = true;
      overlay.remove();
      resolve(value);
    };
    close.addEventListener('click', () => finish(null));
    cancel.addEventListener('click', () => finish(null));
    overlay.addEventListener('click', (event) => { if (event.target === overlay) finish(null); });
    const submit = () => {
      const value = input.value.trim();
      if (!value && !options.allowEmpty) {
        status.className = 'settings-status error';
        status.textContent = options.requiredMessage || 'Введите значение.';
        return;
      }
      finish(value);
    };
    ok.addEventListener('click', submit);
    input.addEventListener('keydown', (event) => {
      if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); finish(null); return; }
      if (event.key === 'Enter' && !options.multiline && !event.shiftKey) {
        event.preventDefault();
        event.stopPropagation();
        submit();
      }
    });
    setTimeout(() => {
      try {
        input.focus();
        if (options.selectAll !== false && typeof input.select === 'function') input.select();
      } catch { /* ignore */ }
    }, 30);
  });
}

function openSimpleActionSheet(title, entries) {
  return new Promise((resolve) => {
    document.querySelectorAll('.action-sheet-overlay').forEach((node) => node.remove());
    const overlay = makeElement('div', 'picker-overlay action-sheet-overlay');
    const card = makeElement('div', 'picker-card action-sheet-card');
    const head = makeElement('div', 'picker-head');
    head.appendChild(makeElement('h2', null, title || 'Действие'));
    const close = makeElement('button', 'icon-btn', '✕');
    close.type = 'button';
    head.appendChild(close);
    card.appendChild(head);
    let done = false;
    const finish = (value) => {
      if (done) return;
      done = true;
      overlay.remove();
      resolve(value);
    };
    for (const entry of (entries || [])) {
      const label = typeof entry === 'string' ? entry : String(entry.label || entry.value || '');
      const value = typeof entry === 'string' ? entry : (entry.value !== undefined ? entry.value : label);
      const button = makeElement('button', 'ghost-btn action-sheet-btn', label);
      button.type = 'button';
      button.addEventListener('click', () => finish(value));
      card.appendChild(button);
    }
    const cancel = makeElement('button', 'ghost-btn action-sheet-btn action-sheet-cancel', 'Отмена');
    cancel.type = 'button';
    cancel.addEventListener('click', () => finish(null));
    card.appendChild(cancel);
    overlay.appendChild(card);
    document.body.appendChild(overlay);
    close.addEventListener('click', () => finish(null));
    overlay.addEventListener('click', (event) => { if (event.target === overlay) finish(null); });
  });
}

// ----- Темы форумов/сообществ -----
function normalizeTopic(topic) {
  if (!topic || !topic.id || !topic.spaceId) return null;
  return {
    id: String(topic.id),
    spaceId: String(topic.spaceId),
    title: String(topic.title || 'Тема'),
    createdBy: String(topic.createdBy || ''),
    createdByUsername: String(topic.createdByUsername || ''),
    createdAtUnixMs: Number(topic.createdAtUnixMs) || 0,
    messageCount: Number(topic.messageCount) || 0,
    lastMessageAtUnixMs: Number(topic.lastMessageAtUnixMs) || 0,
    isClosed: !!topic.isClosed,
    position: Number(topic.position) || 0,
    isPinned: !!topic.isPinned,
  };
}

function getSpaceTopics(spaceId) {
  return state.spaceTopics.get(spaceId) || [];
}

function sortSpaceTopics(list) {
  return list.slice().sort((a, b) => {
    if (!!b.isPinned !== !!a.isPinned) return (b.isPinned ? 1 : 0) - (a.isPinned ? 1 : 0);
    if ((a.position || 0) !== (b.position || 0)) return (a.position || 0) - (b.position || 0);
    return (a.createdAtUnixMs || 0) - (b.createdAtUnixMs || 0);
  });
}

function upsertSpaceTopic(topic, remove = false) {
  const clean = remove && topic ? { id: String(topic.id || topic), spaceId: String(topic.spaceId || '') } : normalizeTopic(topic);
  if (!clean || !clean.spaceId) return null;
  let list = (state.spaceTopics.get(clean.spaceId) || []).slice();
  const index = list.findIndex((item) => item.id === clean.id);
  if (remove) {
    if (index >= 0) list.splice(index, 1);
  } else if (index >= 0) {
    list[index] = Object.assign({}, list[index], clean);
  } else {
    list.push(clean);
  }
  list = sortSpaceTopics(list);
  state.spaceTopics.set(clean.spaceId, list);
  const space = state.spaces.get(clean.spaceId);
  if (space) space.topicCount = list.length;
  if (state.activeSpaceId === clean.spaceId) {
    renderSpaceToolbar();
    renderSpaceTopicsPanel();
  }
  return clean;
}

async function ensureSpaceTopics(spaceId, force = false) {
  if (!force && state.spaceTopics.has(spaceId)) return getSpaceTopics(spaceId);
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return getSpaceTopics(spaceId);
  try {
    const topics = await state.hub.invoke('GetTopics', spaceId);
    const list = (Array.isArray(topics) ? topics : []).map(normalizeTopic).filter(Boolean);
    state.spaceTopics.set(spaceId, sortSpaceTopics(list));
    const space = state.spaces.get(spaceId);
    if (space) space.topicCount = list.length;
  } catch { /* оставляем прежний список */ }
  if (state.activeSpaceId === spaceId) {
    renderSpaceToolbar();
    renderSpaceTopicsPanel();
  }
  return getSpaceTopics(spaceId);
}

function renderSpaceTopicsPanel() {
  const panel = $('spaceTopicsPanel');
  if (!panel) return;
  const space = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
  if (!space || !state.spaceTopicsOpen || !spaceSupportsTopics(space)) {
    panel.hidden = true;
    panel.textContent = '';
    return;
  }
  panel.hidden = false;
  panel.textContent = '';
  const topics = getSpaceTopics(space.id);
  const head = makeElement('div', 'space-topics-head');
  head.appendChild(makeElement('h3', null, 'Темы · ' + topics.length));
  const headActions = makeElement('div', 'space-join-actions');
  if (space.canPost) {
    const add = makeElement('button', 'ghost-btn space-tool-btn', '＋ Новая тема');
    add.type = 'button';
    add.addEventListener('click', () => { createSpaceTopic().catch(() => {}); });
    headActions.appendChild(add);
  }
  const refresh = makeElement('button', 'ghost-btn space-tool-btn', '↻');
  refresh.type = 'button';
  refresh.title = 'Обновить темы';
  refresh.addEventListener('click', () => { ensureSpaceTopics(space.id, true).catch(() => {}); });
  headActions.appendChild(refresh);
  head.appendChild(headActions);
  panel.appendChild(head);
  const addRow = (label, topicId, active, topic, metaText) => {
    const row = makeElement('div', 'space-topic-row');
    const button = makeElement('button', 'space-topic-btn' + (active ? ' active' : ''));
    button.type = 'button';
    button.appendChild(makeElement('span', 'space-topic-title', label));
    if (metaText) button.appendChild(makeElement('span', 'space-topic-meta', metaText));
    button.addEventListener('click', () => { selectSpaceTopic(space.id, topicId).catch(() => {}); });
    row.appendChild(button);
    if (topic && isSpaceAdmin(space)) {
      const menu = makeElement('button', 'ghost-btn space-topic-menu-btn', '⋯');
      menu.type = 'button';
      menu.title = 'Действия с темой';
      menu.addEventListener('click', (event) => {
        event.stopPropagation();
        openTopicActions(topic).catch(() => {});
      });
      row.appendChild(menu);
    }
    panel.appendChild(row);
  };
  addRow('Общая лента', null, !state.activeTopicId, null, space.type === 'forum' ? 'без темы' : 'все темы');
  for (const topic of topics) {
    const prefix = (topic.isPinned ? '📌 ' : '') + (topic.isClosed ? '🔒 ' : '');
    addRow(prefix + topic.title, topic.id, state.activeTopicId === topic.id, topic, String(topic.messageCount || 0));
  }
  if (topics.length === 0) {
    panel.appendChild(makeElement('p', 'settings-hint', space.canPost
      ? 'Тем пока нет. Создайте первую тему для обсуждений.'
      : 'Тем пока нет.'));
  }
}

async function selectSpaceTopic(spaceId, topicId) {
  if (state.activeSpaceId !== spaceId) return;
  closeSpaceComments();
  closeSpaceMentionMenu();
  if (state.spaceEditing) cancelEdit(true);
  cancelReply();
  state.activeTopicId = topicId || null;
  const space = state.spaces.get(spaceId);
  if (space) fillSpaceHeader(space);
  renderSpaceTopicsPanel();
  renderSpaceToolbar();
  updateSpaceComposerState();
  await loadSpaceMessages(spaceId, state.activeTopicId);
}

async function createSpaceTopic() {
  const space = state.spaces.get(state.activeSpaceId);
  if (!space || !space.canPost) {
    showToast('В этом пространстве нельзя создавать темы.', 'error', 2600);
    return;
  }
  const title = await askTextDialog('Новая тема', {
    placeholder: 'Название темы',
    maxLength: 120,
    confirmText: 'Создать',
  });
  if (title === null) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  try {
    const topic = await state.hub.invoke('CreateTopic', { spaceId: space.id, title, text: null });
    if (!topic) throw new Error('Сервер не создал тему.');
    upsertSpaceTopic(topic);
    state.spaceTopicsOpen = true;
    await selectSpaceTopic(space.id, topic.id);
    showToast('Тема создана', 'ok', 1700);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось создать тему.', 'error');
  }
}

async function openTopicActions(topic) {
  const space = state.spaces.get(topic.spaceId);
  if (!space || !isSpaceAdmin(space)) return;
  const action = await openSimpleActionSheet('Тема: ' + topic.title, [
    { label: '✎ Переименовать', value: 'rename' },
    { label: topic.isClosed ? '🔓 Открыть тему' : '🔒 Закрыть тему', value: 'closed' },
    { label: topic.isPinned ? '📌 Открепить тему' : '📌 Закрепить тему', value: 'pinned' },
    { label: '⬆ Переместить выше', value: 'up' },
    { label: '⬇ Переместить ниже', value: 'down' },
    { label: '🗑 Удалить тему', value: 'delete' },
  ]);
  if (!action) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  try {
    if (action === 'rename') {
      const title = await askTextDialog('Переименовать тему', {
        value: topic.title, maxLength: 120, confirmText: 'Переименовать',
      });
      if (title === null) return;
      const updated = await state.hub.invoke('RenameTopic', space.id, topic.id, title);
      if (!updated) throw new Error('Не удалось переименовать тему.');
      upsertSpaceTopic(updated);
      showToast('Тема переименована', 'ok', 1600);
    } else if (action === 'closed') {
      const updated = await state.hub.invoke('SetTopicClosed', space.id, topic.id, !topic.isClosed);
      if (!updated) throw new Error('Не удалось изменить состояние темы.');
      upsertSpaceTopic(updated);
      if (state.activeTopicId === topic.id) {
        updateSpaceComposerState();
        renderMessages();
      }
      showToast(updated.isClosed ? 'Тема закрыта' : 'Тема открыта', 'ok', 1600);
    } else if (action === 'pinned') {
      const updated = await state.hub.invoke('SetTopicPinned', space.id, topic.id, !topic.isPinned);
      if (!updated) throw new Error('Не удалось закрепить тему.');
      upsertSpaceTopic(updated);
      showToast(updated.isPinned ? 'Тема закреплена' : 'Тема откреплена', 'ok', 1600);
    } else if (action === 'up' || action === 'down') {
      const delta = action === 'up' ? -1 : 1;
      const position = Math.max(0, (Number(topic.position) || 0) + delta);
      const updated = await state.hub.invoke('SetTopicPosition', space.id, topic.id, position);
      if (!updated) throw new Error('Не удалось переместить тему.');
      upsertSpaceTopic(updated);
      showToast('Порядок тем обновлён', 'ok', 1500);
    } else if (action === 'delete') {
      if (!window.confirm('Удалить тему «' + topic.title + '»? Все её сообщения будут удалены.')) return;
      const ok = await state.hub.invoke('DeleteTopic', space.id, topic.id);
      if (!ok) throw new Error('Не удалось удалить тему.');
      upsertSpaceTopic({ id: topic.id, spaceId: space.id }, true);
      if (state.activeTopicId === topic.id) await selectSpaceTopic(space.id, null);
      else renderSpaceTopicsPanel();
      showToast('Тема удалена', 'ok', 1700);
    }
  } catch (err) {
    showToast(err && err.message ? err.message : 'Действие с темой не выполнено.', 'error');
  }
}

// ----- Участники, роли, приглашения, настройки -----
function closeSpaceManage() {
  $('spaceManageOverlay').hidden = true;
  state.spaceManageSpaceId = null;
  state.spaceAvatarBase64Draft = undefined;
  state.spaceSettingsControls = null;
  $('spaceManageBody').textContent = '';
}

async function openSpaceManage(spaceId, focusSection = '') {
  const space = state.spaces.get(spaceId || state.activeSpaceId);
  if (!space || !isSpaceMember(space)) {
    showToast('Управление доступно участникам пространства.', 'error');
    return;
  }
  state.spaceManageSpaceId = space.id;
  state.spaceAvatarBase64Draft = undefined;
  state.spaceManageFocus = focusSection || '';
  $('spaceManageOverlay').hidden = false;
  await renderSpaceManageBody();
}

function inviteLinkForToken(token) {
  return SERVER_ORIGIN.replace(/\/+$/, '') + '/invite/' + encodeURIComponent(token);
}

function inviteErrorText(code) {
  switch (code) {
    case 'user_not_found': return 'Пользователь с таким логином не найден.';
    case 'already_member': return 'Этот пользователь уже состоит в пространстве.';
    case 'no_rights': return 'Приглашать участников может только владелец или администратор.';
    case 'space_not_found': return 'Пространство недоступно.';
    case 'key_unavailable': return 'Не удалось получить ключ пространства для приглашения.';
    case 'key_save_failed': return 'Участник добавлен, но ключ ему не передан. Попробуйте ещё раз.';
    default: return 'Не удалось пригласить участника.';
  }
}

async function inviteSpaceMemberByUsername(spaceId, rawUsername) {
  const username = String(rawUsername || '').trim().replace(/^@/, '');
  if (!username) throw new Error('Введите логин пользователя.');
  if (!/^[A-Za-z0-9_]{3,32}$/.test(username)) throw new Error('Некорректный логин пользователя.');
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    throw new Error('Нет подключения к серверу сообщений.');
  }
  const profile = await fetchProfile(username);
  if (!profile || !profile.id) throw new Error('Пользователь не найден.');
  if (profile.id === state.user.id) throw new Error('Это ваш профиль.');
  if (!profile.encryptionPublicKey) throw new Error('У пользователя нет ключа шифрования.');
  const key = await ensureSpaceKey(spaceId);
  if (!key) throw new Error('Нет ключа шифрования пространства.');
  const result = await state.hub.invoke('InviteSpaceMember', spaceId, profile.id);
  if (!result || !result.success) throw new Error(inviteErrorText(result && result.error));
  const envelope = await SC.encryptSpaceKeyEnvelope(key, spaceId, profile.id, profile.encryptionPublicKey);
  const saved = await state.hub.invoke('SaveSpaceMemberKey', spaceId, profile.id, JSON.stringify(envelope));
  if (!saved) throw new Error(inviteErrorText('key_save_failed'));
  showToast('Участник @' + profile.username + ' приглашён', 'ok', 2000);
  await loadSpaces();
  if (state.spaceManageSpaceId === spaceId) await renderSpaceManageBody();
}

async function updateSpaceMemberRole(spaceId, member, role, canPost) {
  const ok = await state.hub.invoke('UpdateSpaceMember', spaceId, member.userId, role, canPost);
  if (!ok) throw new Error('Недостаточно прав или роль нельзя изменить.');
  showToast('Участник обновлён', 'ok', 1600);
  await loadSpaces();
  await renderSpaceManageBody();
}

async function openMemberActions(space, member) {
  if (!isSpaceAdmin(space) || member.userId === state.user.id || member.role === 'owner') return;
  const entries = [];
  if (member.role !== 'admin') entries.push({ label: '👑 Назначить администратором', value: 'role:admin' });
  if (member.role !== 'member') entries.push({ label: '👤 Сделать участником', value: 'role:member' });
  if (member.role !== 'guest') entries.push({ label: '👁 Сделать гостем (только чтение)', value: 'role:guest' });
  entries.push({ label: member.canPost ? '🚫 Запретить писать' : '✅ Разрешить писать', value: 'canpost' });
  entries.push({ label: member.mutedUntilUnixMs > Date.now() ? '🔊 Снять мут' : '🔇 Замутить…', value: 'mute' });
  entries.push({ label: '🗑 Удалить из пространства', value: 'remove' });
  const action = await openSimpleActionSheet(member.username, entries);
  if (!action) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  try {
    if (action.startsWith('role:')) {
      const role = action.slice(5);
      await updateSpaceMemberRole(space.id, member, role, role !== 'guest');
    } else if (action === 'canpost') {
      await updateSpaceMemberRole(space.id, member, null, !member.canPost);
    } else if (action === 'mute') {
      if (member.mutedUntilUnixMs > Date.now()) {
        const ok = await state.hub.invoke('UnmuteSpaceMember', space.id, member.userId);
        if (!ok) throw new Error('Не удалось снять мут.');
        showToast('Мут снят', 'ok', 1600);
      } else {
        if (member.role === 'owner' || member.userId === space.ownerId) throw new Error('Владельца нельзя замутить.');
        const duration = await openSimpleActionSheet('Замутить @' + member.username, [
          { label: '1 час', value: '1' },
          { label: '1 день', value: '24' },
          { label: '1 неделя', value: '168' },
        ]);
        if (!duration) return;
        const until = Date.now() + Number(duration) * 3600000;
        const ok = await state.hub.invoke('MuteSpaceMember', space.id, member.userId, until);
        if (!ok) throw new Error('Не удалось замутить участника.');
        showToast('Участник замучен', 'ok', 1600);
      }
      await loadSpaces();
      await renderSpaceManageBody();
    } else if (action === 'remove') {
      if (!window.confirm('Удалить @' + member.username + ' из пространства?')) return;
      const ok = await state.hub.invoke('RemoveSpaceMember', space.id, member.userId);
      if (!ok) throw new Error('Не удалось удалить участника.');
      showToast('Участник удалён', 'ok', 1700);
      await loadSpaces();
      await renderSpaceManageBody();
    }
  } catch (err) {
    showToast(err && err.message ? err.message : 'Действие не выполнено.', 'error');
  }
}

async function resolveSpaceJoinRequest(spaceId, request, approved) {
  try {
    const ok = await state.hub.invoke('ResolveJoinRequest', request.id, approved);
    if (!ok) throw new Error('Заявка уже обработана или недостаточно прав.');
    if (approved) {
      const key = await ensureSpaceKey(spaceId);
      if (key) await distributeSpaceKeys(spaceId);
    }
    showToast(approved ? 'Заявка принята' : 'Заявка отклонена', 'ok', 1800);
    await loadSpaces();
    await renderSpaceManageBody();
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось обработать заявку.', 'error');
  }
}

async function saveSpaceSettingsFromManage(spaceId) {
  const space = state.spaces.get(spaceId);
  if (!space || !isSpaceAdmin(space)) return;
  const controls = state.spaceSettingsControls || {};
  const name = (controls.nameInput ? controls.nameInput.value : '').trim();
  const description = controls.descInput ? controls.descInput.value.trim() : '';
  if (!name || name.length > 80) {
    showToast('Введите название пространства (до 80 символов).', 'error');
    return;
  }
  const request = {
    spaceId,
    name,
    description: description.slice(0, 300),
    isPublic: !!(controls.publicInput && controls.publicInput.checked),
    isHidden: !!(controls.hiddenInput && controls.hiddenInput.checked),
    signMessages: space.type === 'channel' && controls.signInput ? !!controls.signInput.checked : null,
    callsEnabled: controls.callsInput ? !!controls.callsInput.checked : space.callsEnabled,
    avatarBase64: state.spaceAvatarBase64Draft === undefined ? null : state.spaceAvatarBase64Draft,
  };
  try {
    if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
      throw new Error('Нет подключения к серверу сообщений.');
    }
    const updated = await state.hub.invoke('UpdateSpace', request);
    if (!updated) throw new Error('Недостаточно прав для изменения настроек.');
    state.spaceAvatarBase64Draft = undefined;
    upsertSpace(updated);
    if (state.activeSpaceId === spaceId) fillSpaceHeader(state.spaces.get(spaceId));
    renderSpaces();
    renderSpaceToolbar();
    showToast('Настройки пространства сохранены', 'ok', 1800);
    await renderSpaceManageBody();
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось сохранить настройки.', 'error');
  }
}

async function leaveOrDeleteSpace(spaceId, isOwnerAction) {
  const space = state.spaces.get(spaceId);
  if (!space) return;
  const message = isOwnerAction
    ? 'Удалить пространство «' + space.name + '»? Все сообщения, темы и участники будут удалены.'
    : 'Покинуть пространство «' + space.name + '»? Вы перестанете получать его сообщения.';
  if (!window.confirm(message)) return;
  try {
    const ok = await state.hub.invoke(isOwnerAction ? 'DeleteSpace' : 'LeaveSpace', spaceId);
    if (!ok) throw new Error(isOwnerAction ? 'Удалить пространство может только владелец.' : 'Владелец не может покинуть пространство без удаления.');
    state.spaces.delete(spaceId);
    state.spaceKeys.delete(spaceId);
    state.spaceMessages.delete(spaceId);
    state.spaceTopics.delete(spaceId);
    state.spaceMembers.delete(spaceId);
    closeSpaceManage();
    if (state.activeSpaceId === spaceId) closeSpaceView();
    renderSpaces();
    await loadSpaces();
    showToast(isOwnerAction ? 'Пространство удалено' : 'Вы покинули пространство', 'ok', 1900);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Действие не выполнено.', 'error');
  }
}

function closeSpaceView() {
  closeSpaceComments();
  closeSpaceMentionMenu();
  state.activeSpaceId = null;
  state.activeTopicId = null;
  state.spaceTopicsOpen = false;
  state.spaceEditing = null;
  state.spaceReply = null;
  state.spaceManageSpaceId = null;
  $('spaceManageOverlay').hidden = true;
  $('spaceToolbar').hidden = true;
  $('spaceTopicsPanel').hidden = true;
  if ($('spaceScheduleBtn')) $('spaceScheduleBtn').hidden = true;
  $('chatView').hidden = true;
  $('emptyState').hidden = false;
  document.body.classList.remove('chat-open');
  renderSpaces();
}

async function renderSpaceManageBody() {
  const overlay = $('spaceManageOverlay');
  if (overlay.hidden) return;
  const spaceId = state.spaceManageSpaceId;
  const body = $('spaceManageBody');
  const space = spaceId ? state.spaces.get(spaceId) : null;
  if (!space || !isSpaceMember(space)) {
    closeSpaceManage();
    return;
  }
  $('spaceManageTitle').textContent = space.name;
  if (!body.childElementCount) body.appendChild(makeElement('p', 'settings-hint', 'Загрузка…'));
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    body.textContent = '';
    body.appendChild(makeElement('p', 'settings-hint', 'Нет подключения к серверу сообщений.'));
    return;
  }
  let members = [];
  let requests = [];
  let invite = null;
  try {
    const result = await state.hub.invoke('GetSpaceMembers', spaceId);
    members = Array.isArray(result) ? result : [];
    state.spaceMembers.set(spaceId, members);
  } catch { members = state.spaceMembers.get(spaceId) || []; }
  if (isSpaceAdmin(space)) {
    try {
      const result = await state.hub.invoke('GetJoinRequests', spaceId);
      requests = Array.isArray(result) ? result : [];
    } catch { requests = []; }
  }
  try { invite = await state.hub.invoke('GetSpaceInvite', spaceId); } catch { invite = null; }
  if (overlay.hidden || state.spaceManageSpaceId !== spaceId) return;
  body.textContent = '';
  state.spaceSettingsControls = null;

  // Ссылка-приглашение
  const inviteSection = makeElement('div', 'space-manage-section');
  inviteSection.appendChild(makeElement('h3', null, 'Ссылка-приглашение'));
  const hasInvite = !!(invite && invite.token && !(Number(invite.revokedAtUnixMs) > 0));
  if (hasInvite) {
    const linkRow = makeElement('div', 'space-manage-row');
    const linkInput = document.createElement('input');
    linkInput.type = 'text';
    linkInput.readOnly = true;
    linkInput.className = 'space-invite-link';
    linkInput.value = inviteLinkForToken(invite.token);
    linkRow.appendChild(linkInput);
    const copy = makeElement('button', 'ghost-btn', 'Копировать');
    copy.type = 'button';
    copy.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(linkInput.value);
        showToast('Ссылка скопирована', 'ok', 1600);
      } catch {
        try { linkInput.select(); document.execCommand('copy'); } catch { /* ignore */ }
        showToast('Ссылка выделена — скопируйте вручную.', 'ok', 2000);
      }
    });
    linkRow.appendChild(copy);
    if (isSpaceAdmin(space)) {
      const revoke = makeElement('button', 'ghost-btn danger-btn', 'Отозвать');
      revoke.type = 'button';
      revoke.addEventListener('click', async () => {
        if (!window.confirm('Отозвать ссылку-приглашение? Все активные ссылки перестанут работать.')) return;
        try {
          const ok = await state.hub.invoke('RevokeSpaceInvite', spaceId);
          if (!ok) throw new Error('Не удалось отозвать ссылку.');
          showToast('Ссылка отозвана', 'ok', 1700);
          await renderSpaceManageBody();
        } catch (err) {
          showToast(err && err.message ? err.message : 'Не удалось отозвать ссылку.', 'error');
        }
      });
      linkRow.appendChild(revoke);
    }
    inviteSection.appendChild(linkRow);
    inviteSection.appendChild(makeElement('p', 'settings-hint', 'Ссылка работает для вступления в пространство в приложении и Web-клиенте.'));
  } else {
    const create = makeElement('button', 'ghost-btn', 'Создать ссылку-приглашение');
    create.type = 'button';
    create.addEventListener('click', async () => {
      try {
        const created = await state.hub.invoke('CreateSpaceInvite', spaceId);
        if (!created || !created.token) throw new Error('Не удалось создать ссылку.');
        await renderSpaceManageBody();
      } catch (err) {
        showToast(err && err.message ? err.message : 'Не удалось создать ссылку.', 'error');
      }
    });
    inviteSection.appendChild(create);
  }
  body.appendChild(inviteSection);

  // Участники
  const membersSection = makeElement('div', 'space-manage-section');
  membersSection.appendChild(makeElement('h3', null, `Участники · ${members.length}`));
  if (isSpaceAdmin(space)) {
    const inviteRow = makeElement('div', 'space-manage-row');
    const usernameInput = document.createElement('input');
    usernameInput.type = 'text';
    usernameInput.placeholder = 'Логин участника (@username)';
    usernameInput.maxLength = 32;
    usernameInput.autocomplete = 'off';
    const inviteBtn = makeElement('button', 'primary-btn', 'Пригласить');
    inviteBtn.type = 'button';
    inviteBtn.addEventListener('click', async () => {
      if (inviteBtn.disabled) return;
      inviteBtn.disabled = true;
      try {
        await inviteSpaceMemberByUsername(spaceId, usernameInput.value);
        usernameInput.value = '';
      } catch (err) {
        showToast(err && err.message ? err.message : 'Не удалось пригласить участника.', 'error');
      } finally {
        inviteBtn.disabled = false;
      }
    });
    usernameInput.addEventListener('keydown', (event) => {
      if (event.key === 'Enter') { event.preventDefault(); inviteBtn.click(); }
    });
    inviteRow.appendChild(usernameInput);
    inviteRow.appendChild(inviteBtn);
    membersSection.appendChild(inviteRow);
  }
  const roleWeight = { owner: 0, admin: 1, member: 2, guest: 3 };
  const sortedMembers = members.slice().sort((a, b) => {
    const diff = (roleWeight[a.role] ?? 9) - (roleWeight[b.role] ?? 9);
    if (diff !== 0) return diff;
    return String(a.username || '').localeCompare(String(b.username || ''));
  });
  if (sortedMembers.length === 0) {
    membersSection.appendChild(makeElement('p', 'settings-hint', 'Участники не загружены.'));
  }
  for (const member of sortedMembers) {
    const row = makeElement('div', 'space-member-row');
    const main = makeElement('div', 'space-member-main');
    const nameLine = makeElement('div', 'space-member-name');
    nameLine.appendChild(document.createTextNode((member.displayName || member.username || 'Участник') +
      (member.userId === state.user.id ? ' (вы)' : '')));
    const roleBadge = makeElement('span', 'space-role-badge ' + (member.role || ''),
      member.role === 'owner' ? 'Владелец' : member.role === 'admin' ? 'Администратор' :
      member.role === 'guest' ? 'Гость' : 'Участник');
    nameLine.appendChild(roleBadge);
    main.appendChild(nameLine);
    const subParts = ['@' + (member.username || '')];
    if (member.tag) subParts.push('@' + member.tag);
    subParts.push(member.canPost ? '✍ пишет' : '👁 только чтение');
    if (member.mutedUntilUnixMs > Date.now()) subParts.push('🔇 до ' + formatDateTime(member.mutedUntilUnixMs));
    if (member.onlineStatus) subParts.push(member.onlineStatus);
    main.appendChild(makeElement('div', 'space-member-sub', subParts.join(' · ')));
    row.appendChild(main);
    if (isSpaceAdmin(space) && member.userId !== state.user.id && member.role !== 'owner') {
      const menu = makeElement('button', 'ghost-btn', '⋯');
      menu.type = 'button';
      menu.title = 'Управление участником';
      menu.addEventListener('click', () => { openMemberActions(space, member).catch(() => {}); });
      row.appendChild(menu);
    }
    membersSection.appendChild(row);
  }
  body.appendChild(membersSection);

  // Заявки на вступление
  if (isSpaceAdmin(space)) {
    const reqSection = makeElement('div', 'space-manage-section');
    reqSection.appendChild(makeElement('h3', null, `Заявки на вступление · ${requests.length}`));
    if (requests.length === 0) {
      reqSection.appendChild(makeElement('p', 'settings-hint', 'Новых заявок нет.'));
    } else {
      for (const request of requests) {
        const row = makeElement('div', 'space-join-request');
        const title = makeElement('div', 'space-member-name', '@' + (request.username || '') + ' → ' + space.name);
        row.appendChild(title);
        if (request.message) row.appendChild(makeElement('div', 'space-member-sub', String(request.message).slice(0, 300)));
        const actions = makeElement('div', 'space-join-actions');
        const accept = makeElement('button', 'primary-btn', 'Принять');
        accept.type = 'button';
        accept.addEventListener('click', () => { resolveSpaceJoinRequest(spaceId, request, true).catch(() => {}); });
        const reject = makeElement('button', 'ghost-btn', 'Отклонить');
        reject.type = 'button';
        reject.addEventListener('click', () => { resolveSpaceJoinRequest(spaceId, request, false).catch(() => {}); });
        actions.appendChild(accept);
        actions.appendChild(reject);
        row.appendChild(actions);
        reqSection.appendChild(row);
      }
    }
    body.appendChild(reqSection);
  }

  // Настройки пространства
  if (isSpaceAdmin(space)) {
    const settingsSection = makeElement('div', 'space-manage-section');
    settingsSection.appendChild(makeElement('h3', null, 'Настройки пространства'));
    const nameInput = document.createElement('input');
    nameInput.type = 'text';
    nameInput.maxLength = 80;
    nameInput.value = space.name;
    nameInput.placeholder = 'Название';
    settingsSection.appendChild(nameInput);
    const descInput = document.createElement('textarea');
    descInput.rows = 2;
    descInput.maxLength = 300;
    descInput.placeholder = 'Описание';
    descInput.value = space.description || '';
    settingsSection.appendChild(descInput);
    const publicLabel = makeElement('label', 'switch');
    const publicInput = document.createElement('input');
    publicInput.type = 'checkbox';
    publicInput.checked = !!space.isPublic;
    publicLabel.appendChild(publicInput);
    publicLabel.appendChild(document.createTextNode(' Открытое — можно вступить из списка'));
    settingsSection.appendChild(publicLabel);
    const hiddenLabel = makeElement('label', 'switch');
    const hiddenInput = document.createElement('input');
    hiddenInput.type = 'checkbox';
    hiddenInput.checked = !!space.isHidden;
    hiddenLabel.appendChild(hiddenInput);
    hiddenLabel.appendChild(document.createTextNode(' Скрыть из списка доступных пространств'));
    settingsSection.appendChild(hiddenLabel);
    let signInput = null;
    if (space.type === 'channel') {
      const signLabel = makeElement('label', 'switch');
      signInput = document.createElement('input');
      signInput.type = 'checkbox';
      signInput.checked = !!space.signMessages;
      signLabel.appendChild(signInput);
      signLabel.appendChild(document.createTextNode(' Подписывать посты именем автора'));
      settingsSection.appendChild(signLabel);
    }
    const callsLabel = makeElement('label', 'switch');
    const callsInput = document.createElement('input');
    callsInput.type = 'checkbox';
    callsInput.checked = space.callsEnabled !== false;
    callsLabel.appendChild(callsInput);
    callsLabel.appendChild(document.createTextNode(' Разрешить звонки в пространстве'));
    settingsSection.appendChild(callsLabel);
    state.spaceSettingsControls = { nameInput, descInput, publicInput, hiddenInput, signInput, callsInput };
    const avatarRow = makeElement('div', 'space-manage-row');
    const avatarInput = document.createElement('input');
    avatarInput.type = 'file';
    avatarInput.accept = 'image/*';
    avatarInput.hidden = true;
    const avatarBtn = makeElement('button', 'ghost-btn', '🖼 Изменить фото');
    avatarBtn.type = 'button';
    const avatarRemove = makeElement('button', 'ghost-btn', 'Убрать фото');
    avatarRemove.type = 'button';
    const avatarHint = makeElement('span', 'settings-hint', space.avatarBase64 ? 'Фото задано' : 'Без фото');
    avatarBtn.addEventListener('click', () => avatarInput.click());
    avatarInput.addEventListener('change', async () => {
      const file = avatarInput.files && avatarInput.files[0];
      avatarInput.value = '';
      if (!file) return;
      try {
        const base64 = await readImageFileAsBase64(file, 256);
        state.spaceAvatarBase64Draft = base64;
        avatarHint.textContent = 'Новое фото готово к сохранению';
      } catch (err) {
        showToast(err && err.message ? err.message : 'Не удалось прочитать изображение.', 'error');
      }
    });
    avatarRemove.addEventListener('click', () => {
      state.spaceAvatarBase64Draft = '';
      avatarHint.textContent = 'Фото будет удалено после сохранения';
    });
    avatarRow.appendChild(avatarBtn);
    avatarRow.appendChild(avatarRemove);
    avatarRow.appendChild(avatarHint);
    avatarRow.appendChild(avatarInput);
    settingsSection.appendChild(avatarRow);
    const saveBtn = makeElement('button', 'primary-btn', 'Сохранить настройки');
    saveBtn.type = 'button';
    saveBtn.addEventListener('click', () => { saveSpaceSettingsFromManage(spaceId).catch(() => {}); });
    settingsSection.appendChild(saveBtn);
    body.appendChild(settingsSection);
  }

  // Выход / удаление
  const dangerSection = makeElement('div', 'space-manage-section');
  dangerSection.appendChild(makeElement('h3', null, 'Действия с пространством'));
  if (space.myRole === 'owner') {
    const deleteBtn = makeElement('button', 'ghost-btn danger-btn', 'Удалить пространство');
    deleteBtn.type = 'button';
    deleteBtn.addEventListener('click', () => { leaveOrDeleteSpace(spaceId, true).catch(() => {}); });
    dangerSection.appendChild(deleteBtn);
  } else {
    const leaveBtn = makeElement('button', 'ghost-btn danger-btn', 'Покинуть пространство');
    leaveBtn.type = 'button';
    leaveBtn.addEventListener('click', () => { leaveOrDeleteSpace(spaceId, false).catch(() => {}); });
    dangerSection.appendChild(leaveBtn);
  }
  body.appendChild(dangerSection);

  if (state.spaceManageFocus) {
    const focus = state.spaceManageFocus;
    state.spaceManageFocus = '';
    setTimeout(() => {
      try {
        if (focus === 'invite' && inviteSection) inviteSection.scrollIntoView({ block: 'start', behavior: 'smooth' });
        else if (focus === 'members' && membersSection) membersSection.scrollIntoView({ block: 'start', behavior: 'smooth' });
        else if (focus === 'settings' && body.lastElementChild) body.lastElementChild.scrollIntoView({ block: 'end' });
      } catch { /* ignore */ }
    }, 30);
  }
}

// ----- Приглашения по ссылке -----
function captureInviteFromUrl() {
  try {
    const url = new URL(window.location.href);
    let token = '';
    for (const name of ['invite', 'inviteToken', 'join']) {
      const value = url.searchParams.get(name);
      if (value) { token = value; break; }
    }
    if (!token) {
      const hash = url.hash || '';
      const match = hash.match(/(?:^#?|&)(?:invite|inviteToken|join)=([^&]+)/);
      if (match) token = decodeURIComponent(match[1]);
    }
    if (!token) {
      const pathMatch = url.pathname.match(/^\/invite\/([^/]+)$/);
      if (pathMatch) token = decodeURIComponent(pathMatch[1]);
    }
    token = String(token || '').trim();
    if (!/^[A-Za-z0-9_-]{8,96}$/.test(token)) return;
    state.pendingInviteToken = token;
    url.searchParams.delete('invite');
    url.searchParams.delete('inviteToken');
    url.searchParams.delete('join');
    if (/^#?.*(?:invite|inviteToken|join)=/.test(url.hash || '')) url.hash = '';
    if (url.pathname !== '/app/' && url.pathname !== '/app/index.html' && url.pathname === '/app') url.pathname = '/app/';
    window.history.replaceState({}, '', url.pathname + (url.search || '') + (url.hash || ''));
  } catch { /* ignore */ }
}

async function processPendingInvite() {
  const token = state.pendingInviteToken;
  if (!token) return;
  if (!state.token || !state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  state.pendingInviteToken = null;
  try {
    const info = await api('/api/invites/' + encodeURIComponent(token), { auth: false });
    if (!info || Number(info.revokedAtUnixMs) > 0) throw new Error('Приглашение недействительно или отозвано.');
    const confirmed = window.confirm(`Вступить в пространство «${info.spaceName || 'Пространство'}»?`);
    if (!confirmed) return;
    const result = await state.hub.invoke('JoinSpaceByInvite', token);
    if (!result || !result.success) {
      throw new Error(result && result.error === 'banned'
        ? 'Ваш аккаунт заблокирован.' : 'Приглашение недействительно или отозвано.');
    }
    if (result.space) upsertSpace(result.space);
    await loadSpaces();
    const space = result.space || Array.from(state.spaces.values()).find((item) => item.id === info.spaceId);
    showToast(space ? `Вы вступили в «${space.name}»` : 'Вы вступили в пространство', 'ok', 2200);
    if (space) await openSpace(space.id);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось вступить по приглашению.', 'error', 3600);
  }
}

// ----- Отложенные посты пространств -----
function formatDateTimeLocalInput(ts) {
  const d = new Date(ts);
  const pad = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

function getScheduledSpacePostsFor(spaceId) {
  return (state.scheduledSpacePosts || [])
    .filter((post) => post.spaceId === spaceId)
    .slice()
    .sort((a, b) => (a.sendAtUnixMs || 0) - (b.sendAtUnixMs || 0));
}

function renderScheduledPostsList(spaceId) {
  const container = $('spaceScheduledList');
  if (!container) return;
  container.textContent = '';
  const posts = getScheduledSpacePostsFor(spaceId);
  if (posts.length === 0) {
    container.appendChild(makeElement('p', 'settings-hint', 'В этом пространстве нет отложенных постов.'));
    return;
  }
  for (const post of posts) {
    const item = makeElement('div', 'scheduled-item');
    const main = makeElement('div', 'scheduled-main');
    main.appendChild(makeElement('div', 'scheduled-time', formatDateTime(post.sendAtUnixMs)));
    main.appendChild(makeElement('div', 'scheduled-preview', post.preview || 'Без текста'));
    item.appendChild(main);
    const cancel = makeElement('button', 'ghost-btn danger-btn', 'Отменить');
    cancel.type = 'button';
    cancel.addEventListener('click', () => {
      state.scheduledSpacePosts = state.scheduledSpacePosts.filter((entry) => entry.id !== post.id);
      saveCacheSoon();
      renderScheduledPostsList(spaceId);
      renderSpaceToolbar();
      showToast('Отложенный пост отменён', 'ok', 1600);
    });
    item.appendChild(cancel);
    container.appendChild(item);
  }
}

function openSpaceScheduleOverlay() {
  const space = state.spaces.get(state.activeSpaceId);
  if (!space) return;
  const text = $('messageInput').value.trim();
  state.spaceScheduledDraft = text;
  $('spaceSchedulePreview').textContent = text
    ? 'К публикации: ' + text.slice(0, 200)
    : 'Напишите текст в поле сообщения, затем нажмите «Отложить».';
  const defaultAt = Date.now() + 10 * 60 * 1000;
  $('spaceScheduleAt').value = formatDateTimeLocalInput(defaultAt);
  $('spaceScheduleAt').min = formatDateTimeLocalInput(Date.now() + 60000);
  $('spaceScheduleStatus').textContent = '';
  $('spaceScheduleStatus').className = 'settings-status';
  $('spaceScheduleSubmit').disabled = !text || !space.canPost || isActiveSpaceTopicClosed();
  renderScheduledPostsList(space.id);
  $('spaceScheduleOverlay').hidden = false;
}

function closeSpaceScheduleOverlay() {
  $('spaceScheduleOverlay').hidden = true;
  state.spaceScheduledDraft = '';
}

async function submitScheduledSpacePost() {
  const space = state.spaces.get(state.activeSpaceId);
  const status = $('spaceScheduleStatus');
  const button = $('spaceScheduleSubmit');
  if (!space || button.disabled) return;
  const text = String(state.spaceScheduledDraft || '').trim();
  if (!text) {
    status.className = 'settings-status error';
    status.textContent = 'Напишите текст сообщения в поле ввода.';
    return;
  }
  if (!space.canPost || isActiveSpaceTopicClosed()) {
    status.className = 'settings-status error';
    status.textContent = 'В этой теме/пространстве отправка недоступна.';
    return;
  }
  const sendAtUnixMs = new Date($('spaceScheduleAt').value).getTime();
  if (!Number.isFinite(sendAtUnixMs) || sendAtUnixMs <= Date.now() + 2000) {
    status.className = 'settings-status error';
    status.textContent = 'Укажите будущее время отправки.';
    return;
  }
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    status.className = 'settings-status error';
    status.textContent = 'Нет подключения к серверу сообщений.';
    return;
  }
  button.disabled = true;
  status.className = 'settings-status';
  status.textContent = 'Шифрование и сохранение…';
  try {
    const key = await ensureSpaceKey(space.id);
    if (!key) throw new Error('Нет ключа шифрования пространства.');
    const members = await ensureSpaceMembers(space.id).catch(() => state.spaceMembers.get(space.id) || []);
    const messageId = SC.newGuid();
    const payload = {
      kind: 'text',
      text: text.slice(0, 4096),
      mentions: parseSpaceMentions(text.slice(0, 4096), members, isSpaceAdmin(space)),
    };
    if (state.spaceReply) Object.assign(payload, spaceReplyPayloadFields());
    const cipher = await SC.encryptSpaceMessage(
      key, space.id, messageId, state.user.id, encodeSpacePayload(payload), state.identity);
    const post = {
      id: messageId,
      spaceId: space.id,
      topicId: state.activeTopicId || null,
      sendAtUnixMs,
      preview: text.slice(0, 120),
      cipher,
    };
    state.scheduledSpacePosts.push(post);
    state.scheduledSpacePosts.sort((a, b) => (a.sendAtUnixMs || 0) - (b.sendAtUnixMs || 0));
    $('messageInput').value = '';
    delete state.drafts['space:' + space.id];
    autoResizeInput();
    cancelReply();
    saveCacheSoon();
    status.textContent = '';
    closeSpaceScheduleOverlay();
    renderSpaceToolbar();
    renderScheduledPostsList(space.id);
    showToast('Пост отложен до ' + formatDateTime(sendAtUnixMs), 'ok', 2200);
    flushScheduledSpacePosts().catch(() => {});
  } catch (err) {
    status.className = 'settings-status error';
    status.textContent = err && err.message ? err.message : 'Не удалось отложить пост.';
  } finally {
    button.disabled = false;
  }
}

function startScheduledSpacePostTimer() {
  clearInterval(state.spaceScheduledTimer);
  state.spaceScheduledTimer = setInterval(() => {
    if (state.token) {
      flushScheduledSpacePosts().catch(() => {});
      flushScheduledPrivateMessages().catch(() => {});
    }
  }, 15000);
}

async function flushScheduledSpacePosts() {
  if (state.flushingScheduled || !state.token || !state.user) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  if (!Array.isArray(state.scheduledSpacePosts) || state.scheduledSpacePosts.length === 0) return;
  state.flushingScheduled = true;
  try {
    const now = Date.now();
    const due = state.scheduledSpacePosts
      .filter((post) => post && post.cipher && Number(post.sendAtUnixMs) <= now)
      .sort((a, b) => (a.sendAtUnixMs || 0) - (b.sendAtUnixMs || 0));
    for (const post of due) {
      if (state.hub.state !== signalR.HubConnectionState.Connected) break;
      try {
        const sent = await state.hub.invoke('SendSpaceMessage', {
          spaceId: post.spaceId,
          topicId: post.topicId || null,
          cipher: post.cipher,
        });
        state.scheduledSpacePosts = state.scheduledSpacePosts.filter((entry) => entry.id !== post.id);
        saveCacheSoon();
        if (sent) {
          await enqueueSpaceMessage(sent);
          showToast('Отложенный пост опубликован', 'ok', 1900);
        } else {
          showToast('Отложенный пост не опубликован: нет прав или пространство недоступно.', 'error', 4200);
        }
        if (!$('spaceScheduleOverlay').hidden) renderScheduledPostsList(state.activeSpaceId);
        renderSpaceToolbar();
      } catch {
        break;
      }
    }
  } finally {
    state.flushingScheduled = false;
  }
}

// ----- Закреплённые сообщения -----
function getSpacePinnedMessages(spaceId) {
  return (state.spaceMessages.get(spaceId) || []).filter((msg) => msg && msg.isPinned && msg.kind !== 'pollvote');
}

function openSpacePinnedOverlay() {
  const space = state.spaces.get(state.activeSpaceId);
  if (!space) return;
  const pinned = getSpacePinnedMessages(space.id);
  const overlay = makeElement('div', 'picker-overlay');
  const card = makeElement('div', 'picker-card');
  const head = makeElement('div', 'picker-head');
  head.appendChild(makeElement('h2', null, 'Закреплённые сообщения'));
  const close = makeElement('button', 'icon-btn', '✕');
  close.type = 'button';
  head.appendChild(close);
  card.appendChild(head);
  const dismiss = () => overlay.remove();
  close.addEventListener('click', dismiss);
  overlay.addEventListener('click', (event) => { if (event.target === overlay) dismiss(); });
  if (pinned.length === 0) {
    card.appendChild(makeElement('p', 'settings-hint', 'В загруженной ленте нет закреплённых сообщений. Закрепить сообщение могут владелец или администратор.'));
  } else {
    for (const msg of pinned) {
      const button = makeElement('button', 'ghost-btn action-sheet-btn');
      button.type = 'button';
      const author = msg.isMine ? 'Вы' : (msg.senderUsername ? '@' + msg.senderUsername : 'Участник');
      button.textContent = '📌 ' + author + ': ' + formatSpaceMessageText(msg).replace(/\s+/g, ' ').slice(0, 180);
      button.addEventListener('click', async () => {
        dismiss();
        if ((msg.topicId || null) !== (state.activeTopicId || null)) {
          await selectSpaceTopic(space.id, msg.topicId || null);
        }
        requestAnimationFrame(() => {
          const selector = safeMessageSelector(msg.id);
      const hit = selector ? $('messages').querySelector(selector) : null;
          if (hit) {
            try { hit.scrollIntoView({ block: 'center', behavior: 'smooth' }); } catch { /* ignore */ }
            hit.classList.add('search-current');
            setTimeout(() => hit.classList.remove('search-current'), 2200);
          }
        });
      });
      card.appendChild(button);
    }
  }
  overlay.appendChild(card);
  document.body.appendChild(overlay);
}

async function ensureSpaceMembers(spaceId, force = false) {
  if (!spaceId) return [];
  if (!force && state.spaceMembers.has(spaceId)) return state.spaceMembers.get(spaceId) || [];
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    return state.spaceMembers.get(spaceId) || [];
  }
  try {
    const result = await state.hub.invoke('GetSpaceMembers', spaceId);
    const members = Array.isArray(result) ? result : [];
    state.spaceMembers.set(spaceId, members);
    return members;
  } catch {
    return state.spaceMembers.get(spaceId) || [];
  }
}

function spaceMemberLookup(spaceId) {
  const lookup = new Map();
  for (const member of (state.spaceMembers.get(spaceId) || [])) {
    if (!member) continue;
    const username = String(member.username || '').trim().toLowerCase();
    const tag = String(member.tag || '').replace(/^@/, '').trim().toLowerCase();
    if (username) lookup.set(username, member);
    if (tag) lookup.set(tag, member);
  }
  return lookup;
}

function findSpaceMember(spaceId, usernameOrTag) {
  const key = String(usernameOrTag || '').replace(/^@/, '').trim().toLowerCase();
  if (!key) return null;
  return spaceMemberLookup(spaceId).get(key) || null;
}

function parseSpaceMentions(text, members, allowAll = false) {
  const canonical = new Map();
  for (const member of (members || [])) {
    if (!member) continue;
    const username = String(member.username || '').trim();
    const tag = String(member.tag || '').replace(/^@/, '').trim();
    const target = tag || username;
    if (!target) continue;
    if (username) canonical.set(username.toLowerCase(), target);
    if (tag) canonical.set(tag.toLowerCase(), target);
  }
  const out = [];
  const seen = new Set();
  let allSeen = false;
  const re = /(?<![A-Za-z0-9_@])@([A-Za-z0-9_]{1,32})/g;
  let match;
  while ((match = re.exec(String(text || '')))) {
    const lower = match[1].toLowerCase();
    if (lower === 'all') { allSeen = true; continue; }
    const target = canonical.get(lower);
    if (!target) continue;
    const targetLower = target.toLowerCase();
    if (!seen.has(targetLower) && out.length < 16) {
      seen.add(targetLower);
      out.push(target);
    }
  }
  if (allowAll && allSeen && !seen.has('all')) out.push('all');
  return out.slice(0, 16);
}

function spaceMessageMentionInfo(msg, spaceId) {
  const meUsername = keyOf(state.user && state.user.username);
  const meTag = keyOf(state.user && state.user.tag);
  const tokens = new Set();
  for (const value of (Array.isArray(msg && msg.mentions) ? msg.mentions : [])) {
    tokens.add(String(value || '').replace(/^@/, '').trim().toLowerCase());
  }
  const text = String((msg && msg.text) || '');
  const re = /(?<![A-Za-z0-9_@])@([A-Za-z0-9_]{1,32})/g;
  let match;
  while ((match = re.exec(text))) tokens.add(match[1].toLowerCase());
  const matchesMe = (token) => token && (token === meUsername || (meTag && token === meTag));
  let me = false;
  let all = false;
  for (const token of tokens) {
    if (matchesMe(token)) me = true;
    if (token === 'all' && (Array.isArray(msg.mentions) && msg.mentions.some((v) => keyOf(v) === 'all'))) {
      all = true;
    }
  }
  const replySender = keyOf(msg && msg.replyToSender);
  const replyMe = !!(replySender && (replySender === meUsername || (meTag && replySender === meTag)));
  return { me, all, replyMe };
}

function appendSpaceRichText(container, text, spaceId) {
  const value = String(text || '');
  if (!value) return;
  const lookup = spaceMemberLookup(spaceId);
  const re = /(?<![A-Za-z0-9_@])@([A-Za-z0-9_]{1,32})/g;
  let last = 0;
  let match;
  while ((match = re.exec(value))) {
    const token = match[1];
    const lower = token.toLowerCase();
    const known = lower === 'all' || lookup.has(lower);
    if (match.index > last) container.appendChild(document.createTextNode(value.slice(last, match.index)));
    if (known) {
      container.appendChild(makeElement('span', 'space-mention' + (lower === 'all' ? ' all' : ''), '@' + token));
    } else {
      container.appendChild(document.createTextNode(match[0]));
    }
    last = match.index + match[0].length;
  }
  if (last < value.length) container.appendChild(document.createTextNode(value.slice(last)));
}

function getSpaceMentionMessages(spaceId) {
  if (!spaceId) return [];
  return (state.spaceMessages.get(spaceId) || []).filter((msg) => {
    if (!msg || msg.decryptError || msg.isMine || msg.commentToMessageId) return false;
    if ((msg.topicId || null) !== (state.activeTopicId || null)) return false;
    const info = spaceMessageMentionInfo(msg, spaceId);
    return info.me || info.all || info.replyMe;
  });
}

function jumpToNextSpaceMention() {
  const spaceId = state.activeSpaceId;
  if (!spaceId) return;
  const list = getSpaceMentionMessages(spaceId);
  if (list.length === 0) {
    showToast('Непрочитанных упоминаний нет.', 'ok', 1600);
    return;
  }
  const index = Number(state.spaceMentionJumpIndex) || 0;
  const target = list[index % list.length];
  state.spaceMentionJumpIndex = (index + 1) % list.length;
  const container = $('messages');
  const selector = safeMessageSelector(target.id);
  const bubble = container && selector ? container.querySelector(selector) : null;
  if (bubble) {
    try { bubble.scrollIntoView({ block: 'center', behavior: 'smooth' }); }
    catch { container.scrollTop = Math.max(0, bubble.offsetTop - container.clientHeight / 2); }
    bubble.classList.add('search-current');
    setTimeout(() => bubble.classList.remove('search-current'), 2000);
  } else {
    showToast('Сообщение с упоминанием не найдено в текущей ленте.', 'error', 2200);
  }
}

function closeSpaceMentionMenu() {
  state.spaceMention.open = false;
  state.spaceMention.items = [];
  state.spaceMention.index = 0;
  const menu = $('spaceMentionMenu');
  if (menu) {
    menu.hidden = true;
    menu.textContent = '';
  }
}

function spaceMentionCandidates(spaceId, query) {
  const space = state.spaces.get(spaceId);
  if (!space) return [];
  const q = String(query || '').toLowerCase();
  const out = [];
  if (isSpaceAdmin(space) && 'all'.includes(q)) {
    out.push({ token: 'all', label: '@all', sub: 'Уведомить всех участников', all: true });
  }
  const members = (state.spaceMembers.get(spaceId) || []).slice().sort((a, b) =>
    String(a.displayName || a.username || '').localeCompare(String(b.displayName || b.username || '')));
  const seen = new Set();
  for (const member of members) {
    if (!member || !member.username) continue;
    const tag = String(member.tag || '').replace(/^@/, '').trim() || String(member.username);
    const lower = tag.toLowerCase();
    if (seen.has(lower)) continue;
    const display = String(member.displayName || member.username);
    if (q && !lower.includes(q) && !String(member.username).toLowerCase().includes(q) && !display.toLowerCase().includes(q)) continue;
    seen.add(lower);
    out.push({
      token: tag,
      label: '@' + tag,
      sub: display + (keyOf(member.username) !== keyOf(tag) ? ' · @' + member.username : ''),
    });
    if (out.length >= 8) break;
  }
  return out;
}

function renderSpaceMentionMenu() {
  const menu = $('spaceMentionMenu');
  if (!menu) return;
  menu.textContent = '';
  if (!state.spaceMention.open || state.spaceMention.items.length === 0) {
    menu.hidden = true;
    return;
  }
  menu.hidden = false;
  state.spaceMention.items.forEach((item, index) => {
    const button = makeElement('button', 'space-mention-item' + (index === state.spaceMention.index ? ' active' : ''));
    button.type = 'button';
    button.appendChild(makeElement('span', null, item.label));
    button.appendChild(makeElement('small', null, item.sub || ''));
    button.addEventListener('mousedown', (event) => event.preventDefault());
    button.addEventListener('click', () => insertSpaceMention(item.token));
    menu.appendChild(button);
  });
}

function updateSpaceMentionSuggestions() {
  if (!state.activeSpaceId) { closeSpaceMentionMenu(); return; }
  const input = $('messageInput');
  if (!input || input.disabled || state.spaceEditing || $('chatView').hidden) {
    closeSpaceMentionMenu();
    return;
  }
  const value = input.value || '';
  const caret = input.selectionStart === null || input.selectionStart === undefined ? value.length : input.selectionStart;
  const before = value.slice(0, caret);
  const match = before.match(/(?:^|[\s(])@([A-Za-z0-9_]*)$/);
  if (!match) { closeSpaceMentionMenu(); return; }
  const query = match[1];
  const items = spaceMentionCandidates(state.activeSpaceId, query);
  if (items.length === 0) { closeSpaceMentionMenu(); return; }
  state.spaceMention.open = true;
  state.spaceMention.items = items;
  state.spaceMention.index = Math.min(state.spaceMention.index || 0, items.length - 1);
  state.spaceMention.start = caret - query.length - 1;
  state.spaceMention.end = caret;
  renderSpaceMentionMenu();
}

function insertSpaceMention(token) {
  const input = $('messageInput');
  if (!input || !token) return;
  const start = Number(state.spaceMention.start) || 0;
  const end = Number(state.spaceMention.end) || start;
  const value = input.value || '';
  const insert = '@' + token + ' ';
  input.value = value.slice(0, start) + insert + value.slice(end);
  const pos = start + insert.length;
  closeSpaceMentionMenu();
  try { input.setSelectionRange(pos, pos); input.focus({ preventScroll: true }); } catch { /* ignore */ }
  autoResizeInput();
  input.dispatchEvent(new Event('input', { bubbles: true }));
}

function handleSpaceMentionKeydown(event) {
  if (!state.spaceMention.open || !$('spaceMentionMenu') || $('spaceMentionMenu').hidden) return false;
  const items = state.spaceMention.items || [];
  if (items.length === 0) return false;
  if (event.key === 'ArrowDown') {
    event.preventDefault();
    state.spaceMention.index = (state.spaceMention.index + 1) % items.length;
    renderSpaceMentionMenu();
    return true;
  }
  if (event.key === 'ArrowUp') {
    event.preventDefault();
    state.spaceMention.index = (state.spaceMention.index - 1 + items.length) % items.length;
    renderSpaceMentionMenu();
    return true;
  }
  if (event.key === 'Enter' || event.key === 'Tab') {
    event.preventDefault();
    const item = items[state.spaceMention.index] || items[0];
    if (item) insertSpaceMention(item.token);
    return true;
  }
  if (event.key === 'Escape') {
    event.preventDefault();
    closeSpaceMentionMenu();
    return true;
  }
  return false;
}

function spaceCommentsForPost(spaceId, postId) {
  return (state.spaceMessages.get(spaceId) || [])
    .filter((msg) => msg && msg.commentToMessageId === postId && !msg.decryptError)
    .slice()
    .sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
}

function getSpaceCommentCounts(spaceId) {
  const counts = new Map();
  for (const msg of (state.spaceMessages.get(spaceId) || [])) {
    if (!msg || !msg.commentToMessageId) continue;
    counts.set(msg.commentToMessageId, (counts.get(msg.commentToMessageId) || 0) + 1);
  }
  return counts;
}

function renderSpaceCommentsIfOpen(spaceId = null) {
  if (!state.spaceComments.spaceId || $('spaceCommentsOverlay').hidden) return;
  if (spaceId && state.spaceComments.spaceId !== spaceId) return;
  renderSpaceComments();
}

async function openSpaceComments(post) {
  const space = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
  if (!space || space.type !== 'channel' || !post || !post.id) return;
  state.spaceComments = { spaceId: space.id, postId: post.id, replyTo: null, sending: false };
  $('spaceCommentsReply').hidden = true;
  $('spaceCommentsReply').textContent = '';
  $('spaceCommentsStatus').textContent = '';
  $('spaceCommentsStatus').className = 'settings-status';
  $('spaceCommentsInput').value = '';
  $('spaceCommentsOverlay').hidden = false;
  await ensureSpaceMembers(space.id).catch(() => []);
  renderSpaceComments();
  setTimeout(() => { try { $('spaceCommentsInput').focus({ preventScroll: true }); } catch { /* ignore */ } }, 40);
}

function closeSpaceComments() {
  const overlay = $('spaceCommentsOverlay');
  if (overlay) overlay.hidden = true;
  state.spaceComments = { spaceId: null, postId: null, replyTo: null, sending: false };
}

function setSpaceCommentReply(comment) {
  if (!comment) return;
  state.spaceComments.replyTo = comment;
  const box = $('spaceCommentsReply');
  const author = comment.senderUsername ? '@' + comment.senderUsername : 'комментарию';
  box.textContent = '';
  const text = makeElement('span', null, 'Ответ ' + author + ': ' + String(comment.text || 'Комментарий').replace(/\s+/g, ' ').slice(0, 120));
  const cancel = makeElement('button', null, '✕');
  cancel.type = 'button';
  cancel.title = 'Отменить ответ';
  cancel.setAttribute('aria-label', 'Отменить ответ');
  cancel.addEventListener('click', () => {
    state.spaceComments.replyTo = null;
    box.hidden = true;
    box.textContent = '';
  });
  box.appendChild(text);
  box.appendChild(cancel);
  box.hidden = false;
  try { $('spaceCommentsInput').focus({ preventScroll: true }); } catch { /* ignore */ }
}

function renderSpaceComments() {
  const stateComments = state.spaceComments;
  if (!stateComments.spaceId || !stateComments.postId) return;
  const overlay = $('spaceCommentsOverlay');
  if (overlay.hidden) return;
  const space = state.spaces.get(stateComments.spaceId);
  const list = state.spaceMessages.get(stateComments.spaceId) || [];
  const post = list.find((item) => item.id === stateComments.postId) || null;
  const postBox = $('spaceCommentsPost');
  postBox.textContent = '';
  if (post) {
    const head = makeElement('div', 'space-comments-post-head');
    head.appendChild(makeElement('strong', null, '@' + (post.senderUsername || 'Участник')));
    head.appendChild(makeElement('span', null, formatDateTime(post.sentAt)));
    if (post.isPinned) head.appendChild(makeElement('span', null, '📌'));
    postBox.appendChild(head);
    const body = makeElement('div', null);
    appendSpaceRichText(body, formatSpaceMessageText(post), stateComments.spaceId);
    postBox.appendChild(body);
  } else {
    postBox.appendChild(makeElement('span', 'settings-hint', 'Сообщение недоступно.'));
  }
  const comments = spaceCommentsForPost(stateComments.spaceId, stateComments.postId);
  const commentsList = $('spaceCommentsList');
  commentsList.textContent = '';
  if (comments.length === 0) {
    commentsList.appendChild(makeElement('div', 'space-comments-empty', 'Комментариев пока нет. Напишите первый.'));
  } else {
    const lookup = spaceMemberLookup(stateComments.spaceId);
    const canModerate = isSpaceAdmin(space);
    for (const comment of comments) {
      const box = makeElement('div', 'space-comment');
      box.dataset.messageId = comment.id;
      const member = lookup.get(keyOf(comment.senderUsername)) || findSpaceMember(stateComments.spaceId, comment.senderUsername);
      const authorName = (member && (member.displayName || member.username)) || comment.senderUsername || 'Участник';
      const head = makeElement('div', 'space-comment-head');
      head.appendChild(makeElement('span', 'space-comment-author', '@' + (comment.senderUsername || 'unknown')));
      if (member && member.displayName && keyOf(member.displayName) !== keyOf(comment.senderUsername)) {
        head.appendChild(makeElement('span', null, '· ' + member.displayName));
      }
      box.appendChild(head);
      if (comment.replyToText) {
        const quote = makeElement('div', 'space-comment-quote',
          (comment.replyToSender ? '@' + comment.replyToSender + ': ' : '') + comment.replyToText);
        box.appendChild(quote);
      }
      const text = makeElement('div', 'space-comment-text');
      appendSpaceRichText(text, comment.text || '', stateComments.spaceId);
      box.appendChild(text);
      const reactions = normalizeReactions(comment.reactions || []);
      if (reactions.length > 0) {
        const groups = new Map();
        for (const reaction of reactions) {
          if (!groups.has(reaction.emoji)) groups.set(reaction.emoji, { count: 0, mine: false });
          const group = groups.get(reaction.emoji);
          group.count += 1;
          if (reaction.userId === state.user.id) group.mine = true;
        }
        const reactionBox = makeElement('div', 'space-comment-reactions');
        for (const [emoji, group] of groups) {
          const chip = makeElement('button', 'msg-reaction-btn' + (group.mine ? ' mine' : ''), `${emoji} ${group.count}`);
          chip.type = 'button';
          chip.addEventListener('click', (event) => {
            event.stopPropagation();
            toggleSpaceReaction(stateComments.spaceId, comment, emoji).catch(() => {});
          });
          reactionBox.appendChild(chip);
        }
        box.appendChild(reactionBox);
      }
      const foot = makeElement('div', 'space-comment-foot');
      foot.appendChild(makeElement('span', 'space-comment-time', formatMsgTime(comment.sentAt) + (comment.editedAt ? ' · изм.' : '')));
      const tools = makeElement('div', 'space-comment-tools');
      const addTool = (label, handler) => {
        const button = makeElement('button', 'space-comment-tool', label);
        button.type = 'button';
        button.addEventListener('click', (event) => { event.stopPropagation(); handler(); });
        tools.appendChild(button);
      };
      addTool('Ответить', () => setSpaceCommentReply(comment));
      addTool('☺', () => openSpaceReactionPicker(box, stateComments.spaceId, comment));
      if (comment.isMine || canModerate) {
        addTool('🗑', () => { deleteSpaceMessage(stateComments.spaceId, comment).catch(() => {}); });
      }
      foot.appendChild(tools);
      box.appendChild(foot);
      commentsList.appendChild(box);
    }
  }
  $('spaceCommentsSend').disabled = !space || !space.canPost || stateComments.sending;
  $('spaceCommentsInput').disabled = !space || !space.canPost || stateComments.sending;
  $('spaceCommentsInput').placeholder = space && space.canPost ? 'Написать комментарий…' : 'Комментирование недоступно';
}

async function sendSpaceComment() {
  const c = state.spaceComments;
  if (!c.spaceId || !c.postId || c.sending) return;
  const input = $('spaceCommentsInput');
  const text = input.value.trim();
  if (!text) return;
  const space = state.spaces.get(c.spaceId);
  if (!space || !space.canPost) {
    showToast('В этом пространстве нельзя оставлять комментарии.', 'error', 2400);
    return;
  }
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  c.sending = true;
  const status = $('spaceCommentsStatus');
  status.className = 'settings-status';
  status.textContent = 'Отправка…';
  $('spaceCommentsSend').disabled = true;
  $('spaceCommentsInput').disabled = true;
  try {
    const key = await ensureSpaceKey(c.spaceId);
    if (!key) throw new Error('Нет ключа шифрования пространства.');
    const members = await ensureSpaceMembers(c.spaceId).catch(() => state.spaceMembers.get(c.spaceId) || []);
    const post = (state.spaceMessages.get(c.spaceId) || []).find((item) => item.id === c.postId);
    const payload = {
      kind: 'text',
      text,
      commentToMessageId: c.postId,
      mentions: parseSpaceMentions(text, members, false),
    };
    if (c.replyTo) {
      payload.replyToMessageId = c.replyTo.id;
      payload.replyToText = String(c.replyTo.text || '').slice(0, 240);
      payload.replyToSender = c.replyTo.senderUsername || '';
    }
    const messageId = SC.newGuid();
    const cipher = await SC.encryptSpaceMessage(
      key, c.spaceId, messageId, state.user.id, encodeSpacePayload(payload), state.identity);
    const sent = await state.hub.invoke('SendSpaceMessage', {
      spaceId: c.spaceId,
      topicId: post ? (post.topicId || null) : (state.activeTopicId || null),
      cipher,
    });
    if (!sent) throw new Error('Сервер отклонил комментарий.');
    input.value = '';
    c.replyTo = null;
    $('spaceCommentsReply').hidden = true;
    $('spaceCommentsReply').textContent = '';
    status.textContent = '';
    await enqueueSpaceMessage(sent);
    renderSpaceComments();
  } catch (err) {
    status.className = 'settings-status error';
    status.textContent = err && err.message ? err.message : 'Не удалось отправить комментарий.';
  } finally {
    c.sending = false;
    $('spaceCommentsInput').disabled = !space.canPost;
    $('spaceCommentsSend').disabled = !space.canPost;
    try { $('spaceCommentsInput').focus({ preventScroll: true }); } catch { /* ignore */ }
  }
}

async function openSpaceViewersOverlay(spaceId, msg) {
  if (!msg) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  document.querySelectorAll('.space-viewers-overlay').forEach((node) => node.remove());
  const overlay = makeElement('div', 'picker-overlay space-viewers-overlay');
  const card = makeElement('div', 'picker-card space-viewers-card');
  const head = makeElement('div', 'picker-head');
  head.appendChild(makeElement('h2', null, 'Просмотрели'));
  const close = makeElement('button', 'icon-btn', '✕');
  close.type = 'button';
  head.appendChild(close);
  card.appendChild(head);
  const body = makeElement('div', 'space-viewers-body');
  body.appendChild(makeElement('p', 'settings-hint', 'Загрузка…'));
  card.appendChild(body);
  overlay.appendChild(card);
  document.body.appendChild(overlay);
  const dismiss = () => overlay.remove();
  close.addEventListener('click', dismiss);
  overlay.addEventListener('click', (event) => { if (event.target === overlay) dismiss(); });
  try {
    const viewers = await state.hub.invoke('GetSpaceMessageViewers', spaceId, msg.id);
    const names = Array.isArray(viewers) ? viewers.filter(Boolean) : [];
    body.textContent = '';
    card.querySelector('h2').textContent = names.length > 0 ? `Просмотрели (${names.length})` : 'Просмотров пока нет';
    const preview = makeElement('div', 'space-viewers-preview', formatSpaceMessageText(msg).slice(0, 180));
    body.appendChild(preview);
    if (names.length === 0) {
      body.appendChild(makeElement('div', 'space-comments-empty', 'Пока никто не просмотрел.'));
    } else {
      for (const name of names) {
        const row = makeElement('div', 'space-viewers-item');
        row.appendChild(makeAvatar(name, null));
        row.appendChild(makeElement('span', null, '@' + String(name).replace(/^@/, '')));
        body.appendChild(row);
      }
    }
  } catch {
    body.textContent = '';
    body.appendChild(makeElement('p', 'settings-hint error', 'Не удалось получить список просмотревших.'));
  }
}

async function recordSpaceViews(spaceId) {
  if (!spaceId || !state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  const space = state.spaces.get(spaceId);
  if (!space || space.type !== 'channel') return;
  const ids = (state.spaceMessages.get(spaceId) || [])
    .filter((msg) => msg && !msg.commentToMessageId && !msg.decryptError && msg.id)
    .map((msg) => msg.id)
    .slice(-200);
  if (ids.length === 0) return;
  let counts = null;
  try {
    counts = await state.hub.invoke('RecordSpaceMessageViewsWithCounts', spaceId, ids);
  } catch {
    try { await state.hub.invoke('RecordSpaceMessageViews', spaceId, ids); } catch { /* ignore */ }
    return;
  }
  if (!counts || typeof counts !== 'object') return;
  let changed = false;
  const list = state.spaceMessages.get(spaceId) || [];
  for (const msg of list) {
    if (!msg || msg.commentToMessageId) continue;
    if (!Object.prototype.hasOwnProperty.call(counts, msg.id)) continue;
    const next = Number(counts[msg.id]) || 0;
    if ((Number(msg.viewCount) || 0) !== next) {
      msg.viewCount = next;
      changed = true;
    }
  }
  if (changed && state.activeSpaceId === spaceId) renderMessages();
}

function spaceProp(object, ...names) {
  for (const name of names) {
    if (object && object[name] !== undefined && object[name] !== null) return object[name];
  }
  return undefined;
}

function encodeSpacePayload(payload) {
  const out = { Kind: payload.kind || 'text', Text: payload.text || '' };
  if (payload.media) {
    out.Media = {
      Id: payload.media.id,
      FileName: payload.media.fileName || 'Файл',
      ContentType: payload.media.contentType || 'application/octet-stream',
      Size: Number(payload.media.size) || 0,
      Key: payload.media.key,
      Nonce: payload.media.nonce,
      Tag: payload.media.tag,
      DurationMs: Number(payload.media.durationMs) || 0,
    };
  }
  if (payload.poll) {
    const poll = payload.poll;
    out.Poll = {
      Id: poll.id || poll.Id || '',
      Question: poll.question || poll.Question || '',
      Options: Array.isArray(poll.options) ? poll.options.slice() : (Array.isArray(poll.Options) ? poll.Options.slice() : []),
      IsQuiz: !!(poll.isQuiz ?? poll.IsQuiz),
      AllowMultiple: !!(poll.allowMultiple ?? poll.AllowMultiple),
      CorrectOptionIndexes: Array.isArray(poll.correctIndexes)
        ? poll.correctIndexes.slice()
        : (Array.isArray(poll.CorrectOptionIndexes) ? poll.CorrectOptionIndexes.slice() : []),
      RevealAfterVote: (poll.revealAfterVote ?? poll.RevealAfterVote) !== false,
    };
  }
  if (payload.replyToMessageId) out.ReplyToMessageId = String(payload.replyToMessageId);
  if (payload.replyToText) out.ReplyToText = String(payload.replyToText);
  if (payload.replyToSender) out.ReplyToSender = String(payload.replyToSender);
  if (payload.commentToMessageId) out.CommentToMessageId = String(payload.commentToMessageId);
  if (payload.silent) out.Silent = true;
  if (Array.isArray(payload.mentions) && payload.mentions.length > 0) {
    out.Mentions = payload.mentions.map((value) => String(value));
  }
  if (payload.pollVote) {
    const indexes = normalizePollIndexes(payload.pollVote.indexes || []);
    out.PollVote = {
      PollId: payload.pollVote.pollId || '',
      OptionIndex: indexes.length > 0 ? indexes[0] : -1,
      OptionIndexes: indexes,
    };
  }
  return '\u0001sp1:' + JSON.stringify(out);
}

function decodeSpacePayload(plaintext) {
  let raw = String(plaintext || '');
  if (raw.startsWith('\u0001sp1:')) raw = raw.slice(5);
  try {
    const obj = JSON.parse(raw);
    if (obj && typeof obj === 'object') {
      const mediaRaw = spaceProp(obj, 'Media', 'media');
      let media = null;
      if (mediaRaw && typeof mediaRaw === 'object') {
        media = {
          id: String(spaceProp(mediaRaw, 'Id', 'id') || ''),
          fileName: String(spaceProp(mediaRaw, 'FileName', 'fileName') || 'Файл'),
          contentType: String(spaceProp(mediaRaw, 'ContentType', 'contentType') || 'application/octet-stream'),
          size: Number(spaceProp(mediaRaw, 'Size', 'size')) || 0,
          key: String(spaceProp(mediaRaw, 'Key', 'key') || ''),
          nonce: String(spaceProp(mediaRaw, 'Nonce', 'nonce') || ''),
          tag: String(spaceProp(mediaRaw, 'Tag', 'tag') || ''),
          durationMs: Number(spaceProp(mediaRaw, 'DurationMs', 'durationMs')) || 0,
        };
      }
      const kind = String(spaceProp(obj, 'Kind', 'kind') || 'text');
      const text = String(spaceProp(obj, 'Text', 'text') || '');
      const rawPoll = spaceProp(obj, 'Poll', 'poll');
      const rawPollVote = spaceProp(obj, 'PollVote', 'pollVote');
      const poll = rawPoll
        ? parsePollData(rawPoll)
        : (kind === 'poll' && text ? parsePollData(text) : null);
      const pollVote = rawPollVote
        ? parsePollVote(rawPollVote)
        : (kind === 'pollvote' && text ? parsePollVote(text) : null);
      const mentionsRaw = spaceProp(obj, 'Mentions', 'mentions');
      return {
        kind,
        text,
        replyToMessageId: spaceProp(obj, 'ReplyToMessageId', 'replyToMessageId') || null,
        replyToText: spaceProp(obj, 'ReplyToText', 'replyToText') || null,
        replyToSender: spaceProp(obj, 'ReplyToSender', 'replyToSender') || null,
        commentToMessageId: spaceProp(obj, 'CommentToMessageId', 'commentToMessageId') || null,
        silent: !!(spaceProp(obj, 'Silent', 'silent')),
        mentions: Array.isArray(mentionsRaw) ? mentionsRaw.map((value) => String(value)) : [],
        media,
        poll,
        pollVote,
      };
    }
  } catch { /* старый текстовый формат */ }
  return { kind: 'text', text: raw, replyToMessageId: null, replyToText: null, replyToSender: null, commentToMessageId: null, silent: false, mentions: [], media: null, poll: null, pollVote: null };
}

function formatSpaceMessageText(msg) {
  if (msg.commentToMessageId) return '💬 ' + (msg.text || 'Комментарий');
  if (msg.kind === 'pollvote') return 'Голос в опросе';
  if (msg.kind === 'poll' && msg.poll) {
    return (msg.poll.isQuiz ? '🧠 Викторина: ' : '📊 Опрос: ') + msg.poll.question;
  }
  if (msg.media && msg.media.id) {
    const kind = msg.kind || 'file';
    let text = kind === 'image' ? '📷 Фото'
      : kind === 'voice' ? '🎤 Голосовое сообщение'
      : kind === 'video' ? '🎬 Видео'
      : '📎 ' + (msg.media.fileName || 'Файл');
    if (msg.text) text += '\n' + msg.text;
    return text;
  }
  return msg.text || '';
}

function computeSpacePollTally(spaceId, poll) {
  const votes = new Map();
  const voteMessages = (state.spaceMessages.get(spaceId) || [])
    .filter((message) => !message.decryptError && message.kind === 'pollvote' && message.pollVote)
    .slice()
    .sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
  for (const message of voteMessages) {
    const vote = message.pollVote;
    if (keyOf(vote.pollId) !== keyOf(poll.id)) continue;
    const voterKey = keyOf(message.senderUsername || message.senderId || '?');
    const indexes = normalizePollIndexes(vote.indexes, poll.options.length);
    if (indexes.length === 0) votes.delete(voterKey);
    else votes.set(voterKey, indexes);
  }
  const counts = new Array(poll.options.length).fill(0);
  let voterCount = 0;
  for (const indexes of votes.values()) {
    if (indexes.length === 0) continue;
    voterCount += 1;
    for (const index of indexes) {
      if (index >= 0 && index < counts.length) counts[index] += 1;
    }
  }
  const percents = counts.map((count) => voterCount > 0 ? Math.round(count * 1000 / voterCount) / 10 : 0);
  const mySelection = votes.get(keyOf(state.user.username)) || [];
  return { votes, counts, percents, voterCount, mySelection, hasVoted: mySelection.length > 0 };
}

async function sendSpacePoll(spaceId, pollData) {
  const space = state.spaces.get(spaceId);
  if (!space || !space.canPost) throw new Error('В этом пространстве нельзя создавать опросы.');
  if (isActiveSpaceTopicClosed()) throw new Error('Тема закрыта — создать опрос нельзя.');
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    throw new Error('Нет подключения к серверу сообщений.');
  }
  if (state.busy) throw new Error('Дождитесь завершения текущей отправки.');
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  if ($('pollBtn')) $('pollBtn').disabled = true;
  try {
    const key = await ensureSpaceKey(spaceId);
    if (!key) throw new Error('Нет ключа шифрования пространства.');
    const messageId = SC.newGuid();
    const cipher = await SC.encryptSpaceMessage(
      key,
      spaceId,
      messageId,
      state.user.id,
      encodeSpacePayload({ kind: 'poll', text: '', poll: pollData }),
      state.identity);
    const sent = await state.hub.invoke('SendSpaceMessage', {
      spaceId,
      topicId: state.activeTopicId || null,
      cipher,
    });
    if (!sent) throw new Error('Сервер отклонил опрос.');
    await enqueueSpaceMessage(sent);
  } finally {
    state.busy = false;
    resetComposerActionButtons();
  }
}

async function sendSpacePollVote(spaceId, pollMessage, poll, indexes) {
  const space = state.spaces.get(spaceId);
  if (!space || !poll || state.busy) return;
  const normalized = normalizePollIndexes(indexes, poll.options.length);
  if (normalized.length === 0) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  try {
    const key = await ensureSpaceKey(spaceId);
    if (!key) throw new Error('Нет ключа шифрования пространства.');
    const messageId = SC.newGuid();
    const cipher = await SC.encryptSpaceMessage(
      key,
      spaceId,
      messageId,
      state.user.id,
      encodeSpacePayload({
        kind: 'pollvote',
        text: '',
        pollVote: { pollId: poll.id, indexes: normalized },
      }),
      state.identity);
    const sent = await state.hub.invoke('SendSpaceMessage', {
      spaceId,
      topicId: state.activeTopicId || null,
      cipher,
    });
    if (!sent) throw new Error('Сервер отклонил голос.');
    await enqueueSpaceMessage(sent);
    if (pollMessage) state.pollPicks.delete(pollMessage.id);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить голос.', 'error');
  } finally {
    state.busy = false;
    resetComposerActionButtons();
  }
}

async function decodeSpaceMessage(dto, key) {
  const base = {
    id: String(dto.id || ''),
    spaceId: String(dto.spaceId || ''),
    topicId: dto.topicId || null,
    senderId: String(dto.senderId || ''),
    senderUsername: String(dto.senderUsername || ''),
    sentAt: Number(dto.sentAtUnixMs) || 0,
    editedAt: Number(dto.editedAtUnixMs) || 0,
    isPinned: !!dto.isPinned,
    viewCount: Number(dto.viewCount) || 0,
    reactions: normalizeReactions(dto.reactions || []),
    isMine: !!state.user && dto.senderId === state.user.id,
  };
  base.outgoing = base.isMine;
  try {
    const cipher = {
      nonce: dto.nonce, tag: dto.tag, ciphertext: dto.ciphertext, signature: dto.signature,
    };
    let signingKey = dto.signingPublicKey || '';
    if (!signingKey && dto.senderUsername) {
      try {
        const profile = await ensureProfile(dto.senderUsername);
        if (profile && profile.id === dto.senderId) signingKey = profile.signingPublicKey || '';
      } catch { /* ignore */ }
    }
    if (!signingKey) throw new Error('Нет ключа подписи.');
    const valid = await SC.verifySpaceMessage(dto.spaceId, dto.id, dto.senderId, cipher, signingKey);
    if (!valid) throw new Error('Подпись недействительна.');
    const plaintext = await SC.decryptSpaceMessage(key, dto.spaceId, dto.id, dto.senderId, cipher);
    const payload = decodeSpacePayload(plaintext);
    return Object.assign(base, {
      kind: payload.kind || 'text',
      text: payload.text || '',
      replyToMessageId: payload.replyToMessageId || null,
      replyToText: payload.replyToText || null,
      replyToSender: payload.replyToSender || null,
      commentToMessageId: payload.commentToMessageId || null,
      silent: !!payload.silent,
      mentions: payload.mentions || [],
      media: payload.media || null,
      poll: payload.poll || null,
      pollVote: payload.pollVote || null,
      decryptError: false,
    });
  } catch {
    return Object.assign(base, { kind: 'text', text: '', replyToMessageId: null, replyToText: null, replyToSender: null, commentToMessageId: null, silent: false, mentions: [], media: null, poll: null, pollVote: null, decryptError: true });
  }
}

function isActiveSpaceTopicClosed() {
  if (!state.activeSpaceId || !state.activeTopicId) return false;
  const topic = getSpaceTopics(state.activeSpaceId).find((item) => item.id === state.activeTopicId);
  return !!(topic && topic.isClosed);
}

function renderSpaceToolbar() {
  const toolbar = $('spaceToolbar');
  const space = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
  if (!toolbar) return;
  if (!space) {
    toolbar.hidden = true;
    if ($('spaceTopicsBtn')) $('spaceTopicsBtn').hidden = true;
    if ($('spaceManageBtn')) $('spaceManageBtn').hidden = true;
    if ($('spaceScheduleBtn')) $('spaceScheduleBtn').hidden = true;
    if ($('spaceMentionsBtn')) $('spaceMentionsBtn').hidden = true;
    return;
  }
  toolbar.hidden = false;
  const topicsSupported = spaceSupportsTopics(space);
  const topicsCount = getSpaceTopics(space.id).length || Number(space.topicCount) || 0;
  const topicsBtn = $('spaceTopicsToggle');
  topicsBtn.hidden = !topicsSupported;
  topicsBtn.textContent = '🧵 Темы' + (topicsCount > 0 ? ' · ' + topicsCount : '');
  const headerTopics = $('spaceTopicsBtn');
  headerTopics.hidden = !topicsSupported;
  headerTopics.textContent = state.spaceTopicsOpen ? '🧵' : '🧵';
  headerTopics.classList.toggle('active', state.spaceTopicsOpen);
  $('spaceManageBtn').hidden = false;
  const mentionCount = getSpaceMentionMessages(space.id).length;
  const mentionsBtn = $('spaceMentionsBtn');
  if (mentionsBtn) {
    mentionsBtn.hidden = mentionCount === 0;
    mentionsBtn.textContent = '🔔 Упоминания · ' + mentionCount;
  }
  const pinnedCount = getSpacePinnedMessages(space.id).length;
  const pinnedBtn = $('spacePinnedBtn');
  pinnedBtn.hidden = pinnedCount === 0;
  pinnedBtn.textContent = '📌 Закреплённые' + (pinnedCount > 0 ? ' · ' + pinnedCount : '');
  const scheduledCount = getScheduledSpacePostsFor(space.id).length;
  const scheduledBtn = $('spaceScheduledBtn');
  scheduledBtn.hidden = scheduledCount === 0 && !space.canPost;
  scheduledBtn.textContent = '⏰ Отложенные' + (scheduledCount > 0 ? ' · ' + scheduledCount : '');
  $('spaceSettingsBtn').hidden = !isSpaceAdmin(space);
  callUpdateHeaderButtons();
  const composerSchedule = $('spaceScheduleBtn');
  if (composerSchedule) composerSchedule.hidden = false;
}

function updateSpaceComposerState() {
  if (!state.activeSpaceId) return;
  const space = state.spaces.get(state.activeSpaceId);
  if (!space) return;
  const topicClosed = isActiveSpaceTopicClosed();
  const canPost = !!space.canPost && !topicClosed;
  const editing = !!state.spaceEditing;
  const input = $('messageInput');
  if (!editing) {
    input.disabled = !canPost;
    input.placeholder = !space.canPost
      ? (topicClosed ? 'Тема закрыта' : 'Только чтение')
      : (topicClosed ? 'Тема закрыта — новые сообщения недоступны' : 'Сообщение в пространство…');
  } else {
    input.disabled = false;
    input.placeholder = 'Изменение сообщения…';
  }
  $('sendBtn').disabled = editing ? state.busy : (!canPost || state.busy);
  $('attachBtn').disabled = editing || !canPost || state.busy;
  $('voiceBtn').disabled = editing || !canPost || state.busy;
  if ($('pollBtn')) $('pollBtn').disabled = editing || !canPost || state.busy;
  if ($('spaceScheduleBtn')) $('spaceScheduleBtn').disabled = editing || !canPost || state.busy;
  if ($('videoCircleBtn')) {
    $('videoCircleBtn').hidden = false;
    $('videoCircleBtn').disabled = editing || !canPost || state.busy;
  }
  if ($('viewOnceBtn')) { $('viewOnceBtn').hidden = true; $('viewOnceBtn').disabled = true; }
  if ($('scheduleMsgBtn')) { $('scheduleMsgBtn').hidden = true; $('scheduleMsgBtn').disabled = true; }
  if ($('multiSelectBtn')) $('multiSelectBtn').disabled = true;
  callUpdateControls(null);
  renderSpaceToolbar();
}

function fillSpaceHeader(space) {
  if (!space) return;
  const avatar = $('chatAvatar');
  avatar.className = 'avatar space-avatar';
  fillSpaceAvatar(avatar, space);
  $('chatName').textContent = space.name;
  const typeLabel = SPACE_TYPE_LABELS[space.type] || 'Пространство';
  const parts = [typeLabel, space.memberCount + ' участн.'];
  if (space.ownerUsername) parts.push('@' + space.ownerUsername);
  if (state.activeSpaceId === space.id && state.activeTopicId) {
    const topic = getSpaceTopics(space.id).find((item) => item.id === state.activeTopicId);
    if (topic) parts.push('тема: ' + topic.title);
  }
  if (space.description) parts.push(space.description.slice(0, 80));
  $('chatSub').textContent = parts.join(' · ');
  if (state.activeSpaceId === space.id) {
    updateSpaceComposerState();
  }
}

async function openSpace(spaceId) {
  let space = state.spaces.get(spaceId);
  if (!space) return;
  if (!isSpaceMember(space)) {
    await joinSpace(spaceId);
    return;
  }
  closeDossierPanel();
  if ($('chatDossierBtn')) $('chatDossierBtn').hidden = true;
  $('chatAvatar').classList.remove('clickable');
  $('chatName').classList.remove('clickable');
  if (state.recorder) cancelVoiceRecording();
  if (state.activeKey && state.activeKey !== null && !state.editing) {
    const value = $('messageInput').value;
    if (value.trim()) state.drafts[state.activeKey] = value.slice(0, 4096);
    else delete state.drafts[state.activeKey];
  }
  state.activeKey = null;
  state.activeSpaceId = spaceId;
  state.activeTopicId = null;
  state.spaceEditing = null;
  state.spaceReply = null;
  state.spaceTopicsOpen = space.type === 'forum';
  state.spaceUnread.set(spaceId, 0);
  closeChatSearch(true);
  closeEmojiPanel();
  closeScheduleMessageOverlay();
  resetViewOnce();
  cancelCircleRecording(true);
  clearSelectionState();
  cancelReply();
  cancelEdit(true);
  state.focusMessageId = null;
  state.focusSpaceMessageId = null;
  state.spaceMentionJumpIndex = 0;
  $('emptyState').hidden = true;
  $('chatView').hidden = false;
  $('typingIndicator').hidden = true;
  fillSpaceHeader(space);
  $('e2eePill').textContent = '🔒 E2EE';
  $('messageInput').value = '';
  autoResizeInput();
  document.body.classList.add('chat-open');
  renderSpaces();
  renderConversations();
  renderMessages();
  renderScheduledPrivateBar();
  updateDocumentBadge();
  if (spaceSupportsTopics(space)) {
    await ensureSpaceTopics(spaceId, true);
    if (space.type === 'forum') state.spaceTopicsOpen = true;
  }
  await ensureSpaceMembers(spaceId).catch(() => []);
  renderSpaceToolbar();
  renderSpaceTopicsPanel();
  fillSpaceHeader(state.spaces.get(spaceId) || space);
  updateSpaceComposerState();
  await loadSpaceMessages(spaceId, null);
  if (space.myRole === 'owner' || space.myRole === 'admin') distributeSpaceKeys(spaceId).catch(() => {});
  setTimeout(() => {
    const active = state.spaces.get(spaceId);
    if (state.activeSpaceId === spaceId && active && active.canPost && !isActiveSpaceTopicClosed()) {
      try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
    }
  }, 50);
}

async function joinSpace(spaceId) {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  try {
    const ok = await state.hub.invoke('JoinSpace', spaceId);
    if (!ok) throw new Error('Не удалось вступить в пространство.');
    await loadSpaces();
    const space = state.spaces.get(spaceId);
    if (space) {
      if (!space.myRole) upsertSpace(Object.assign({}, space, { myRole: 'member', canPost: space.type === 'group' }));
      showToast('Вы вступили в пространство', 'ok', 1600);
      await openSpace(spaceId);
    }
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось вступить в пространство.', 'error');
  }
}

async function requestJoinSpace(spaceId) {
  const space = state.spaces.get(spaceId);
  if (!space) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  const message = await askTextDialog('Заявка на вступление', {
    hint: `Пространство «${space.name}» приватное. Напишите короткое сообщение администратору (необязательно).`,
    placeholder: 'Почему вы хотите вступить?',
    multiline: true,
    allowEmpty: true,
    maxLength: 200,
    confirmText: 'Отправить заявку',
  });
  if (message === null) return;
  try {
    const ok = await state.hub.invoke('RequestToJoinSpace', spaceId, message || '');
    if (!ok) throw new Error('Не удалось отправить заявку.');
    showToast('Заявка отправлена. Когда её примут, пространство появится в списке.', 'ok', 3000);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить заявку.', 'error');
  }
}

async function loadSpaceMessages(spaceId, topicId = null) {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return;
  const seq = (state.spaceLoadSeq.get(spaceId) || 0) + 1;
  state.spaceLoadSeq.set(spaceId, seq);
  state.spaceMessagesLoading.add(spaceId);
  if (state.activeSpaceId === spaceId) renderMessages();
  try {
    const key = await ensureSpaceKey(spaceId);
    if (!key || state.spaceLoadSeq.get(spaceId) !== seq) return;
    const dtos = await state.hub.invoke('GetSpaceMessages', spaceId, topicId || null);
    if (state.spaceLoadSeq.get(spaceId) !== seq) return;
    const list = Array.isArray(dtos) ? dtos : [];
    const decoded = [];
    for (const dto of list) {
      const message = await decodeSpaceMessage(dto, key);
      if (message && message.id) decoded.push(message);
    }
    if (state.spaceLoadSeq.get(spaceId) !== seq) return;
    decoded.sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
    state.spaceMessages.set(spaceId, decoded);
    const space = state.spaces.get(spaceId);
    if (space && decoded.length > 0) {
      const last = decoded[decoded.length - 1];
      if (last.sentAt >= (space.lastMessageAtUnixMs || 0)) {
        space.lastMessageAtUnixMs = last.sentAt || space.lastMessageAtUnixMs;
        space.lastMessageText = formatSpaceMessageText(last).slice(0, 160);
        renderSpaces();
      }
    }
  } catch {
    if (state.activeSpaceId === spaceId && state.spaceLoadSeq.get(spaceId) === seq) {
      showToast('Не удалось загрузить сообщения пространства.', 'error');
    }
  } finally {
    if (state.spaceLoadSeq.get(spaceId) === seq) {
      state.spaceMessagesLoading.delete(spaceId);
      if (state.activeSpaceId === spaceId) {
        renderMessages();
        if (state.activeSpaceId === spaceId) renderSpaceToolbar();
        recordSpaceViews(spaceId).catch(() => {});
      }
    }
  }
}

async function enqueueSpaceMessage(dto, isUpdate = false) {
  if (!dto || !dto.spaceId || !dto.id || !state.user) return;
  const spaceId = String(dto.spaceId);
  const key = await ensureSpaceKey(spaceId);
  if (!key) return;
  const message = await decodeSpaceMessage(dto, key);
  if (!message || !message.id) return;
  const messageTopic = message.topicId || null;
  const activeSameSpace = state.activeSpaceId === spaceId;
  const matchesActiveTopic = activeSameSpace && (state.activeTopicId || null) === messageTopic;
  const activeOtherTopic = activeSameSpace && !matchesActiveTopic;
  const space = state.spaces.get(spaceId);
  if (space && message.kind !== 'pollvote' && message.sentAt >= (space.lastMessageAtUnixMs || 0)) {
    space.lastMessageAtUnixMs = message.sentAt;
    space.lastMessageText = formatSpaceMessageText(message).slice(0, 160);
  }
  if (message.topicId && message.kind !== 'pollvote') {
    const topics = getSpaceTopics(spaceId).slice();
    const topic = topics.find((item) => item.id === message.topicId);
    if (topic) {
      if (isUpdate === false) topic.messageCount = (Number(topic.messageCount) || 0) + 1;
      if (message.sentAt >= (topic.lastMessageAtUnixMs || 0)) topic.lastMessageAtUnixMs = message.sentAt;
      state.spaceTopics.set(spaceId, topics);
    }
  }
  let isNew = false;
  if (!activeOtherTopic || isUpdate) {
    const list = (state.spaceMessages.get(spaceId) || []).slice();
    const index = list.findIndex((item) => item.id === message.id);
    if (index >= 0) {
      list[index] = Object.assign({}, list[index], message);
    } else {
      isNew = true;
      list.push(message);
      list.sort((a, b) => (a.sentAt - b.sentAt) || String(a.id).localeCompare(String(b.id)));
    }
    state.spaceMessages.set(spaceId, list);
  } else {
    isNew = true;
  }
  if (matchesActiveTopic) {
    state.spaceUnread.set(spaceId, 0);
    renderMessages();
    renderSpaceTopicsPanel();
    renderSpaceCommentsIfOpen(spaceId);
  } else {
    if (isNew && !message.isMine && message.kind !== 'pollvote') {
      state.spaceUnread.set(spaceId, (state.spaceUnread.get(spaceId) || 0) + 1);
      if (state.settings.notify) {
        const mentionInfo = spaceMessageMentionInfo(message, spaceId);
        let prefix = '';
        if (mentionInfo.me) prefix = '🔔 Вас упомянули: ';
        else if (mentionInfo.all) prefix = '📣 @all: ';
        else if (mentionInfo.replyMe) prefix = '↩ Ответ вам: ';
        if (message.commentToMessageId) prefix = '💬 ' + (prefix || 'Комментарий: ');
        if (state.settings.sound) playNotificationSound();
        if (!document.hidden && 'Notification' in window && Notification.permission === 'granted') {
          try {
            const notification = new Notification(space ? space.name : 'Пространство', {
              body: state.settings.hideNotificationPreview
                ? (prefix ? prefix.trim() : 'Новое сообщение')
                : prefix + (message.senderUsername ? '@' + message.senderUsername + ': ' : '') + formatSpaceMessageText(message).slice(0, 160),
              tag: 'scweb-space-' + message.id,
              icon: '/app/icons/icon-192.png',
              silent: true,
            });
            notification.onclick = () => {
              try { window.focus(); } catch { /* ignore */ }
              notification.close();
              openSpace(spaceId).catch(() => {});
            };
          } catch { /* ignore */ }
        }
      }
    }
    if (activeOtherTopic) {
      // Обновляем только счётчики и список; лента другой темы не меняется.
      renderSpaces();
      updateDocumentBadge();
      return;
    }
  }
  if (isUpdate && matchesActiveTopic && !isNew) renderMessages();
  renderSpaces();
  updateDocumentBadge();
  if (activeSameSpace) {
    renderSpaceToolbar();
    renderSpaceCommentsIfOpen(spaceId);
  }
}

function handleSpaceMessageDeleted(spaceId, messageId) {
  if (!spaceId || !messageId) return;
  const list = state.spaceMessages.get(spaceId);
  if (!list) return;
  const next = list.filter((item) => item.id !== messageId);
  if (next.length === list.length) return;
  state.spaceMessages.set(spaceId, next);
  if (state.activeSpaceId === spaceId) {
    renderMessages();
    renderSpaceToolbar();
    renderSpaceCommentsIfOpen(spaceId);
  }
}

function renderSpaceMediaInto(container, msg) {
  const media = msg.media;
  const wrap = makeElement('div', 'msg-media');
  const loading = state.mediaLoading.has(media.id);
  const url = state.mediaUrls.get(media.id);
  const contentType = String(media.contentType || '');
  const isImage = msg.kind === 'image' || contentType.startsWith('image/');
  const isAudio = msg.kind === 'voice' || contentType.startsWith('audio/');
  const isVideoCircle = msg.kind === 'videocircle';
  const isVideo = contentType.startsWith('video/') || isVideoCircle;
  if (isVideoCircle) {
    const circleWrap = makeElement('div', 'media-circle-wrap');
    if (url) {
      const video = makeElement('video', 'circle-video');
      video.src = safeMediaUrl(url);
      video.controls = true;
      video.playsInline = true;
      video.preload = 'metadata';
      video.addEventListener('click', (event) => event.stopPropagation());
      circleWrap.appendChild(video);
      circleWrap.appendChild(makeElement('span', 'circle-video-label', 'Видеокружок'));
    } else if (loading) {
      circleWrap.appendChild(makeElement('div', 'circle-video-placeholder', 'Загрузка…'));
    } else {
      const placeholder = makeElement('button', 'circle-video-placeholder');
      placeholder.type = 'button';
      placeholder.appendChild(makeElement('span', 'circle-play-icon', '▶'));
      placeholder.appendChild(makeElement('span', null, 'Видеокружок'));
      placeholder.addEventListener('click', (event) => {
        event.stopPropagation();
        ensureMediaLoaded(msg).catch(() => {});
      });
      circleWrap.appendChild(placeholder);
    }
    wrap.appendChild(circleWrap);
    container.appendChild(wrap);
    return;
  }
  if (isImage && url) {
    const link = document.createElement('a');
    link.href = safeMediaUrl(url); link.target = '_blank'; link.rel = 'noopener';
    const img = document.createElement('img');
    img.className = 'media-thumb';
    img.alt = media.fileName || 'Фото';
    img.src = safeMediaUrl(url);
    link.appendChild(img);
    wrap.appendChild(link);
    const actions = makeElement('div', 'media-actions');
    const dl = makeElement('button', 'media-btn', 'Скачать');
    dl.type = 'button';
    dl.addEventListener('click', () => ensureMediaLoaded(msg, true));
    actions.appendChild(dl);
    wrap.appendChild(actions);
    container.appendChild(wrap);
    return;
  }
  const box = makeElement('div', 'media-box');
  const icon = makeElement('div', 'media-icon', isImage ? '🖼' : isAudio ? '🎵' : isVideo ? '🎬' : '📎');
  const meta = makeElement('div', 'media-meta');
  meta.appendChild(makeElement('div', 'media-name', media.fileName || 'Файл'));
  meta.appendChild(makeElement('div', 'media-sub', [formatBytes(media.size), contentType.split('/')[0]].filter(Boolean).join(' · ')));
  box.appendChild(icon);
  box.appendChild(meta);
  wrap.appendChild(box);
  const actions = makeElement('div', 'media-actions');
  if (isImage) {
    const open = makeElement('button', 'media-btn', loading ? 'Загрузка…' : 'Открыть фото');
    open.type = 'button';
    open.disabled = loading;
    open.addEventListener('click', () => ensureMediaLoaded(msg));
    actions.appendChild(open);
  } else if (isAudio || isVideo) {
    const activeMini = !isVideo && state.mini && state.mini.mediaId === media.id;
    const activeVideo = isVideo && state.video && state.video.mediaId === media.id;
    const playing = isVideo
      ? !!(activeVideo && state.videoElement && !state.videoElement.paused && !state.videoElement.ended)
      : !!(activeMini && state.miniElement && !state.miniElement.paused && !state.miniElement.ended);
    const play = makeElement('button', 'media-btn', playing ? 'Пауза' : loading ? 'Загрузка…' : isVideo ? 'Смотреть' : 'Прослушать');
    play.type = 'button';
    play.disabled = loading;
    play.addEventListener('click', () => {
      const spaceConv = { key: 'space:' + msg.spaceId, profile: null };
      if (isVideo) {
        if (state.video && state.video.mediaId === media.id) toggleVideoPlayback();
        else openVideoPlayer(spaceConv, msg).catch(() => {});
      } else {
        if (state.mini && state.mini.mediaId === media.id) toggleMiniPlayback();
        else openMiniPlayer(spaceConv, msg).catch(() => {});
      }
    });
    actions.appendChild(play);
  }
  if (url) {
    const dl = makeElement('button', 'media-btn', 'Скачать');
    dl.type = 'button';
    dl.addEventListener('click', () => ensureMediaLoaded(msg, true));
    actions.appendChild(dl);
  } else if (!isImage) {
    const dl = makeElement('button', 'media-btn', loading ? 'Загрузка…' : 'Скачать');
    dl.type = 'button';
    dl.disabled = loading;
    dl.addEventListener('click', () => ensureMediaLoaded(msg, true));
    actions.appendChild(dl);
  }
  wrap.appendChild(actions);
  container.appendChild(wrap);
}

function renderSpaceMessages() {
  const container = $('messages');
  const space = state.spaces.get(state.activeSpaceId);
  container.textContent = '';
  if (!space) return;
  if (!state.spaceKeys.has(space.id)) {
    const loading = state.spaceMessagesLoading.has(space.id);
    const empty = makeElement('div', 'messages-empty');
    empty.appendChild(makeElement('div', 'empty-mark', '🔐'));
    empty.appendChild(makeElement('p', null, loading
      ? 'Получение ключа шифрования пространства…'
      : 'Ключ шифрования пространства ещё не получен. Его выдаёт любой участник, находящийся онлайн.'));
    const retry = makeElement('button', 'ghost-btn', 'Запросить ключ');
    retry.type = 'button';
    retry.addEventListener('click', async () => {
      try { await state.hub.invoke('RequestSpaceKey', space.id); } catch { /* ignore */ }
      await loadSpaceMessages(space.id, state.activeTopicId || null);
    });
    empty.appendChild(retry);
    container.appendChild(empty);
    return;
  }
  const list = (state.spaceMessages.get(space.id) || []).filter((item) =>
    item.kind !== 'pollvote' && !item.commentToMessageId &&
    (item.topicId || null) === (state.activeTopicId || null));
  const commentCounts = getSpaceCommentCounts(space.id);
  if (state.spaceMessagesLoading.has(space.id) && list.length === 0) {
    container.appendChild(makeElement('div', 'messages-empty', 'Загрузка сообщений пространства…'));
    return;
  }
  const pinned = getSpacePinnedMessages(space.id).filter((item) =>
    (item.topicId || null) === (state.activeTopicId || null));
  if (pinned.length > 0) {
    const banner = makeElement('button', 'space-pinned-banner',
      '📌 Закреплено: ' + pinned.length + ' — открыть список');
    banner.type = 'button';
    banner.addEventListener('click', openSpacePinnedOverlay);
    container.appendChild(banner);
  }
  if (isActiveSpaceTopicClosed()) {
    container.appendChild(makeElement('div', 'blocked-banner',
      '🔒 Тема закрыта — новые сообщения недоступны, история и реакции сохранены.'));
  }
  if (list.length === 0) {
    const emptyText = state.activeTopicId
      ? 'В этой теме пока нет сообщений.'
      : 'Сообщений пока нет. Напишите первое сообщение — оно будет зашифровано общим ключом пространства.';
    container.appendChild(makeElement('div', 'messages-empty', emptyText));
    return;
  }
  let currentDay = null;
  const focusId = state.focusSpaceMessageId;
  for (const msg of list) {
    const day = formatDay(msg.sentAt);
    if (day !== currentDay) {
      currentDay = day;
      container.appendChild(makeElement('div', 'day-sep', day));
    }
    const mentionInfo = spaceMessageMentionInfo(msg, space.id);
    const mentionActive = !msg.isMine && (mentionInfo.me || mentionInfo.all || mentionInfo.replyMe);
    const bubble = makeElement('div', 'msg ' + (msg.isMine ? 'out' : 'in') +
      (mentionActive ? ' mention-me' : '') +
      (focusId && msg.id === focusId ? ' search-current' : ''));
    bubble.dataset.messageId = msg.id;
    if (!msg.isMine && msg.senderUsername) {
      bubble.appendChild(makeElement('div', 'space-sender', '@' + msg.senderUsername));
    }
    if (mentionActive) {
      const badgeText = mentionInfo.me ? 'Вас упомянули' : (mentionInfo.all ? 'Упоминание @all' : 'Ответ вам');
      const badgeIcon = mentionInfo.me ? '🔔 ' : (mentionInfo.all ? '📣 ' : '↩ ');
      bubble.appendChild(makeElement('div', 'space-mention-badge' + (mentionInfo.all && !mentionInfo.me ? ' all' : ''),
        badgeIcon + badgeText));
    }
    if (msg.replyToText) {
      const quote = makeElement('div', 'msg-reply');
      quote.textContent = (msg.replyToSender ? msg.replyToSender + ': ' : '') + msg.replyToText;
      bubble.appendChild(quote);
    }
    if (msg.decryptError) {
      bubble.appendChild(makeElement('div', 'msg-text', '🔒 Не удалось проверить подпись или расшифровать сообщение.'));
    } else if (msg.kind === 'poll' && msg.poll) {
      renderPollInto(bubble, null, msg, msg.poll, {
        isCreator: msg.isMine,
        tally: computeSpacePollTally(space.id, msg.poll),
        onVote: (indexes) => { sendSpacePollVote(space.id, msg, msg.poll, indexes).catch(() => {}); },
      });
    } else if (msg.media && msg.media.id) {
      renderSpaceMediaInto(bubble, msg);
      if (msg.text) {
        const caption = makeElement('div', 'msg-caption');
        appendSpaceRichText(caption, msg.text, space.id);
        bubble.appendChild(caption);
      }
    } else {
      const textBox = makeElement('div', 'msg-text');
      appendSpaceRichText(textBox, msg.text || '', space.id);
      bubble.appendChild(textBox);
    }
    const reactions = normalizeReactions(msg.reactions || []);
    if (reactions.length > 0) {
      const groups = new Map();
      for (const reaction of reactions) {
        if (!groups.has(reaction.emoji)) groups.set(reaction.emoji, { count: 0, mine: false });
        const group = groups.get(reaction.emoji);
        group.count += 1;
        if (reaction.userId === state.user.id) group.mine = true;
      }
      const box = makeElement('div', 'msg-reactions');
      for (const [emoji, group] of groups) {
        const chip = makeElement('button', 'msg-reaction-btn' + (group.mine ? ' mine' : ''), `${emoji} ${group.count}`);
        chip.type = 'button';
        chip.title = group.mine ? 'Убрать реакцию' : 'Поставить реакцию';
        chip.addEventListener('click', (event) => {
          event.stopPropagation();
          toggleSpaceReaction(space.id, msg, emoji).catch(() => {});
        });
        box.appendChild(chip);
      }
      bubble.appendChild(box);
    }
    if (space.type === 'channel') {
      const commentsCount = commentCounts.get(msg.id) || 0;
      const commentsButton = makeElement('button', 'space-comments-btn',
        commentsCount > 0 ? '💬 Комментарии: ' + commentsCount : '💬 Комментировать');
      commentsButton.type = 'button';
      commentsButton.addEventListener('click', (event) => {
        event.stopPropagation();
        openSpaceComments(msg).catch(() => {});
      });
      bubble.appendChild(commentsButton);
    }
    const foot = makeElement('div', 'msg-foot');
    const time = makeElement('div', 'msg-time', formatMsgTime(msg.sentAt) +
      (msg.editedAt ? ' · изм.' : '') +
      (space.type !== 'channel' && msg.viewCount > 0 ? ' · 👁 ' + msg.viewCount : '') +
      (msg.isPinned ? ' · 📌' : ''));
    foot.appendChild(time);
    const tools = makeElement('div', 'msg-tools');
    if (space.type === 'channel' && msg.viewCount > 0) {
      const statsButton = makeElement('button', 'space-stats-btn', '👁 ' + msg.viewCount);
      statsButton.type = 'button';
      statsButton.title = 'Посмотреть, кто просмотрел';
      statsButton.setAttribute('aria-label', 'Просмотры: ' + msg.viewCount);
      statsButton.addEventListener('click', (event) => {
        event.stopPropagation();
        openSpaceViewersOverlay(space.id, msg).catch(() => {});
      });
      tools.appendChild(statsButton);
    }
    const addTool = (label, title, handler) => {
      const button = makeElement('button', 'msg-tool-btn', label);
      button.type = 'button';
      button.title = title;
      button.addEventListener('click', (event) => {
        event.stopPropagation();
        handler();
      });
      tools.appendChild(button);
    };
    if (!msg.decryptError) {
      if (space.canPost && !isActiveSpaceTopicClosed()) {
        addTool('↩', 'Ответить', () => startSpaceReply(msg));
      }
      addTool('☺', 'Реакция', () => openSpaceReactionPicker(bubble, space.id, msg));
      if (msg.text && !msg.media) addTool('⧉', 'Копировать', () => copyMessageText(msg));
      if (canEditSpaceMessage(msg) && space.canPost && !isActiveSpaceTopicClosed()) {
        addTool('✎', 'Редактировать', () => startSpaceEdit(msg));
      }
      if (isSpaceAdmin(space)) {
        addTool(msg.isPinned ? '📍' : '📌', msg.isPinned ? 'Открепить' : 'Закрепить', () => {
          pinSpaceMessage(space.id, msg).catch(() => {});
        });
      }
      if (msg.isMine || isSpaceAdmin(space)) {
        addTool('🗑', 'Удалить', () => { deleteSpaceMessage(space.id, msg).catch(() => {}); });
      }
    }
    foot.appendChild(tools);
    bubble.appendChild(foot);
    container.appendChild(bubble);
  }
  requestAnimationFrame(() => {
    if (focusId) {
      const hit = container.querySelector('.msg.search-current');
      if (hit) {
        try { hit.scrollIntoView({ block: 'center', behavior: 'smooth' }); }
        catch { container.scrollTop = Math.max(0, hit.offsetTop - container.clientHeight / 2); }
        state.focusSpaceMessageId = null;
        return;
      }
    }
    container.scrollTop = container.scrollHeight;
  });
  scheduleAutoLoadImages();
}

function startSpaceReply(msg) {
  if (!msg) return;
  if (state.spaceEditing) cancelEdit(true);
  let preview = msg.text || '';
  if (msg.media) preview = msg.text || msg.media.fileName || preview || 'Вложение';
  preview = String(preview).replace(/\s+/g, ' ').trim().slice(0, 240);
  const sender = msg.isMine ? state.user.username : (msg.senderUsername || 'Участник');
  state.spaceReply = { messageId: msg.id, text: preview, sender };
  state.replyTo = null;
  $('replyPreview').textContent = `${sender}: ${preview}`;
  $('replyBar').hidden = false;
  try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
}

function spaceReplyPayloadFields() {
  if (!state.spaceReply) return {};
  return {
    replyToMessageId: state.spaceReply.messageId,
    replyToText: state.spaceReply.text,
    replyToSender: state.spaceReply.sender,
  };
}

function openSpaceReactionPicker(bubble, spaceId, msg) {
  document.querySelectorAll('.reaction-picker').forEach((node) => node.remove());
  const picker = makeElement('div', 'reaction-picker');
  for (const emoji of ['👍', '❤️', '😂', '🔥', '😮', '😢', '🙏', '👏']) {
    const button = makeElement('button', 'reaction-choice', emoji);
    button.type = 'button';
    button.addEventListener('click', (event) => {
      event.stopPropagation();
      picker.remove();
      toggleSpaceReaction(spaceId, msg, emoji).catch(() => {});
    });
    picker.appendChild(button);
  }
  bubble.appendChild(picker);
}

async function toggleSpaceReaction(spaceId, msg, emoji) {
  if (!msg || state.busy) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  const current = normalizeReactions(msg.reactions || []);
  const hasMine = current.some((reaction) => reaction.emoji === emoji && reaction.userId === state.user.id);
  state.busy = true;
  try {
    const updated = await state.hub.invoke('SetSpaceReaction', spaceId, msg.id, emoji, !hasMine);
    if (!updated) {
      // Оптимистично обновляем локально, если сервер не вернул DTO, но событие уже прошло.
      showToast('Не удалось изменить реакцию.', 'error');
      return;
    }
    await enqueueSpaceMessage(updated, true);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось изменить реакцию.', 'error');
  } finally {
    state.busy = false;
    resetComposerActionButtons();
  }
}

function startSpaceEdit(msg) {
  if (!canEditSpaceMessage(msg)) return;
  cancelReply();
  resetViewOnce();
  const captionMode = !!(msg.media && msg.media.id);
  state.spaceEditing = {
    spaceId: state.activeSpaceId,
    messageId: msg.id,
    original: msg.text || '',
    captionMode,
  };
  state.editing = null;
  $('editPreview').textContent = (captionMode ? 'Подпись: ' : '') +
    (state.spaceEditing.original || 'Без подписи').slice(0, 220);
  $('editBar').hidden = false;
  $('messageInput').value = state.spaceEditing.original;
  autoResizeInput();
  updateSpaceComposerState();
  try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
}

async function submitSpaceEdit() {
  const edit = state.spaceEditing;
  if (!edit || edit.spaceId !== state.activeSpaceId) {
    cancelEdit(true);
    return;
  }
  const space = state.spaces.get(edit.spaceId);
  const list = state.spaceMessages.get(edit.spaceId) || [];
  const msg = list.find((item) => item.id === edit.messageId);
  if (!space || !msg) {
    cancelEdit(true);
    return;
  }
  if (!space.canPost || isActiveSpaceTopicClosed()) {
    showToast('Редактирование недоступно: тема закрыта или нет прав писать.', 'error', 2800);
    return;
  }
  const captionMode = !!edit.captionMode || !!(msg.media && msg.media.id);
  const text = $('messageInput').value.trim();
  if (!text && !captionMode) {
    showToast('Текст сообщения не может быть пустым.', 'error', 2200);
    return;
  }
  if (state.busy) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  state.busy = true;
  updateSpaceComposerState();
  try {
    const key = await ensureSpaceKey(edit.spaceId);
    if (!key) throw new Error('Нет ключа шифрования пространства.');
    const members = await ensureSpaceMembers(edit.spaceId).catch(() => state.spaceMembers.get(edit.spaceId) || []);
    const payload = {
      kind: captionMode ? (msg.kind || 'file') : 'text',
      text,
      mentions: parseSpaceMentions(text, members, isSpaceAdmin(space)),
    };
    if (captionMode && msg.media && msg.media.id) {
      payload.media = {
        id: msg.media.id,
        fileName: msg.media.fileName,
        contentType: msg.media.contentType,
        size: msg.media.size,
        key: msg.media.key,
        nonce: msg.media.nonce,
        tag: msg.media.tag,
        durationMs: msg.media.durationMs || 0,
      };
    }
    if (msg.replyToText) {
      payload.replyToMessageId = msg.replyToMessageId || '';
      payload.replyToText = msg.replyToText;
      payload.replyToSender = msg.replyToSender || '';
    }
    const cipher = await SC.encryptSpaceMessage(
      key, edit.spaceId, msg.id, state.user.id, encodeSpacePayload(payload), state.identity);
    const updated = await state.hub.invoke('EditSpaceMessage', edit.spaceId, cipher);
    if (!updated) throw new Error('Сервер не разрешил изменить сообщение.');
    closeSpaceMentionMenu();
    cancelEdit(true);
    cancelReply();
    await enqueueSpaceMessage(updated, true);
    showToast(captionMode ? 'Подпись изменена' : 'Сообщение изменено', 'ok', 1600);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось изменить сообщение.', 'error');
  } finally {
    state.busy = false;
    resetComposerActionButtons();
  }
}

async function deleteSpaceMessage(spaceId, msg) {
  if (!msg) return;
  if (!window.confirm('Удалить сообщение в пространстве?')) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  try {
    const ok = await state.hub.invoke('DeleteSpaceMessage', spaceId, msg.id);
    if (!ok) throw new Error('Не удалось удалить сообщение.');
    if (state.spaceReply && state.spaceReply.messageId === msg.id) cancelReply();
    if (state.spaceEditing && state.spaceEditing.messageId === msg.id) cancelEdit(true);
    handleSpaceMessageDeleted(spaceId, msg.id);
    showToast('Сообщение удалено', 'ok', 1600);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось удалить сообщение.', 'error');
  }
}

async function pinSpaceMessage(spaceId, msg) {
  if (!msg) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  try {
    const next = !msg.isPinned;
    const ok = await state.hub.invoke('SetSpacePinned', spaceId, msg.id, next);
    if (!ok) throw new Error('Недостаточно прав для закрепления.');
    msg.isPinned = next;
    const list = state.spaceMessages.get(spaceId) || [];
    const target = list.find((item) => item.id === msg.id);
    if (target) target.isPinned = next;
    if (state.activeSpaceId === spaceId) {
      renderMessages();
      renderSpaceToolbar();
    }
    showToast(next ? 'Сообщение закреплено' : 'Сообщение откреплено', 'ok', 1600);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось изменить закрепление.', 'error');
  }
}

async function sendActiveSpaceMessage() {
  const spaceId = state.activeSpaceId;
  const space = state.spaces.get(spaceId);
  const input = $('messageInput');
  if (!space || state.busy) return;
  if (state.spaceEditing) {
    await submitSpaceEdit();
    return;
  }
  if (!space.canPost) {
    showToast('В этом пространстве нельзя отправлять сообщения.', 'error');
    return;
  }
  if (isActiveSpaceTopicClosed()) {
    showToast('Тема закрыта — новые сообщения недоступны.', 'error', 2600);
    return;
  }
  const text = input.value.trim();
  if (!text) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  state.busy = true;
  updateSpaceComposerState();
  try {
    const key = await ensureSpaceKey(spaceId);
    if (!key) throw new Error('Нет ключа шифрования пространства. Запросите ключ у участников.');
    const members = await ensureSpaceMembers(spaceId).catch(() => state.spaceMembers.get(spaceId) || []);
    const messageId = SC.newGuid();
    const payload = {
      kind: 'text',
      text,
      mentions: parseSpaceMentions(text, members, isSpaceAdmin(space)),
    };
    Object.assign(payload, spaceReplyPayloadFields());
    const cipher = await SC.encryptSpaceMessage(
      key, spaceId, messageId, state.user.id, encodeSpacePayload(payload), state.identity);
    const sent = await state.hub.invoke('SendSpaceMessage', {
      spaceId,
      topicId: state.activeTopicId || null,
      cipher,
    });
    if (!sent) throw new Error('Сервер отклонил сообщение.');
    input.value = '';
    closeSpaceMentionMenu();
    autoResizeInput();
    cancelReply();
    await enqueueSpaceMessage(sent);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить сообщение в пространство.', 'error');
  } finally {
    state.busy = false;
    resetComposerActionButtons();
    const active = state.spaces.get(state.activeSpaceId);
    if (state.activeSpaceId === spaceId && active && active.canPost && !isActiveSpaceTopicClosed()) {
      try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
    }
  }
}

async function sendSpaceFile(file, options = {}) {
  const spaceId = state.activeSpaceId;
  const space = state.spaces.get(spaceId);
  if (!space) return;
  if (state.busy) {
    showToast('Дождитесь завершения текущей отправки.', 'error');
    return;
  }
  if (!space.canPost) {
    showToast('В этом пространстве нельзя отправлять сообщения.', 'error');
    return;
  }
  if (isActiveSpaceTopicClosed()) {
    showToast('Тема закрыта — вложения отправлять нельзя.', 'error', 2600);
    return;
  }
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  if (!file || file.size <= 0) {
    showToast('Файл пуст или недоступен.', 'error');
    return;
  }
  if (file.size > 150 * 1024 * 1024) {
    showToast('Максимальный размер файла — 150 МБ.', 'error', 5000);
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  const isVoice = options.kind === 'voice';
  const caption = isVoice ? ''
    : (Object.prototype.hasOwnProperty.call(options, 'captionOverride')
      ? String(options.captionOverride || '').slice(0, 1024)
      : $('messageInput').value.trim().slice(0, 1024));
  const contentType = file.type || 'application/octet-stream';
  const fileName = String(file.name || (contentType.startsWith('image/') ? 'image' : isVoice ? 'voice.webm' : 'file')).slice(0, 200);
  try {
    setUploadStatus(fileName, 5, 'Шифрование');
    const key = await ensureSpaceKey(spaceId);
    if (!key) throw new Error('Нет ключа шифрования пространства.');
    let bytes = new Uint8Array(await file.arrayBuffer());
    const plainSize = bytes.length;
    const mediaId = SC.newGuid();
    const encrypted = await SC.encryptMedia(bytes, mediaId);
    bytes = null;
    const hash = await SC.sha256Hex(encrypted.ciphertext);
    await uploadMediaChunks(mediaId, '', encrypted.ciphertext, hash,
      (percent) => setUploadStatus(fileName, percent, 'Загрузка'), spaceId);
    const kind = options.kind || (contentType.startsWith('image/') ? 'image' : 'file');
    const media = {
      id: mediaId,
      fileName,
      contentType,
      size: plainSize,
      key: encrypted.key,
      nonce: encrypted.nonce,
      tag: encrypted.tag,
      durationMs: isVoice ? (Number(options.durationMs) || 0) : 0,
    };
    const messageId = SC.newGuid();
    const members = caption
      ? await ensureSpaceMembers(spaceId).catch(() => state.spaceMembers.get(spaceId) || [])
      : (state.spaceMembers.get(spaceId) || []);
    const payload = {
      kind,
      text: caption,
      media,
      mentions: caption ? parseSpaceMentions(caption, members, isSpaceAdmin(space)) : [],
    };
    Object.assign(payload, spaceReplyPayloadFields());
    const cipher = await SC.encryptSpaceMessage(
      key, spaceId, messageId, state.user.id,
      encodeSpacePayload(payload), state.identity);
    const sent = await state.hub.invoke('SendSpaceMessage', {
      spaceId,
      topicId: state.activeTopicId || null,
      cipher,
    });
    if (!sent) throw new Error('Сервер отклонил сообщение.');
    state.mediaUrls.set(mediaId, URL.createObjectURL(file));
    if (!options.preserveInput) {
      $('messageInput').value = '';
      autoResizeInput();
    }
    cancelReply();
    await enqueueSpaceMessage(sent);
    showToast(kind === 'videocircle' ? 'Видеокружок опубликован' : 'Вложение опубликовано', 'ok', 1800);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить вложение в пространство.', 'error', 5000);
  } finally {
    state.busy = false;
    hideUploadStatus();
    resetComposerActionButtons();
  }
}

function openSpaceCreate() {
  if (!state.user) return;
  $('spaceNameInput').value = '';
  $('spaceTypeInput').value = 'group';
  $('spaceDescInput').value = '';
  $('spaceMembersInput').value = '';
  $('spacePublicInput').checked = false;
  $('spaceCreateStatus').textContent = '';
  $('spaceCreateStatus').className = 'settings-status';
  $('spaceCreateOverlay').hidden = false;
  setTimeout(() => { try { $('spaceNameInput').focus(); } catch { /* ignore */ } }, 30);
}

function closeSpaceCreate() {
  $('spaceCreateOverlay').hidden = true;
}

async function submitCreateSpace() {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  const name = $('spaceNameInput').value.trim();
  const type = $('spaceTypeInput').value || 'group';
  const description = $('spaceDescInput').value.trim();
  const isPublic = !!$('spacePublicInput').checked;
  const memberNames = Array.from(new Set($('spaceMembersInput').value
    .split(/[\s,;]+/)
    .map((item) => item.trim().replace(/^@/, ''))
    .filter((item) => item && item.toLowerCase() !== state.user.username.toLowerCase())));
  const status = $('spaceCreateStatus');
  if (!name || name.length > 80) {
    status.className = 'settings-status error';
    status.textContent = 'Введите название (до 80 символов).';
    return;
  }
  const button = $('spaceCreateSubmit');
  button.disabled = true;
  status.className = 'settings-status';
  status.textContent = 'Создание пространства…';
  try {
    const profiles = [];
    if (memberNames.length > 0) {
      let users = [];
      try { users = await api('/api/users') || []; } catch { users = []; }
      const byName = new Map();
      for (const user of users) {
        if (user.username) byName.set(user.username.toLowerCase(), user);
        if (user.tag) byName.set(String(user.tag).toLowerCase(), user);
      }
      for (const memberName of memberNames) {
        let profile = byName.get(memberName.toLowerCase());
        if (!profile) {
          try { profile = await fetchProfile(memberName); } catch { profile = null; }
        }
        if (profile && profile.id && profile.id !== state.user.id) {
          profiles.push(profile);
        }
      }
    }
    const spaceId = SC.newGuid();
    const key = SC.createSpaceKey();
    const keyEnvelopes = {};
    const selfEnvelope = await SC.encryptSpaceKeyEnvelope(
      key, spaceId, state.user.id, state.identity.encryptionPublicKey);
    keyEnvelopes[state.user.id] = JSON.stringify(selfEnvelope);
    for (const profile of profiles) {
      if (!profile.encryptionPublicKey) continue;
      const envelope = await SC.encryptSpaceKeyEnvelope(key, spaceId, profile.id, profile.encryptionPublicKey);
      keyEnvelopes[profile.id] = JSON.stringify(envelope);
    }
    const created = await state.hub.invoke('CreateSpace', {
      name,
      type,
      description,
      isPublic,
      isHidden: false,
      members: profiles.map((profile) => profile.username),
      spaceId,
      keyEnvelopes,
    });
    if (!created) throw new Error('Сервер не создал пространство.');
    state.spaceKeys.set(spaceId, key);
    const localSpace = upsertSpace(created);
    if (localSpace) {
      if (!localSpace.myRole) localSpace.myRole = 'owner';
      localSpace.canPost = true;
      localSpace.ownerId = localSpace.ownerId || state.user.id;
      localSpace.ownerUsername = localSpace.ownerUsername || state.user.username;
    }
    status.textContent = '';
    closeSpaceCreate();
    renderSpaces();
    showToast('Пространство создано', 'ok', 1800);
    await openSpace(spaceId);
  } catch (err) {
    status.className = 'settings-status error';
    status.textContent = err && err.message ? err.message : 'Не удалось создать пространство.';
  } finally {
    button.disabled = false;
  }
}

// ---------- Истории ----------
const STORY_PROTOCOL_PREFIXES = [
  'securechat:story-reply:',
  'securechat:story-react:',
  'securechat:story-poll:',
  'securechat:story-answer:',
  'securechat:story-slider:',
];

function isStoryProtocolText(text) {
  const value = String(text || '');
  return STORY_PROTOCOL_PREFIXES.some((prefix) => value.startsWith(prefix));
}

function storyProp(object, ...names) {
  for (const name of names) {
    if (object && object[name] !== undefined && object[name] !== null) return object[name];
  }
  return undefined;
}

function normalizeStoryEnvelope(object) {
  if (!object || typeof object !== 'object') return null;
  const pick = (...names) => {
    for (const name of names) {
      if (object[name] !== undefined && object[name] !== null) return object[name];
    }
    return undefined;
  };
  const envelope = {
    id: pick('id', 'Id'),
    senderId: pick('senderId', 'SenderId'),
    senderUsername: pick('senderUsername', 'SenderUsername'),
    recipientId: pick('recipientId', 'RecipientId'),
    recipientUsername: pick('recipientUsername', 'RecipientUsername'),
    sentAtUnixMs: pick('sentAtUnixMs', 'SentAtUnixMs'),
    senderEphemeralPublicKey: pick('senderEphemeralPublicKey', 'SenderEphemeralPublicKey'),
    nonce: pick('nonce', 'Nonce'),
    ciphertext: pick('ciphertext', 'Ciphertext'),
    tag: pick('tag', 'Tag'),
    signature: pick('signature', 'Signature'),
  };
  const expire = pick('expireAtUnixMs', 'ExpireAtUnixMs');
  if (expire !== undefined) envelope.expireAtUnixMs = expire;
  return envelope;
}

function serializeEnvelopePascal(envelope) {
  const out = {
    Id: envelope.id,
    SenderId: envelope.senderId,
    SenderUsername: envelope.senderUsername,
    RecipientId: envelope.recipientId,
    RecipientUsername: envelope.recipientUsername,
    SentAtUnixMs: envelope.sentAtUnixMs,
    SenderEphemeralPublicKey: envelope.senderEphemeralPublicKey,
    Nonce: envelope.nonce,
    Ciphertext: envelope.ciphertext,
    Tag: envelope.tag,
    Signature: envelope.signature,
  };
  if (envelope.expireAtUnixMs !== undefined && envelope.expireAtUnixMs !== null) {
    out.ExpireAtUnixMs = envelope.expireAtUnixMs;
  }
  return JSON.stringify(out);
}

const STORY_PROTOCOL_MAP = {
  'securechat:story-reply:': 'reply',
  'securechat:story-react:': 'react',
  'securechat:story-poll:': 'poll',
  'securechat:story-answer:': 'answer',
  'securechat:story-slider:': 'slider',
};

function parseStoryProtocolText(text) {
  const value = String(text || '');
  for (const [prefix, kind] of Object.entries(STORY_PROTOCOL_MAP)) {
    if (!value.startsWith(prefix)) continue;
    const rest = value.slice(prefix.length);
    const separator = rest.indexOf(':');
    if (separator <= 0) return null;
    return {
      kind,
      storyId: rest.slice(0, separator),
      value: rest.slice(separator + 1),
    };
  }
  return null;
}

function recordStoryProtocol(text, author, messageId = '', sentAt = 0) {
  const parsed = parseStoryProtocolText(text);
  if (!parsed || !parsed.storyId) return;
  const entry = {
    id: String(messageId || SC.newId()),
    storyId: parsed.storyId,
    kind: parsed.kind,
    value: parsed.value,
    author: String(author || state.user?.username || ''),
    sentAt: Number(sentAt) || Date.now(),
  };
  const duplicate = (state.storyInteractions || []).some((item) =>
    (entry.id && item.id === entry.id) ||
    (item.storyId === entry.storyId && item.kind === entry.kind &&
     item.value === entry.value && item.author === entry.author &&
     Math.abs((Number(item.sentAt) || 0) - entry.sentAt) < 1500));
  if (duplicate) return;
  state.storyInteractions.push(entry);
  if (state.storyInteractions.length > 2000) {
    state.storyInteractions = state.storyInteractions.slice(-2000);
  }
  saveCacheSoon();
}

function getStoryStats(storyId) {
  const stats = {
    reactions: new Map(),
    replies: [],
    pollVotes: new Map(),
    answers: [],
    sliders: [],
  };
  for (const item of (state.storyInteractions || [])) {
    if (item.storyId !== storyId) continue;
    if (item.kind === 'react') {
      stats.reactions.set(item.value, (stats.reactions.get(item.value) || 0) + 1);
    } else if (item.kind === 'reply') {
      stats.replies.push(item);
    } else if (item.kind === 'poll') {
      const index = Number(item.value);
      if (Number.isInteger(index) && index >= 0) {
        stats.pollVotes.set(index, (stats.pollVotes.get(index) || 0) + 1);
      }
    } else if (item.kind === 'answer') {
      stats.answers.push(item.value);
    } else if (item.kind === 'slider') {
      const number = Number(item.value);
      if (Number.isFinite(number)) stats.sliders.push(Math.max(0, Math.min(100, number)));
    }
  }
  stats.replies.sort((a, b) => (a.sentAt - b.sentAt));
  return stats;
}

async function sendStoryProtocol(kind, story, value) {
  if (!story || story.isMine) return false;
  const prefixes = {
    reply: 'securechat:story-reply:',
    react: 'securechat:story-react:',
    poll: 'securechat:story-poll:',
    answer: 'securechat:story-answer:',
    slider: 'securechat:story-slider:',
  };
  const prefix = prefixes[kind];
  if (!prefix) return false;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return false;
  }
  const text = prefix + story.id + ':' + String(value);
  let profile = story.ownerProfile;
  if (!profile || !profile.id || !profile.encryptionPublicKey) {
    try {
      profile = await fetchProfile(story.ownerUsername);
      story.ownerProfile = profile;
    } catch {
      showToast('Не удалось найти профиль автора истории.', 'error');
      return false;
    }
  }
  try {
    const sentAtUnixMs = Date.now();
    const id = SC.newId();
    const payload = { text, kind: 'text', sentAtUnixMs };
    const envelope = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
      { id, sentAtUnixMs, text, payload });
    const selfPayload = Object.assign({}, payload, {
      syncPeerUsername: profile.username,
      syncPeerUserId: profile.id,
    });
    const selfCopy = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
      { id, sentAtUnixMs, text, payload: selfPayload });
    const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
    if (!result || !result.accepted) throw new Error((result && result.error) || 'Сервер отклонил ответ.');
    recordStoryProtocol(text, state.user.username, id, sentAtUnixMs);
    return true;
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить ответ на историю.', 'error');
    return false;
  }
}

async function openStoryViewersOverlay(storyId) {
  if (!storyId) return;
  document.querySelectorAll('.story-viewers-overlay').forEach((node) => node.remove());
  const overlay = makeElement('div', 'picker-overlay story-viewers-overlay');
  const card = makeElement('div', 'picker-card story-viewers-card');
  const head = makeElement('div', 'picker-head');
  head.appendChild(makeElement('h2', null, 'Просмотрели'));
  const close = makeElement('button', 'icon-btn', '✕');
  close.type = 'button';
  head.appendChild(close);
  card.appendChild(head);
  const body = makeElement('div', 'story-viewers-body');
  body.appendChild(makeElement('p', 'settings-hint', 'Загрузка…'));
  card.appendChild(body);
  overlay.appendChild(card);
  document.body.appendChild(overlay);
  const dismiss = () => overlay.remove();
  close.addEventListener('click', dismiss);
  overlay.addEventListener('click', (event) => { if (event.target === overlay) dismiss(); });
  try {
    const viewers = await api('/api/stories/' + encodeURIComponent(storyId) + '/viewers');
    const names = Array.isArray(viewers) ? viewers.filter(Boolean) : [];
    const story = state.storyViewer && state.storyViewer.items[state.storyViewer.index];
    if (story && story.id === storyId) {
      story.viewCount = Math.max(Number(story.viewCount) || 0, names.length);
      $('storyViewsBtn').textContent = '👁 ' + story.viewCount;
    }
    head.querySelector('h2').textContent = names.length > 0 ? `Просмотрели (${names.length})` : 'Просмотров пока нет';
    body.textContent = '';
    if (names.length === 0) {
      body.appendChild(makeElement('p', 'settings-hint', 'Пока никто не просмотрел историю.'));
    } else {
      for (const name of names) {
        const row = makeElement('div', 'story-viewers-row');
        row.appendChild(makeAvatar(name, null));
        row.appendChild(makeElement('span', null, '@' + String(name).replace(/^@/, '')));
        body.appendChild(row);
      }
    }
  } catch {
    body.textContent = '';
    body.appendChild(makeElement('p', 'settings-hint error', 'Не удалось загрузить список просмотревших.'));
  }
}

function renderStoryHighlightsBar() {
  const bar = $('storyHighlightsBar');
  if (!bar) return;
  bar.textContent = '';
  const list = (state.storyHighlights || []).slice().sort((a, b) => (b.savedAtUnixMs || 0) - (a.savedAtUnixMs || 0));
  bar.hidden = list.length === 0;
  if (list.length === 0) return;
  const row = makeElement('div', 'story-highlight-row');
  for (const item of list) {
    const button = makeElement('button', 'story-highlight-chip');
    button.type = 'button';
    const ring = makeElement('div', 'story-ring');
    const avatar = makeElement('div', 'avatar');
    if (item.imageBase64) {
      const img = document.createElement('img');
      img.src = safeMediaUrl(avatarDataUrl(item.imageBase64) || ('data:image/jpeg;base64,' + item.imageBase64));
      img.alt = '';
      avatar.appendChild(img);
    } else {
      avatar.textContent = item.videoBase64 ? '🎬' : '★';
      avatar.style.background = item.backgroundHex || '#3B6FE8';
    }
    ring.appendChild(avatar);
    button.appendChild(ring);
    button.appendChild(makeElement('span', 'story-name', 'Избранное'));
    button.title = 'Открыть избранные истории';
    button.addEventListener('click', () => openHighlightViewer(item.id));
    row.appendChild(button);
  }
  bar.appendChild(row);
}

function saveStoryHighlight(story) {
  if (!story || !story.isMine) return;
  const existing = (state.storyHighlights || []).find((item) => item.id === story.id);
  if (existing) {
    showToast('История уже в избранном.', 'ok', 1600);
    return;
  }
  const highlight = {
    id: String(story.id),
    text: String(story.text || ''),
    imageBase64: String(story.imageBase64 || ''),
    videoBase64: String(story.videoBase64 || ''),
    videoContentType: String(story.videoContentType || ''),
    backgroundHex: String(story.backgroundHex || '#3B6FE8'),
    textHex: story.textHex || null,
    fontSize: Number(story.fontSize) || 18,
    linkUrl: String(story.linkUrl || ''),
    sticker: story.sticker || null,
    savedAtUnixMs: Date.now(),
  };
  const candidate = state.storyHighlights.concat([highlight]);
  if (JSON.stringify(candidate).length > 4.5 * 1024 * 1024) {
    showToast('Недостаточно места в локальном кэше для этой избранной истории.', 'error', 3200);
    return;
  }
  state.storyHighlights = candidate.slice(-60);
  saveCacheSoon();
  renderStoryHighlightsBar();
  showToast('Добавлено в избранные истории', 'ok', 1900);
}

function deleteStoryHighlight(id) {
  state.storyHighlights = (state.storyHighlights || []).filter((item) => item.id !== id);
  saveCacheSoon();
  renderStoryHighlightsBar();
  showToast('Избранная история удалена', 'ok', 1600);
}

function parseStoryContent(text) {
  let raw = String(text || '');
  let object = null;
  try { object = JSON.parse(raw); } catch { object = null; }
  if (!object || typeof object !== 'object') {
    return {
      text: raw, imageBase64: '', backgroundHex: '#3B6FE8', textHex: null,
      fontSize: 18, linkUrl: '', videoBase64: '', videoContentType: '', sticker: null,
    };
  }
  let sticker = null;
  const rawSticker = storyProp(object, 'Sticker', 'sticker');
  if (rawSticker && typeof rawSticker === 'object') {
    sticker = {
      type: String(storyProp(rawSticker, 'Type', 'type') || ''),
      question: String(storyProp(rawSticker, 'Question', 'question') || ''),
      options: Array.isArray(storyProp(rawSticker, 'Options', 'options'))
        ? storyProp(rawSticker, 'Options', 'options').map((x) => String(x))
        : [],
    };
  }
  return {
    text: String(storyProp(object, 'Text', 'text') || ''),
    imageBase64: String(storyProp(object, 'ImageBase64', 'imageBase64') || ''),
    backgroundHex: String(storyProp(object, 'BackgroundHex', 'backgroundHex') || '#3B6FE8'),
    textHex: storyProp(object, 'TextHex', 'textHex') || null,
    fontSize: Number(storyProp(object, 'FontSize', 'fontSize')) || 18,
    linkUrl: String(storyProp(object, 'LinkUrl', 'linkUrl') || ''),
    videoBase64: String(storyProp(object, 'VideoBase64', 'videoBase64') || ''),
    videoContentType: String(storyProp(object, 'VideoContentType', 'videoContentType') || ''),
    sticker,
  };
}

function storyGroupKey(story) {
  return story && story.spaceId ? 'space:' + story.spaceId : 'owner:' + keyOf(story && story.ownerUsername);
}

function groupStories() {
  const groups = new Map();
  for (const story of state.stories) {
    const key = storyGroupKey(story);
    const isSpace = !!story.spaceId;
    if (!groups.has(key)) {
      groups.set(key, {
        key,
        isSpace,
        spaceId: story.spaceId || null,
        space: isSpace ? state.spaces.get(story.spaceId) : null,
        ownerUsername: isSpace ? '' : story.ownerUsername,
        ownerProfile: story.ownerProfile,
        isMine: isSpace ? false : story.isMine,
        items: [],
      });
    } else if (isSpace && !groups.get(key).space) {
      groups.get(key).space = state.spaces.get(story.spaceId) || null;
    }
    groups.get(key).items.push(story);
  }
  for (const group of groups.values()) {
    group.items.sort((a, b) => (a.createdAtUnixMs - b.createdAtUnixMs) || String(a.id).localeCompare(String(b.id)));
  }
  return Array.from(groups.values()).sort((a, b) => {
    const mineDiff = (b.isMine ? 1 : 0) - (a.isMine ? 1 : 0);
    if (mineDiff !== 0) return mineDiff;
    const bAt = Math.max(...b.items.map((item) => item.createdAtUnixMs || 0));
    const aAt = Math.max(...a.items.map((item) => item.createdAtUnixMs || 0));
    return bAt - aAt;
  });
}

async function loadStories() {
  if (!state.token || !state.identity || !state.user) return;
  try {
    const dtos = await api('/api/stories');
    const list = [];
    for (const dto of (Array.isArray(dtos) ? dtos : [])) {
      try {
        const rawEnvelope = typeof dto.envelopeJson === 'string' ? JSON.parse(dto.envelopeJson) : dto.envelopeJson;
        const envelope = normalizeStoryEnvelope(rawEnvelope);
        if (!envelope || !envelope.ciphertext) continue;
        const mine = dto.ownerId === state.user.id;
        let ownerProfile = null;
        if (mine) ownerProfile = state.user;
        else {
          try { ownerProfile = await ensureProfile(dto.ownerUsername); } catch { ownerProfile = null; }
          if (!ownerProfile || !ownerProfile.signingPublicKey) {
            try { ownerProfile = await fetchProfile(dto.ownerUsername); } catch { ownerProfile = null; }
          }
        }
        const signingKey = mine ? state.identity.signingPublicKey : (ownerProfile && ownerProfile.signingPublicKey);
        if (!signingKey) continue;
        const payload = await SC.decryptEnvelope(envelope, state.identity, signingKey);
        const content = parseStoryContent(payload && payload.text);
        list.push(Object.assign({
          id: String(dto.id || ''),
          ownerId: String(dto.ownerId || ''),
          ownerUsername: mine ? state.user.username : String(dto.ownerUsername || ''),
          ownerProfile: ownerProfile || { username: dto.ownerUsername || '' },
          spaceId: dto.spaceId || null,
          createdAtUnixMs: Number(dto.createdAtUnixMs) || 0,
          expiresAtUnixMs: Number(dto.expiresAtUnixMs) || 0,
          viewCount: Number(dto.viewCount) || 0,
          viewedByMe: mine ? true : !!dto.viewedByMe,
          isMine: mine,
        }, content));
      } catch { /* пропускаем битую историю */ }
    }
    state.stories = list.filter((story) => story.id);
  } catch { /* оставляем ранее загруженные */ }
  renderStoriesBar();
}

function renderStoriesBar() {
  const bar = $('storiesBar');
  if (!bar) return;
  bar.textContent = '';
  const add = makeElement('button', 'story-bubble');
  add.type = 'button';
  add.title = 'Опубликовать историю';
  const addRing = makeElement('div', 'story-ring add');
  addRing.appendChild(makeElement('div', 'story-add-mark', '＋'));
  add.appendChild(addRing);
  add.appendChild(makeElement('span', 'story-name', 'История'));
  add.addEventListener('click', openStoryCompose);
  bar.appendChild(add);
  for (const group of groupStories()) {
    const bubble = makeElement('button', 'story-bubble');
    bubble.type = 'button';
    const viewed = group.items.every((story) => story.isMine || story.viewedByMe);
    const ring = makeElement('div', 'story-ring' + (viewed ? ' viewed' : ''));
    const avatar = makeElement('div', 'avatar');
    if (group.isSpace) {
      fillSpaceAvatar(avatar, group.space || { type: 'group', avatarBase64: '' });
      avatar.classList.add('space-avatar');
    } else {
      const profile = group.isMine ? state.user : group.ownerProfile;
      fillAvatar(avatar, group.isMine ? 'Вы' : displayName(profile), profile);
    }
    ring.appendChild(avatar);
    bubble.appendChild(ring);
    const label = group.isSpace
      ? ((group.space && group.space.name) || 'Пространство')
      : (group.isMine ? 'Вы' : displayName(group.ownerProfile));
    bubble.appendChild(makeElement('span', 'story-name', label));
    bubble.title = group.items.length + ' истор.' + (group.isSpace ? ' · ' + label : '');
    bubble.addEventListener('click', () => openStoryGroup(group.key));
    bar.appendChild(bubble);
  }
  renderStoryHighlightsBar();
}

function openStoryGroup(groupKey) {
  const wanted = String(groupKey || '');
  const groups = groupStories();
  const group = groups.find((item) =>
    item.key === wanted ||
    (!wanted.includes(':') && keyOf(item.ownerUsername) === keyOf(wanted)))
    || groups.find((item) => keyOf(item.ownerUsername) === keyOf(wanted));
  if (!group || group.items.length === 0) return;
  let start = group.items.findIndex((story) => !story.isMine && !story.viewedByMe);
  if (start < 0) start = 0;
  state.storyPaused = false;
  state.storyViewer = {
    groupKey: group.key,
    ownerUsername: group.ownerUsername,
    items: group.items,
    index: start,
    isHighlight: false,
  };
  $('storyViewer').hidden = false;
  renderStoryViewer();
}

function openHighlightViewer(id) {
  const highlight = (state.storyHighlights || []).find((item) => item.id === id);
  if (!highlight) return;
  const story = Object.assign({}, highlight, {
    ownerId: state.user ? state.user.id : '',
    ownerUsername: state.user ? state.user.username : '',
    ownerProfile: state.user,
    spaceId: null,
    createdAtUnixMs: Number(highlight.savedAtUnixMs) || Date.now(),
    expiresAtUnixMs: 0,
    viewCount: 0,
    viewedByMe: true,
    isMine: true,
    isHighlight: true,
  });
  state.storyPaused = false;
  state.storyViewer = {
    groupKey: 'highlight:' + id,
    ownerUsername: story.ownerUsername,
    items: [story],
    index: 0,
    isHighlight: true,
  };
  $('storyViewer').hidden = false;
  renderStoryViewer();
}

function closeStoryViewer() {
  clearTimeout(state.storyTimer);
  state.storyTimer = null;
  const video = $('storyContent').querySelector('video');
  if (video) { try { video.pause(); } catch { /* ignore */ } }
  $('storyViewer').hidden = true;
  $('storyContent').textContent = '';
  revokeStoryVideoUrl();
  $('storyInteractions').hidden = true;
  $('storyReactions').hidden = true;
  state.storyViewer = null;
  state.storyPaused = false;
  renderStoriesBar();
  renderStoryHighlightsBar();
}

function stopStoryAutoAdvance() {
  clearTimeout(state.storyTimer);
  state.storyTimer = null;
}

function nextStory() {
  const viewer = state.storyViewer;
  if (!viewer) return;
  if (viewer.isHighlight) {
    closeStoryViewer();
    return;
  }
  if (viewer.index + 1 < viewer.items.length) {
    viewer.index += 1;
    renderStoryViewer();
  } else {
    closeStoryViewer();
  }
}

function prevStory() {
  const viewer = state.storyViewer;
  if (!viewer) return;
  if (viewer.index > 0) viewer.index -= 1;
  renderStoryViewer();
}

function revokeStoryVideoUrl() {
  if (state.storyVideoUrl) {
    try { URL.revokeObjectURL(state.storyVideoUrl); } catch { /* ignore */ }
    state.storyVideoUrl = null;
  }
}

function storyBase64ToBlobUrl(base64, contentType) {
  const binary = atob(String(base64 || ''));
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return URL.createObjectURL(new Blob([bytes], { type: contentType || 'application/octet-stream' }));
}

function storyInteractionSummary(story, stats) {
  const sticker = story.sticker;
  if (sticker && sticker.type === 'poll' && stats.pollVotes.size > 0) {
    return (sticker.options || []).map((option, index) =>
      `${index + 1}. ${option}: ${stats.pollVotes.get(index) || 0}`).join('\n');
  }
  if (sticker && sticker.type === 'question') {
    return stats.answers.length === 0
      ? 'Ответов пока нет'
      : 'Ответы:\n' + stats.answers.slice(-5).map((x) => '• ' + x).join('\n');
  }
  if (sticker && sticker.type === 'slider') {
    return stats.sliders.length === 0
      ? 'Оценок пока нет'
      : `Средняя оценка: ${Math.round(stats.sliders.reduce((a, b) => a + b, 0) / stats.sliders.length)}`;
  }
  return '';
}

function renderStoryViewer() {
  const viewer = state.storyViewer;
  if (!viewer) { closeStoryViewer(); return; }
  const story = viewer.items[viewer.index];
  if (!story) { closeStoryViewer(); return; }
  stopStoryAutoAdvance();
  const isVideoStory = !!story.videoBase64;
  const durationMs = isVideoStory ? 15000 : 6500;
  const progress = $('storyProgress');
  progress.textContent = '';
  viewer.items.forEach((item, index) => {
    const segment = makeElement('div', 'story-progress-seg');
    const fill = makeElement('div', 'story-progress-fill' + (index < viewer.index ? ' done' : index === viewer.index ? ' active' : ''));
    if (index === viewer.index && !state.storyPaused) fill.style.animationDuration = durationMs + 'ms';
    segment.appendChild(fill);
    progress.appendChild(segment);
  });
  const profile = story.isMine ? state.user : story.ownerProfile;
  const space = story.spaceId ? state.spaces.get(story.spaceId) : null;
  fillAvatar($('storyAvatar'), viewer.isHighlight ? '★' : (story.isMine ? 'Вы' : displayName(profile)), profile);
  $('storyOwner').textContent = viewer.isHighlight
    ? 'Избранная история'
    : (story.spaceId
      ? ((space && space.name) || 'Пространство')
      : (story.isMine ? 'Вы' : displayName(profile)));
  const metaParts = [formatDateTime(story.createdAtUnixMs)];
  if (viewer.isHighlight) metaParts.push('Без срока хранения');
  else if (story.spaceId) metaParts.push(story.isMine ? 'Вы' : displayName(profile));
  if (story.isMine && !viewer.isHighlight) metaParts.push('👁 ' + (story.viewCount || 0));
  else if (story.viewedByMe) metaParts.push('просмотрено');
  $('storyMeta').textContent = metaParts.join(' · ');

  const viewsBtn = $('storyViewsBtn');
  viewsBtn.hidden = !story.isMine || viewer.isHighlight;
  viewsBtn.textContent = '👁 ' + (story.viewCount || 0);
  viewsBtn.title = 'Просмотревшие';
  const highlightBtn = $('storyHighlightBtn');
  highlightBtn.hidden = !story.isMine || viewer.isHighlight;
  highlightBtn.title = 'Добавить в избранные истории';
  const saveBtn = $('storySaveBtn');
  saveBtn.hidden = !story.imageBase64 && !story.videoBase64;
  const pauseBtn = $('storyPauseBtn');
  pauseBtn.hidden = false;
  pauseBtn.textContent = state.storyPaused ? '▶' : '❚❚';
  pauseBtn.title = state.storyPaused ? 'Продолжить' : 'Пауза';
  $('storyDelete').hidden = !story.isMine;

  const content = $('storyContent');
  content.textContent = '';
  content.className = 'story-content';
  content.style.background = '';
  let hasVisual = false;
  if (story.videoBase64) {
    hasVisual = true;
    content.classList.add('image');
    const video = document.createElement('video');
    revokeStoryVideoUrl();
    state.storyVideoUrl = storyBase64ToBlobUrl(story.videoBase64, story.videoContentType || 'video/mp4');
    video.src = safeMediaUrl(state.storyVideoUrl);
    video.playsInline = true;
    video.autoplay = !state.storyPaused;
    video.muted = true;
    video.controls = true;
    video.addEventListener('ended', () => { if (!state.storyPaused) nextStory(); });
    content.appendChild(video);
    if (!state.storyPaused) { try { video.play().catch(() => {}); } catch { /* ignore */ } }
  } else if (story.imageBase64) {
    hasVisual = true;
    content.classList.add('image');
    const img = document.createElement('img');
    img.alt = 'История';
    img.src = safeMediaUrl(avatarDataUrl(story.imageBase64) || ('data:image/jpeg;base64,' + story.imageBase64));
    content.appendChild(img);
  } else {
    content.style.background = story.backgroundHex || '#3B6FE8';
    const textEl = makeElement('div', 'story-text', story.text || '');
    if (story.textHex) textEl.style.color = story.textHex;
    const fontSize = Math.min(36, Math.max(12, Number(story.fontSize) || 18));
    textEl.style.setProperty('--story-font', fontSize + 'px');
    content.appendChild(textEl);
  }
  const caption = $('storyCaption');
  caption.textContent = hasVisual && story.text ? story.text : '';
  caption.hidden = !(hasVisual && story.text);
  caption.style.bottom = '';

  const link = $('storyLink');
  if (story.linkUrl && /^https?:\/\//i.test(story.linkUrl)) {
    link.href = safeHttpUrl(story.linkUrl);
    link.textContent = '🔗 ' + story.linkUrl.replace(/^https?:\/\//i, '').slice(0, 48);
    link.hidden = false;
  } else {
    link.hidden = true;
    link.removeAttribute('href');
  }

  const stats = getStoryStats(story.id);
  const stickerBox = $('storySticker');
  stickerBox.textContent = '';
  if (story.sticker && (story.sticker.question || (story.sticker.options || []).length > 0)) {
    stickerBox.hidden = false;
    stickerBox.appendChild(makeElement('div', null, '💬 ' + (story.sticker.question || 'Наклейка истории')));
    const stickerType = String(story.sticker.type || '');
    if (story.isMine) {
      const summary = storyInteractionSummary(story, stats);
      if (summary) stickerBox.appendChild(makeElement('div', null, summary));
    } else if (stickerType === 'poll' && (story.sticker.options || []).length > 0) {
      const row = makeElement('div', 'story-sticker-options');
      story.sticker.options.slice(0, 6).forEach((option, index) => {
        const button = makeElement('button', 'story-sticker-action', `${index + 1}. ${option}`);
        button.type = 'button';
        button.addEventListener('click', async () => {
          if (await sendStoryProtocol('poll', story, String(index))) showToast('Голос отправлен', 'ok', 1500);
        });
        row.appendChild(button);
      });
      stickerBox.appendChild(row);
    } else if (stickerType === 'question') {
      const row = makeElement('div', 'story-sticker-row');
      const input = document.createElement('input');
      input.type = 'text';
      input.maxLength = 240;
      input.placeholder = 'Ваш ответ…';
      const send = makeElement('button', 'story-sticker-action', '➤');
      send.type = 'button';
      const submit = async () => {
        const value = input.value.trim();
        if (!value) return;
        if (await sendStoryProtocol('answer', story, value)) {
          input.value = '';
          showToast('Ответ отправлен', 'ok', 1500);
        }
      };
      send.addEventListener('click', () => { submit().catch(() => {}); });
      input.addEventListener('keydown', (event) => {
        if (event.key === 'Enter') { event.preventDefault(); submit().catch(() => {}); }
      });
      row.appendChild(input);
      row.appendChild(send);
      stickerBox.appendChild(row);
    } else if (stickerType === 'slider') {
      const row = makeElement('div', 'story-sticker-row');
      const slider = document.createElement('input');
      slider.type = 'range';
      slider.min = '0';
      slider.max = '100';
      slider.value = '50';
      const send = makeElement('button', 'story-sticker-action', '➤');
      send.type = 'button';
      send.addEventListener('click', () => {
        sendStoryProtocol('slider', story, slider.value).then((ok) => {
          if (ok) showToast('Оценка отправлена', 'ok', 1500);
        }).catch(() => {});
      });
      row.appendChild(slider);
      row.appendChild(send);
      stickerBox.appendChild(row);
    }
  } else {
    stickerBox.hidden = true;
  }

  const interactionsBox = $('storyInteractions');
  interactionsBox.textContent = '';
  const interactionLines = [];
  if (story.isMine && !viewer.isHighlight) {
    if (stats.reactions.size > 0) {
      interactionLines.push('Реакции: ' + Array.from(stats.reactions.entries())
        .map(([emoji, count]) => `${emoji} ×${count}`).join('  '));
    }
    for (const reply of stats.replies.slice(-5)) {
      interactionLines.push(`@${reply.author}: ${reply.value}`);
    }
  }
  if (interactionLines.length > 0) {
    interactionsBox.textContent = interactionLines.join('\n');
    interactionsBox.hidden = false;
  } else {
    interactionsBox.hidden = true;
  }

  const reactionsBar = $('storyReactions');
  reactionsBar.textContent = '';
  if (!story.isMine && !viewer.isHighlight) {
    for (const emoji of ['❤️', '😂', '🔥', '👍', '😮']) {
      const button = makeElement('button', 'story-reaction-choice', emoji);
      button.type = 'button';
      button.title = 'Отреагировать';
      button.addEventListener('click', () => {
        sendStoryProtocol('react', story, emoji).then((ok) => {
          if (ok) showToast('Реакция отправлена', 'ok', 1400);
        }).catch(() => {});
      });
      reactionsBar.appendChild(button);
    }
    reactionsBar.hidden = false;
    if (caption.hidden === false) caption.style.bottom = story.sticker ? '140px' : '102px';
  } else {
    reactionsBar.hidden = true;
  }

  const replyInput = $('storyReplyInput');
  replyInput.value = '';
  replyInput.hidden = story.isMine;
  $('storyReplySend').hidden = story.isMine;
  replyInput.placeholder = story.isMine ? '' : 'Ответить ' + displayName(profile) + '…';

  if (!viewer.isHighlight && !story.isMine && !story.viewedByMe) {
    story.viewedByMe = true;
    story.viewCount = (story.viewCount || 0) + 1;
    api('/api/stories/' + encodeURIComponent(story.id) + '/view', { method: 'POST' }).catch(() => {});
  }

  if (!state.storyPaused) {
    state.storyTimer = setTimeout(() => { nextStory(); }, durationMs);
  }
}

function toggleStoryPause() {
  const viewer = state.storyViewer;
  if (!viewer) return;
  const story = viewer.items[viewer.index];
  if (!story) return;
  state.storyPaused = !state.storyPaused;
  const video = $('storyContent').querySelector('video');
  try {
    if (state.storyPaused) video && video.pause();
    else if (video) video.play().catch(() => {});
  } catch { /* ignore */ }
  $('storyPauseBtn').textContent = state.storyPaused ? '▶' : '❚❚';
  $('storyPauseBtn').title = state.storyPaused ? 'Продолжить' : 'Пауза';
  if (state.storyPaused) stopStoryAutoAdvance();
  else state.storyTimer = setTimeout(() => { nextStory(); }, story.videoBase64 ? 15000 : 6500);
}

function downloadStoryFile(story) {
  const isVideo = !!story.videoBase64;
  const base64 = isVideo ? story.videoBase64 : story.imageBase64;
  if (!base64) return;
  const contentType = isVideo ? (story.videoContentType || 'video/mp4') : 'image/jpeg';
  const href = storyBase64ToBlobUrl(base64, contentType);
  const anchor = document.createElement('a');
  anchor.href = safeMediaUrl(href);
  anchor.download = `story-${story.id}.${isVideo ? 'mp4' : 'jpg'}`;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  setTimeout(() => { try { URL.revokeObjectURL(href); } catch { /* ignore */ } }, 10000);
}

async function deleteCurrentStory() {
  const viewer = state.storyViewer;
  if (!viewer) return;
  const story = viewer.items[viewer.index];
  if (!story || !story.isMine) return;
  if (viewer.isHighlight) {
    if (!window.confirm('Удалить историю из избранного?')) return;
    deleteStoryHighlight(story.id);
    closeStoryViewer();
    return;
  }
  if (!window.confirm('Удалить эту историю?')) return;
  try {
    await api('/api/stories/' + encodeURIComponent(story.id), { method: 'DELETE' });
    state.stories = state.stories.filter((item) => item.id !== story.id);
    viewer.items = viewer.items.filter((item) => item.id !== story.id);
    if (viewer.items.length === 0) closeStoryViewer();
    else {
      viewer.index = Math.min(viewer.index, viewer.items.length - 1);
      renderStoryViewer();
    }
    renderStoriesBar();
    showToast('История удалена', 'ok', 1600);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось удалить историю.', 'error');
  }
}

async function sendStoryReply() {
  const viewer = state.storyViewer;
  if (!viewer || viewer.isHighlight) return;
  const story = viewer.items[viewer.index];
  const input = $('storyReplyInput');
  const text = input.value.trim();
  if (!story || story.isMine || !text) return;
  if (await sendStoryProtocol('reply', story, text)) {
    input.value = '';
    showToast('Ответ на историю отправлен', 'ok', 1800);
  }
}

function storyExcludedButtonText() {
  const count = (state.storyExcluded || []).length;
  return count > 0 ? `🚫 Исключено: ${count}` : '🚫 Исключить людей';
}

function renderStoryExcludeList() {
  const container = $('storyExcludeList');
  if (!container) return;
  const query = String($('storyExcludeSearch').value || '').trim().toLowerCase();
  const candidates = [];
  const seen = new Set();
  const add = (profile) => {
    if (!profile || !profile.username || keyOf(profile.username) === keyOf(state.user?.username)) return;
    const key = keyOf(profile.username);
    if (seen.has(key)) return;
    seen.add(key);
    const label = [displayName(profile), '@' + profile.username, profile.tag ? '@' + profile.tag : '']
      .filter(Boolean).join(' · ');
    if (query && !label.toLowerCase().includes(query)) return;
    candidates.push({ username: profile.username, label });
  };
  for (const conv of state.conversations.values()) add(conv.profile);
  for (const profile of state.profiles.values()) add(profile);
  container.textContent = '';
  if (candidates.length === 0) {
    container.appendChild(makeElement('div', 'story-exclude-empty', 'Пользователи не найдены.'));
    return;
  }
  for (const entry of candidates) {
    const row = makeElement('label', 'story-exclude-item');
    const check = document.createElement('input');
    check.type = 'checkbox';
    check.checked = (state.storyExcludedDraft || []).some((name) => keyOf(name) === keyOf(entry.username));
    check.addEventListener('change', () => {
      const draft = new Set((state.storyExcludedDraft || []).map(keyOf));
      if (check.checked) draft.add(keyOf(entry.username));
      else draft.delete(keyOf(entry.username));
      state.storyExcludedDraft = Array.from(draft);
    });
    row.appendChild(check);
    row.appendChild(makeElement('span', null, entry.label));
    container.appendChild(row);
  }
}

function openStoryExcludeOverlay() {
  state.storyExcludedDraft = (state.storyExcluded || []).slice();
  $('storyExcludeSearch').value = '';
  renderStoryExcludeList();
  $('storyExcludeOverlay').hidden = false;
}

function closeStoryExcludeOverlay() {
  $('storyExcludeOverlay').hidden = true;
  state.storyExcludedDraft = [];
}

function applyStoryExclusions() {
  state.storyExcluded = (state.storyExcludedDraft || []).slice();
  $('storyExcludeBtn').textContent = storyExcludedButtonText();
  closeStoryExcludeOverlay();
}

function openStoryCompose() {
  if (!state.user) return;
  state.storyComposeImage = null;
  state.storyComposeVideo = '';
  state.storyComposeVideoContentType = '';
  state.storyExcluded = [];
  state.storyExcludedDraft = [];
  $('storyComposeText').value = '';
  $('storyImageInput').value = '';
  $('storyVideoInput').value = '';
  $('storyImageName').textContent = 'Без фото и видео';
  $('storyExcludeBtn').textContent = storyExcludedButtonText();
  $('storyBgInput').value = '#3B6FE8';
  $('storyTextColorInput').value = '#FFFFFF';
  $('storyFontSizeInput').value = '18';
  $('storyStickerTypeInput').value = '';
  $('storyStickerQuestionInput').value = '';
  $('storyStickerOptionsInput').value = '';
  $('storyStickerFields').hidden = true;
  $('storyStickerOptionsInput').hidden = true;
  $('storyLinkInput').value = '';
  $('storyLifetimeInput').value = '24';
  const spaceSelect = $('storySpaceInput');
  spaceSelect.textContent = '';
  const spaces = Array.from(state.spaces.values())
    .filter((space) => isSpaceMember(space))
    .sort((a, b) => a.name.localeCompare(b.name));
  for (const space of spaces) {
    const option = document.createElement('option');
    option.value = space.id;
    option.textContent = space.name;
    spaceSelect.appendChild(option);
  }
  const activeSpace = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
  let audience = 'contacts';
  if (activeSpace && isSpaceMember(activeSpace) && spaces.some((space) => space.id === activeSpace.id)) {
    audience = 'space';
    spaceSelect.value = activeSpace.id;
  } else if (spaces.length > 0) {
    spaceSelect.value = spaces[0].id;
  }
  if (audience === 'space' && spaces.length === 0) audience = 'contacts';
  $('storyAudienceInput').value = audience;
  $('storySpaceField').hidden = audience !== 'space';
  $('storyPublishStatus').textContent = '';
  $('storyPublishStatus').className = 'settings-status';
  $('storyCompose').hidden = false;
  setTimeout(() => { try { $('storyComposeText').focus(); } catch { /* ignore */ } }, 30);
}

function closeStoryCompose() {
  $('storyCompose').hidden = true;
  state.storyComposeImage = null;
  state.storyComposeVideo = '';
  state.storyComposeVideoContentType = '';
  state.storyExcluded = [];
  state.storyExcludedDraft = [];
  $('storyImageInput').value = '';
  $('storyVideoInput').value = '';
}

async function publishStory() {
  if (!state.token || !state.identity || !state.user) return;
  const button = $('storyPublishBtn');
  if (button.disabled) return;
  const text = $('storyComposeText').value.trim().slice(0, 512);
  const imageBase64 = state.storyComposeImage || '';
  const videoBase64 = state.storyComposeVideo || '';
  const videoContentType = state.storyComposeVideoContentType || 'video/mp4';
  const status = $('storyPublishStatus');
  if (!text && !imageBase64 && !videoBase64) {
    status.className = 'settings-status error';
    status.textContent = 'Добавьте текст, фото или видео.';
    return;
  }
  const audience = $('storyAudienceInput').value || 'contacts';
  const audienceSpaceId = audience === 'space' ? $('storySpaceInput').value : '';
  const space = audienceSpaceId ? state.spaces.get(audienceSpaceId) : null;
  if (audience === 'space' && (!space || !isSpaceMember(space))) {
    status.className = 'settings-status error';
    status.textContent = 'Выберите пространство для истории.';
    return;
  }
  const stickerType = $('storyStickerTypeInput').value || '';
  const stickerQuestion = $('storyStickerQuestionInput').value.trim().slice(0, 180);
  const stickerOptions = $('storyStickerOptionsInput').value
    .split(',')
    .map((item) => item.trim().slice(0, 60))
    .filter(Boolean)
    .slice(0, 6);
  let sticker = null;
  if (stickerType && stickerQuestion) {
    if (stickerType === 'poll' && stickerOptions.length < 2) {
      status.className = 'settings-status error';
      status.textContent = 'Для опроса укажите минимум два варианта через запятую.';
      return;
    }
    sticker = { Type: stickerType, Question: stickerQuestion, Options: stickerOptions };
  }
  const linkUrl = $('storyLinkInput').value.trim().slice(0, 300);
  if (linkUrl && !/^https?:\/\//i.test(linkUrl)) {
    status.className = 'settings-status error';
    status.textContent = 'Ссылка должна начинаться с http:// или https://.';
    return;
  }
  const lifetimeHours = Math.max(1, Math.min(24, Number($('storyLifetimeInput').value) || 24));
  const backgroundHex = $('storyBgInput').value || '#3B6FE8';
  const textHex = $('storyTextColorInput').value || '#FFFFFF';
  const fontSize = Math.max(12, Math.min(36, Number($('storyFontSizeInput').value) || 18));
  button.disabled = true;
  status.className = 'settings-status';
  status.textContent = 'Публикация…';
  try {
    let recipients = [];
    if (audience === 'space') {
      if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
        throw new Error('Нет подключения к серверу сообщений.');
      }
      const members = await state.hub.invoke('GetSpaceMembers', space.id);
      let users = [];
      try { users = await api('/api/users') || []; } catch { users = []; }
      const byId = new Map();
      const byName = new Map();
      for (const user of users) {
        if (user && user.id) byId.set(user.id, user);
        if (user && user.username) byName.set(keyOf(user.username), user);
      }
      for (const member of (Array.isArray(members) ? members : [])) {
        if (!member || !member.userId || member.userId === state.user.id) continue;
        let profile = byId.get(member.userId) || byName.get(keyOf(member.username));
        if (!profile || !profile.encryptionPublicKey) {
          try { profile = await ensureProfile(member.username); } catch { profile = null; }
        }
        if (profile && profile.id && profile.encryptionPublicKey) recipients.push(profile);
      }
    } else if (audience === 'contacts') {
      const contacts = await api('/api/users/contacts');
      recipients = Array.isArray(contacts) ? contacts.slice() : [];
    } else {
      const users = await api('/api/users');
      recipients = Array.isArray(users) ? users.slice() : [];
    }
    const excluded = new Set((state.storyExcluded || []).map((name) => keyOf(String(name).replace(/^@/, ''))));
    if (excluded.size > 0) {
      recipients = recipients.filter((user) =>
        user && !excluded.has(keyOf(user.username)) &&
        (!user.tag || !excluded.has(keyOf(String(user.tag).replace(/^@/, '')))));
    }
    const selfProfile = {
      id: state.user.id,
      username: state.user.username,
      encryptionPublicKey: state.identity.encryptionPublicKey,
    };
    recipients = recipients.filter((user) => user && user.id && user.encryptionPublicKey && user.id !== state.user.id);
    recipients.unshift(selfProfile);
    const seen = new Set();
    recipients = recipients.filter((user) => {
      if (seen.has(user.id)) return false;
      seen.add(user.id);
      return true;
    });
    if (videoBase64) {
      if (recipients.length > 7) recipients = recipients.slice(0, 7);
    } else if (recipients.length > 300) {
      recipients = recipients.slice(0, 300);
    }
    const contentJson = JSON.stringify({
      Text: text,
      ImageBase64: imageBase64,
      BackgroundHex: backgroundHex,
      TextHex: textHex,
      FontSize: fontSize,
      LinkUrl: linkUrl,
      VideoBase64: videoBase64,
      VideoContentType: videoBase64 ? videoContentType : '',
      Sticker: sticker,
    });
    const created = Date.now();
    const maxBytes = 30 * 1024 * 1024;
    let envelopes = [];
    for (const recipient of recipients) {
      if (JSON.stringify(envelopes).length * 2 + contentJson.length * 4 > maxBytes && envelopes.length > 1) break;
      const envelope = await SC.encryptMessage(
        state.identity,
        { id: state.user.id, username: state.user.username },
        { id: recipient.id, username: recipient.username, encryptionPublicKey: recipient.encryptionPublicKey },
        { id: SC.newGuid(), sentAtUnixMs: created, text: contentJson, payload: { kind: 'text', text: contentJson } });
      envelopes.push({
        recipientUserId: recipient.id,
        envelopeJson: serializeEnvelopePascal(envelope),
      });
    }
    if (JSON.stringify(envelopes).length * 2 > 32 * 1024 * 1024) {
      throw new Error('История слишком большая для публикации. Уменьшите видео или фото.');
    }
    await api('/api/stories', {
      method: 'POST',
      body: {
        visibility: audience === 'space' ? 'space:' + space.id : (audience === 'all' ? 'all' : 'contacts'),
        spaceId: audience === 'space' ? space.id : null,
        createdAtUnixMs: created,
        lifetimeHours,
        envelopes,
      },
    });
    closeStoryCompose();
    const reduced = envelopes.length < recipients.length;
    showToast(reduced
      ? `История опубликована (получателей ограничено размером файла: ${envelopes.length})`
      : (audience === 'space' ? 'История пространства опубликована' : 'История опубликована'),
    'ok', reduced ? 3200 : 1900);
    await loadStories();
    openStoryGroup(audience === 'space' ? 'space:' + space.id : 'owner:' + keyOf(state.user.username));
  } catch (err) {
    status.className = 'settings-status error';
    status.textContent = err && err.message ? err.message : 'Не удалось опубликовать историю.';
  } finally {
    button.disabled = false;
  }
}

// ---------- AI-чаты ----------
const AI_PROVIDERS = [
  { code: 'ollama', display: 'Ollama (локально)', baseUrl: 'http://localhost:11434/v1', needsKey: false, defaultModel: 'llama3.2' },
  { code: 'lmstudio', display: 'LM Studio (локально)', baseUrl: 'http://localhost:1234/v1', needsKey: false, defaultModel: 'local-model' },
  { code: 'vllm', display: 'Свой сервер (OpenAI-совместимый)', baseUrl: 'http://localhost:8000/v1', needsKey: false, defaultModel: 'local-model' },
  { code: 'openai', display: 'OpenAI', baseUrl: 'https://api.openai.com/v1', needsKey: true, defaultModel: 'gpt-4o-mini' },
  { code: 'deepseek', display: 'DeepSeek', baseUrl: 'https://api.deepseek.com/v1', needsKey: true, defaultModel: 'deepseek-chat' },
  { code: 'openrouter', display: 'OpenRouter', baseUrl: 'https://openrouter.ai/api/v1', needsKey: true, defaultModel: 'openai/gpt-4o-mini' },
  { code: 'groq', display: 'Groq', baseUrl: 'https://api.groq.com/openai/v1', needsKey: true, defaultModel: 'llama-3.3-70b-versatile' },
  { code: 'mistral', display: 'Mistral', baseUrl: 'https://api.mistral.ai/v1', needsKey: true, defaultModel: 'mistral-small-latest' },
  { code: 'together', display: 'Together AI', baseUrl: 'https://api.together.xyz/v1', needsKey: true, defaultModel: 'meta-llama/Llama-3.3-70B-Instruct-Turbo' },
  { code: 'zhipu', display: 'Zhipu GLM / Z AI', baseUrl: 'https://open.bigmodel.cn/api/paas/v4', needsKey: true, defaultModel: 'glm-4.7-flash' },
  { code: 'qwen', display: 'Qwen / DashScope', baseUrl: 'https://dashscope.aliyuncs.com/compatible-mode/v1', needsKey: true, defaultModel: 'qwen-plus' },
  { code: 'ovh', display: 'OVHcloud AI', baseUrl: 'https://oai.endpoints.kepler.ai.cloud.ovh.net/v1', needsKey: false, defaultModel: 'Qwen3.5-397B' },
  { code: 'custom', display: 'Другой OpenAI-совместимый адрес', baseUrl: 'http://localhost:11434/v1', needsKey: false, defaultModel: 'local-model' },
];

const AI_ALLOWED_ORIGINS = [
  'http://localhost:11434', 'https://localhost:11434',
  'http://localhost:1234', 'https://localhost:1234',
  'http://localhost:8000', 'https://localhost:8000',
  'http://127.0.0.1:11434', 'https://127.0.0.1:11434',
  'http://127.0.0.1:1234', 'https://127.0.0.1:1234',
  'http://127.0.0.1:8000', 'https://127.0.0.1:8000',
  'https://api.openai.com', 'https://api.deepseek.com', 'https://openrouter.ai',
  'https://api.groq.com', 'https://api.mistral.ai', 'https://api.together.xyz',
  'https://open.bigmodel.cn', 'https://dashscope.aliyuncs.com',
  'https://oai.endpoints.kepler.ai.cloud.ovh.net',
];

const AI_STYLES = [
  { id: 'default', label: 'Обычный', instruction: '' },
  { id: 'concise', label: 'Кратко', instruction: 'Отвечай кратко и по существу: 1–3 коротких предложения, без вступлений и повторов.' },
  { id: 'detailed', label: 'Подробно', instruction: 'Отвечай подробно и структурированно: раскрой суть, приведи примеры и важные детали.' },
  { id: 'bullets', label: 'По пунктам', instruction: 'Оформляй ответ списком коротких пунктов с маркерами; каждый пункт — одна законченная мысль.' },
  { id: 'business', label: 'Деловой', instruction: 'Отвечай в официально-деловом тоне: чётко, нейтрально, без разговорных выражений и эмодзи.' },
  { id: 'friendly', label: 'Дружелюбный', instruction: 'Отвечай тепло и дружелюбно, простым языком, с лёгкой поддержкой собеседника.' },
];

function aiProviderByCode(code) {
  return AI_PROVIDERS.find((item) => item.code === code) || AI_PROVIDERS[0];
}

function aiSystemPrompt() {
  const provider = aiProviderByCode(state.aiSettings.provider);
  const model = String(state.aiSettings.model || '').trim() || '—';
  return 'Ты — ассистент внутри SecureChat, защищённого мессенджера со сквозным шифрованием. ' +
    'Отвечай кратко и по делу. Если пользователь пишет по-русски, отвечай по-русски. ' +
    'Не запрашивай приватные ключи и пароли. Никогда не называй себя другой моделью (GLM, GPT, Claude и т.д.): ' +
    'ты ассистент SecureChat. Ответы ассистента в истории переписки могли быть созданы другой моделью — ' +
    'не считай их описанием своей личности. Если тебя спрашивают, какая модель используется, ответь честно ' +
    'на основе имени модели в системной инструкции.\nТекущая модель: ' + provider.display + ' / ' + model + '.';
}

function aiAllowedBaseUrl(baseUrl) {
  let parsed;
  try { parsed = new URL(String(baseUrl || '')); } catch { return false; }
  if (!/^https?:$/.test(parsed.protocol)) return false;
  return AI_ALLOWED_ORIGINS.includes(parsed.origin);
}

function aiNormalizeApiKey(raw) {
  return String(raw || '')
    .replace(/[\uFEFF\u200B\u200C\u200D\u2060]/g, '')
    .replace(/[\r\n\t]+/g, '')
    .trim();
}

function aiApiKeyError(key) {
  if (!key) return '';
  if (/[^\x20-\x7E]/.test(key)) {
    return 'API-ключ содержит недопустимые символы (не ASCII). Скопируйте ключ заново из кабинета провайдера без пробелов и лишних символов.';
  }
  return '';
}

function aiFetchErrorText(err) {
  const raw = err && err.message ? err.message : '';
  if (err && err.name === 'TypeError' && /ByteString|Failed to fetch/i.test(raw)) {
    return 'Не удалось выполнить запрос: проверьте API-ключ (только ASCII) и настройки CORS у провайдера.';
  }
  return raw || 'Не удалось выполнить запрос к провайдеру.';
}

function aiAppendInline(parent, text) {
  const value = String(text || '');
  const re = /(\*\*[^*\n]+\*\*|\*[^*\n]+\*|`[^`\n]+`|~~[^~\n]+~~|\[[^\]]+\]\(https?:\/\/[^\s)]+\))/g;
  let last = 0;
  let match;
  while ((match = re.exec(value))) {
    if (match.index > last) parent.appendChild(document.createTextNode(value.slice(last, match.index)));
    const token = match[0];
    if (token.startsWith('**') && token.endsWith('**')) {
      const strong = document.createElement('strong');
      strong.textContent = token.slice(2, -2);
      parent.appendChild(strong);
    } else if (token.startsWith('~~') && token.endsWith('~~')) {
      const del = document.createElement('del');
      del.textContent = token.slice(2, -2);
      parent.appendChild(del);
    } else if (token.startsWith('`') && token.endsWith('`')) {
      const code = document.createElement('code');
      code.textContent = token.slice(1, -1);
      parent.appendChild(code);
    } else if (token.startsWith('*') && token.endsWith('*')) {
      const em = document.createElement('em');
      em.textContent = token.slice(1, -1);
      parent.appendChild(em);
    } else if (token.startsWith('[')) {
      const linkMatch = token.match(/^\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)$/);
      if (linkMatch) {
        const anchor = document.createElement('a');
        anchor.href = safeHttpUrl(linkMatch[2]);
        anchor.target = '_blank';
        anchor.rel = 'noopener noreferrer';
        anchor.textContent = linkMatch[1];
        parent.appendChild(anchor);
      } else {
        parent.appendChild(document.createTextNode(token));
      }
    }
    last = match.index + token.length;
  }
  if (last < value.length) parent.appendChild(document.createTextNode(value.slice(last)));
}

function aiRenderMarkdownInto(container, text) {
  container.textContent = '';
  const raw = String(text || '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
  const parts = raw.split(/```/);
  parts.forEach((part, index) => {
    if (index % 2 === 1) {
      const pre = document.createElement('pre');
      const code = document.createElement('code');
      code.textContent = part.replace(/^[^\n]*\n/, '');
      pre.appendChild(code);
      container.appendChild(pre);
      return;
    }
    let list = null;
    const closeList = () => { list = null; };
    for (const line of part.split('\n')) {
      const trimmed = line.trim();
      const heading = trimmed.match(/^(#{1,6})\s+(.+)$/);
      const bullet = line.match(/^\s*[-*+]\s+(.+)$/);
      const ordered = line.match(/^\s*\d+[\.)]\s+(.+)$/);
      const quote = trimmed.match(/^>\s?(.*)$/);
      if (heading) {
        closeList();
        const level = Math.min(6, heading[1].length);
        const node = document.createElement('h' + level);
        aiAppendInline(node, heading[2]);
        container.appendChild(node);
      } else if (bullet || ordered) {
        if (!list) {
          list = document.createElement('ul');
          container.appendChild(list);
        }
        const li = document.createElement('li');
        aiAppendInline(li, (bullet || ordered)[1]);
        list.appendChild(li);
      } else if (quote) {
        closeList();
        const blockquote = document.createElement('blockquote');
        aiAppendInline(blockquote, quote[1]);
        container.appendChild(blockquote);
      } else if (!trimmed) {
        closeList();
      } else {
        closeList();
        const p = document.createElement('p');
        aiAppendInline(p, line);
        container.appendChild(p);
      }
    }
    closeList();
  });
}

function aiEnsureSession(createIfEmpty = true) {
  if (!Array.isArray(state.aiSessions)) state.aiSessions = [];
  let session = state.aiSessions.find((item) => item.id === state.aiActiveId);
  if (session) return session;
  if (state.aiSessions.length > 0) {
    state.aiSessions.sort((a, b) => (b.updatedAt || 0) - (a.updatedAt || 0));
    state.aiActiveId = state.aiSessions[0].id;
    return state.aiSessions[0];
  }
  if (!createIfEmpty) return null;
  return aiCreateSession();
}

function aiCreateSession() {
  const session = {
    id: SC.newId(),
    title: 'Новый чат',
    isFavorite: false,
    style: String(state.aiSettings.style || 'default'),
    model: '',
    updatedAt: Date.now(),
    messages: [],
  };
  state.aiSessions.unshift(session);
  if (state.aiSessions.length > 40) state.aiSessions = state.aiSessions.slice(0, 40);
  state.aiActiveId = session.id;
  aiSaveSessions();
  renderAiSessions();
  renderAiMessages();
  return session;
}

function aiSaveSessions() {
  saveCacheSoon();
}

function aiTouchSession(session) {
  session.updatedAt = Date.now();
  aiSaveSessions();
}

function renderAiSessions() {
  const list = $('aiSessionsList');
  if (!list) return;
  list.textContent = '';
  const query = String(state.aiSearch || '').trim().toLowerCase();
  const sessions = (state.aiSessions || []).slice().sort((a, b) =>
    (Number(b.isFavorite) - Number(a.isFavorite)) || ((b.updatedAt || 0) - (a.updatedAt || 0)))
    .filter((item) => !query || String(item.title || '').toLowerCase().includes(query));
  if (sessions.length === 0) {
    list.appendChild(makeElement('div', 'settings-hint', query ? 'Чаты не найдены.' : 'Пока нет AI-чатов.'));
    return;
  }
  for (const session of sessions) {
    const button = makeElement('div', 'ai-session' + (session.id === state.aiActiveId ? ' active' : ''));
    const main = makeElement('div', 'ai-session-main');
    const title = makeElement('div', 'ai-session-title',
      (session.isFavorite ? '★ ' : '') + (session.title || 'Новый чат'));
    main.appendChild(title);
    main.appendChild(makeElement('div', 'ai-session-meta',
      formatDateTime(session.updatedAt) + ' · ' + (session.messages || []).length + ' сообщ.'));
    button.appendChild(main);
    const fav = makeElement('button', 'ai-session-del' + (session.isFavorite ? ' ai-session-fav' : ''), '★');
    fav.type = 'button';
    fav.title = session.isFavorite ? 'Убрать из избранного' : 'В избранное';
    fav.addEventListener('click', (event) => {
      event.stopPropagation();
      session.isFavorite = !session.isFavorite;
      aiTouchSession(session);
      renderAiSessions();
    });
    button.appendChild(fav);
    const del = makeElement('button', 'ai-session-del', '✕');
    del.type = 'button';
    del.title = 'Удалить чат';
    del.addEventListener('click', (event) => {
      event.stopPropagation();
      if (!window.confirm('Удалить этот AI-чат?')) return;
      state.aiSessions = state.aiSessions.filter((item) => item.id !== session.id);
      if (state.aiActiveId === session.id) state.aiActiveId = '';
      aiSaveSessions();
      renderAiSessions();
      renderAiMessages();
    });
    button.appendChild(del);
    button.addEventListener('click', () => {
      state.aiActiveId = session.id;
      renderAiSessions();
      renderAiMessages();
      $('aiShell').classList.remove('sidebar-open');
    });
    list.appendChild(button);
  }
}

function aiMessageElement(msg, session, index, isLastAssistant) {
  const box = makeElement('div', 'ai-msg ' + msg.role);
  if (msg.role === 'assistant') {
    if (msg.reasoning) {
      const details = makeElement('details', 'ai-reasoning');
      details.appendChild(makeElement('summary', null, '💭 Глубокое размышление'));
      details.appendChild(makeElement('div', 'ai-reasoning-body', msg.reasoning));
      box.appendChild(details);
    }
    const body = makeElement('div', 'ai-md');
    aiRenderMarkdownInto(body, msg.content);
    box.appendChild(body);
    const actions = makeElement('div', 'ai-msg-actions');
    const copy = makeElement('button', 'ai-msg-action', '⧉ Копировать');
    copy.type = 'button';
    copy.addEventListener('click', () => { copyMessageText({ text: msg.content }).catch(() => {}); });
    actions.appendChild(copy);
    if (isLastAssistant) {
      const retry = makeElement('button', 'ai-msg-action', '↻ Повторить');
      retry.type = 'button';
      retry.addEventListener('click', () => { aiRetryLast().catch(() => {}); });
      actions.appendChild(retry);
    }
    box.appendChild(actions);
  } else {
    box.appendChild(makeElement('div', 'ai-msg-role', 'Вы'));
    box.appendChild(makeElement('div', null, msg.content));
    const actions = makeElement('div', 'ai-msg-actions');
    const edit = makeElement('button', 'ai-msg-action', '✎ Изменить');
    edit.type = 'button';
    edit.addEventListener('click', () => aiEditUserMessage(session, index));
    actions.appendChild(edit);
    box.appendChild(actions);
  }
  return box;
}

function renderAiMessages() {
  const container = $('aiMessages');
  if (!container) return;
  container.textContent = '';
  const session = aiEnsureSession(false);
  $('aiChatTitle').textContent = session ? (session.title || 'Новый чат') : 'Новый чат';
  const style = AI_STYLES.find((item) => item.id === (session && session.style)) || AI_STYLES[0];
  $('aiStyleSelect').value = style.id;
  const provider = aiProviderByCode(state.aiSettings.provider);
  const meta = [provider.display, state.aiSettings.model || provider.defaultModel, style.label];
  if (!state.cacheKey) meta.push('без сохранения (QR)');
  $('aiChatMeta').textContent = meta.join(' · ');
  $('aiFooterHint').textContent = state.cacheKey
    ? 'Запросы идут напрямую к провайдеру, минуя сервер сообщений. Ключ и история хранятся в зашифрованном кэше этого браузера.'
    : 'Вход по QR: ключ и история AI-чатов живут только в памяти вкладки и исчезнут после закрытия.';
  if (!session || (session.messages || []).length === 0) {
    const empty = makeElement('div', 'ai-empty');
    empty.appendChild(makeElement('div', 'empty-mark', '🤖'));
    empty.appendChild(makeElement('h2', null, 'AI-ассистент'));
    empty.appendChild(makeElement('p', null, 'Задайте вопрос или выберите локальную модель в настройках. История и ключи остаются на этом устройстве.'));
    container.appendChild(empty);
    return;
  }
  const messages = session.messages || [];
  const lastAssistantIndex = messages.map((m) => m.role).lastIndexOf('assistant');
  messages.forEach((msg, index) => {
    container.appendChild(aiMessageElement(msg, session, index, index === lastAssistantIndex && !state.aiStream));
  });
  if (state.aiStream && state.aiStream.sessionId === session.id) {
    const box = makeElement('div', 'ai-msg assistant');
    box.id = 'aiStreamingBubble';
    const reasoning = makeElement('details', 'ai-reasoning');
    reasoning.id = 'aiStreamReasoning';
    reasoning.hidden = !state.aiStream.reasoning;
    reasoning.appendChild(makeElement('summary', null, '💭 Глубокое размышление'));
    reasoning.appendChild(makeElement('div', 'ai-reasoning-body', state.aiStream.reasoning || ''));
    box.appendChild(reasoning);
    const body = makeElement('div', 'ai-md');
    body.id = 'aiStreamContent';
    aiRenderMarkdownInto(body, state.aiStream.content);
    box.appendChild(body);
    container.appendChild(box);
  }
  requestAnimationFrame(() => { container.scrollTop = container.scrollHeight; });
}

function updateAiStreamingDom() {
  const body = $('aiStreamContent');
  if (body && state.aiStream) aiRenderMarkdownInto(body, state.aiStream.content);
  const reasoningBox = $('aiStreamReasoning');
  if (reasoningBox && state.aiStream) {
    reasoningBox.hidden = !state.aiStream.reasoning;
    const text = reasoningBox.querySelector('.ai-reasoning-body');
    if (text) text.textContent = state.aiStream.reasoning;
  }
  const container = $('aiMessages');
  if (container) container.scrollTop = container.scrollHeight;
}

function openAiChat() {
  if (!state.user) return;
  aiFillStyleSelect();
  aiEnsureSession(true);
  $('aiOverlay').hidden = false;
  renderAiSessions();
  renderAiMessages();
  setTimeout(() => { try { $('aiInput').focus({ preventScroll: true }); } catch { /* ignore */ } }, 40);
}

function closeAiChat() {
  if (state.aiBusy) {
    showToast('Дождитесь завершения ответа или нажмите «■».', '', 1800);
    return;
  }
  $('aiOverlay').hidden = true;
  $('aiShell').classList.remove('sidebar-open');
}

function aiFillStyleSelect() {
  const select = $('aiStyleSelect');
  if (!select) return;
  select.textContent = '';
  for (const style of AI_STYLES) {
    const option = document.createElement('option');
    option.value = style.id;
    option.textContent = style.label;
    select.appendChild(option);
  }
}

function aiAbortGeneration() {
  if (state.aiAbort) {
    try { state.aiAbort.abort(); } catch { /* ignore */ }
  }
}

async function aiGenerate(session, retry = false) {
  if (state.aiBusy) return;
  const input = $('aiInput');
  const text = input.value.trim();
  if (!retry && !text) return;
  if (retry) {
    const messages = session.messages || [];
    if (messages.length === 0 || messages[messages.length - 1].role !== 'assistant') {
      showToast('Повторять можно только последний ответ ассистента.', 'error', 2200);
      return;
    }
    messages.pop();
    if (messages.length === 0 || messages[messages.length - 1].role !== 'user') {
      showToast('Нет сообщения для повтора.', 'error', 2000);
      return;
    }
  }
  const settings = state.aiSettings;
  const provider = aiProviderByCode(settings.provider);
  if (!aiAllowedBaseUrl(settings.baseUrl)) {
    showToast('Адрес API не разрешён политикой безопасности (CSP). Выберите доступный провайдер.', 'error', 4200);
    openAiSettings();
    return;
  }
  if (provider.needsKey && !settings.apiKey) {
    showToast('Сначала задайте API-ключ в настройках ИИ.', 'error', 3200);
    openAiSettings();
    return;
  }
  const keyError = aiApiKeyError(settings.apiKey);
  if (keyError) {
    showToast('API-ключ содержит недопустимые символы. Обновите его в настройках ИИ.', 'error', 4200);
    openAiSettings();
    return;
  }
  if (!retry) {
    session.messages.push({ role: 'user', content: text, reasoning: '', sentAt: Date.now() });
    input.value = '';
    autoResizeAiInput();
    if (session.title === 'Новый чат') session.title = text.replace(/\s+/g, ' ').slice(0, 48);
  }
  const style = AI_STYLES.find((item) => item.id === session.style) || AI_STYLES[0];
  const system = aiSystemPrompt() + (style.instruction ? '\nСтиль ответа: ' + style.instruction : '');
  const apiMessages = [{ role: 'system', content: system }];
  for (const msg of session.messages.slice(-30)) {
    apiMessages.push({ role: msg.role, content: msg.content });
  }
  state.aiBusy = true;
  const controller = new AbortController();
  state.aiAbort = controller;
  state.aiStream = { sessionId: session.id, content: '', reasoning: '', lastRender: 0 };
  $('aiSendBtn').disabled = true;
  $('aiStopBtn').hidden = false;
  renderAiMessages();
  let content = '';
  let reasoning = '';
  try {
    const response = await fetch(String(settings.baseUrl).replace(/\/+$/, '') + '/chat/completions', {
      method: 'POST',
      headers: Object.assign({ 'Content-Type': 'application/json' },
        settings.apiKey ? { Authorization: 'Bearer ' + settings.apiKey } : {}),
      body: JSON.stringify({
        model: settings.model || provider.defaultModel,
        messages: apiMessages,
        stream: true,
        temperature: 0.6,
      }),
      signal: controller.signal,
      cache: 'no-store',
      credentials: 'omit',
    });
    if (!response.ok) {
      const preview = (await response.text()).slice(0, 260);
      throw new Error(`API ${response.status}: ${preview}`);
    }
    const contentType = String(response.headers.get('content-type') || '');
    if (contentType.includes('text/event-stream') || response.body) {
      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = '';
      while (true) {
        const { done, value } = await reader.read();
        if (done) break;
        buffer += decoder.decode(value, { stream: true });
        const lines = buffer.split('\n');
        buffer = lines.pop() || '';
        for (const line of lines) {
          const trimmed = line.trim();
          if (!trimmed.startsWith('data:')) continue;
          const data = trimmed.slice(5).trim();
          if (!data || data === '[DONE]') continue;
          let parsed;
          try { parsed = JSON.parse(data); } catch { continue; }
          const delta = parsed.choices && parsed.choices[0] && (parsed.choices[0].delta || parsed.choices[0].message);
          if (!delta) continue;
          if (typeof delta.content === 'string') content += delta.content;
          if (typeof delta.reasoning_content === 'string') reasoning += delta.reasoning_content;
          else if (typeof delta.reasoning === 'string') reasoning += delta.reasoning;
          state.aiStream.content = content;
          state.aiStream.reasoning = reasoning;
          const now = Date.now();
          if (now - state.aiStream.lastRender > 110) {
            state.aiStream.lastRender = now;
            updateAiStreamingDom();
          }
        }
      }
    } else {
      const data = await response.json();
      const message = data.choices && data.choices[0] && data.choices[0].message;
      content = String((message && message.content) || '');
      reasoning = String((message && (message.reasoning_content || message.reasoning)) || '');
    }
    if (!content.trim() && !reasoning.trim()) {
      throw new Error('Провайдер вернул пустой ответ.');
    }
    session.messages.push({ role: 'assistant', content: content.trim(), reasoning: reasoning.trim(), sentAt: Date.now() });
    aiTouchSession(session);
  } catch (err) {
    if (err && err.name === 'AbortError') {
      if (content.trim() || reasoning.trim()) {
        session.messages.push({ role: 'assistant', content: content.trim(), reasoning: reasoning.trim(), sentAt: Date.now() });
        aiTouchSession(session);
      }
    } else {
      const message = aiFetchErrorText(err);
      session.messages.push({
        role: 'assistant',
        content: '⚠ ' + message + '\n\nПроверьте адрес API, ключ, модель и доступ к провайдеру.',
        reasoning: reasoning.trim(),
        sentAt: Date.now(),
      });
      aiTouchSession(session);
      showToast('Ошибка запроса к ИИ', 'error', 3200);
    }
  } finally {
    state.aiStream = null;
    state.aiBusy = false;
    state.aiAbort = null;
    $('aiSendBtn').disabled = false;
    $('aiStopBtn').hidden = true;
    renderAiSessions();
    renderAiMessages();
    aiSaveSessions();
  }
}

function aiRetryLast() {
  if (state.aiBusy) return;
  const session = aiEnsureSession(false);
  if (!session) return;
  aiGenerate(session, true).catch(() => {});
}

function aiStopGeneration() {
  if (state.aiBusy) aiAbortGeneration();
}

function aiEditUserMessage(session, index) {
  if (state.aiBusy || !session) return;
  const msg = (session.messages || [])[index];
  if (!msg || msg.role !== 'user') return;
  $('aiInput').value = msg.content;
  session.messages = session.messages.slice(0, index);
  aiTouchSession(session);
  renderAiMessages();
  try { $('aiInput').focus({ preventScroll: true }); } catch { /* ignore */ }
}

function aiExportSession() {
  const session = aiEnsureSession(false);
  if (!session || !session.messages.length) {
    showToast('Нечего экспортировать.', 'error', 1800);
    return;
  }
  const md = ['# ' + (session.title || 'AI-чат'), ''];
  for (const msg of session.messages) {
    md.push('## ' + (msg.role === 'user' ? 'Вы' : 'Ассистент'), '', msg.content, '');
    if (msg.reasoning) md.push('> Размышление: ' + msg.reasoning.replace(/\n/g, ' '), '');
  }
  const url = URL.createObjectURL(new Blob([md.join('\n')], { type: 'text/markdown;charset=utf-8' }));
  const anchor = document.createElement('a');
  anchor.href = safeMediaUrl(url);
  anchor.download = 'ai-chat-' + session.id.slice(0, 8) + '.md';
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  setTimeout(() => { try { URL.revokeObjectURL(url); } catch { /* ignore */ } }, 10000);
}

function autoResizeAiInput() {
  const input = $('aiInput');
  if (!input) return;
  input.style.height = '0px';
  input.style.height = Math.min(Math.max(input.scrollHeight, 42), 160) + 'px';
}

function aiFillProviderSelect(selectedCode) {
  const select = $('aiProviderSelect');
  if (!select) return;
  select.textContent = '';
  for (const provider of AI_PROVIDERS) {
    const option = document.createElement('option');
    option.value = provider.code;
    option.textContent = provider.display;
    select.appendChild(option);
  }
  select.value = selectedCode || state.aiSettings.provider || 'ollama';
}

function openAiSettings() {
  const settings = state.aiSettings;
  aiFillProviderSelect(settings.provider);
  $('aiBaseUrlInput').value = settings.baseUrl || '';
  $('aiApiKeyInput').value = aiNormalizeApiKey(settings.apiKey);
  $('aiApiKeyInput').type = 'password';
  $('aiKeyToggle').textContent = 'Показать';
  $('aiModelInput').value = settings.model || aiProviderByCode(settings.provider).defaultModel;
  $('aiModelsList').hidden = true;
  $('aiModelsList').textContent = '';
  $('aiSettingsStatus').textContent = '';
  $('aiSettingsStatus').className = 'settings-status';
  $('aiSettingsOverlay').hidden = false;
}

function closeAiSettings() {
  $('aiSettingsOverlay').hidden = true;
}

function saveAiSettings() {
  const providerCode = $('aiProviderSelect').value;
  const provider = aiProviderByCode(providerCode);
  const baseUrl = $('aiBaseUrlInput').value.trim().replace(/\/+$/, '');
  const model = $('aiModelInput').value.trim() || provider.defaultModel;
  const status = $('aiSettingsStatus');
  if (!aiAllowedBaseUrl(baseUrl)) {
    status.className = 'settings-status error';
    status.textContent = 'Этот адрес не разрешён CSP веб-клиента. Выберите доступный провайдер или локальный адрес.';
    return;
  }
  const keyInput = aiNormalizeApiKey($('aiApiKeyInput').value);
  const keyError = aiApiKeyError(keyInput);
  if (keyError) {
    status.className = 'settings-status error';
    status.textContent = keyError;
    return;
  }
  state.aiSettings = {
    provider: provider.code,
    baseUrl,
    apiKey: keyInput || aiNormalizeApiKey(state.aiSettings.apiKey),
    model,
    style: state.aiSettings.style || 'default',
  };
  aiSaveSessions();
  closeAiSettings();
  renderAiMessages();
  showToast('Настройки ИИ сохранены', 'ok', 1800);
}

function clearAiApiKey() {
  $('aiApiKeyInput').value = '';
  state.aiSettings.apiKey = '';
  aiSaveSessions();
  $('aiSettingsStatus').className = 'settings-status';
  $('aiSettingsStatus').textContent = 'Ключ удалён из локального кэша.';
}

async function loadAiModels() {
  const baseUrl = $('aiBaseUrlInput').value.trim().replace(/\/+$/, '');
  const status = $('aiSettingsStatus');
  if (!aiAllowedBaseUrl(baseUrl)) {
    status.className = 'settings-status error';
    status.textContent = 'Адрес не разрешён CSP.';
    return;
  }
  const key = aiNormalizeApiKey($('aiApiKeyInput').value || state.aiSettings.apiKey);
  const provider = aiProviderByCode($('aiProviderSelect').value);
  if (provider.needsKey && !key) {
    status.className = 'settings-status error';
    status.textContent = 'Укажите API-ключ.';
    return;
  }
  const keyError = aiApiKeyError(key);
  if (keyError) {
    status.className = 'settings-status error';
    status.textContent = keyError;
    return;
  }
  status.className = 'settings-status';
  status.textContent = 'Загрузка моделей…';
  try {
    const response = await fetch(baseUrl + '/models', {
      headers: key ? { Authorization: 'Bearer ' + key } : {},
      cache: 'no-store',
      credentials: 'omit',
    });
    if (!response.ok) throw new Error(`API ${response.status}`);
    const data = await response.json();
    const models = Array.isArray(data && data.data)
      ? data.data.map((item) => String(item && item.id || '')).filter(Boolean).slice(0, 60)
      : [];
    const list = $('aiModelsList');
    list.textContent = '';
    list.hidden = models.length === 0;
    for (const model of models) {
      const button = makeElement('button', 'ai-model-chip', model);
      button.type = 'button';
      button.addEventListener('click', () => { $('aiModelInput').value = model; });
      list.appendChild(button);
    }
    status.textContent = models.length ? `Найдено моделей: ${models.length}` : 'Список моделей пуст.';
  } catch (err) {
    status.className = 'settings-status error';
    status.textContent = aiFetchErrorText(err);
  }
}

function askAiAboutMessage(conv, msg) {
  if (!msg || !state.user) return;
  const text = String(msg.rawText || msg.text || msg.caption || (msg.media && msg.media.fileName) || '').trim();
  if (!text) return;
  const session = aiCreateSession();
  const who = msg.outgoing ? 'Вы' : '@' + (conv && conv.profile ? conv.profile.username : 'собеседник');
  const prompt = `Объясни и, если нужно, переведи сообщение из чата (${who}):\n\n${text.slice(0, 2000)}`;
  $('aiInput').value = prompt;
  autoResizeAiInput();
  openAiChat();
}

// ---------- Звонки (личные WebRTC) ----------
function callUpdateControls(conv) {
  const show = !!(conv && !state.activeSpaceId && !isSelfConversation(conv) &&
    !state.blocked.has(conv.key) && state.hub &&
    state.hub.state === signalR.HubConnectionState.Connected && !state.call.active && !state.call.incoming);
  for (const id of ['callAudioBtn', 'callVideoBtn']) {
    const button = $(id);
    if (button) button.hidden = !show || !!state.busy;
  }
  const space = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
  const showSpaceCalls = !!(space && space.callsEnabled !== false && state.hub &&
    state.hub.state === signalR.HubConnectionState.Connected && !state.call.active && !state.call.incoming);
  for (const id of ['spaceCallBtn', 'spaceCallLinkBtn']) {
    const button = $(id);
    if (button) button.hidden = !showSpaceCalls || !!state.busy;
  }
}

async function callSendSignal(targetUserId, payload) {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) return false;
  try {
    return await state.hub.invoke('SendCallSignal', targetUserId, JSON.stringify(payload));
  } catch (err) {
    console.error('call signal send failed', err && err.message ? err.message : err);
    return false;
  }
}

function callRing(active) {
  clearInterval(state.call.ringTimer);
  state.call.ringTimer = null;
  if (!active) return;
  const beep = () => {
    try {
      const AudioCtor = window.AudioContext || window.webkitAudioContext;
      if (!AudioCtor) return;
      if (!state.call.audioCtx) state.call.audioCtx = new AudioCtor();
      const ctx = state.call.audioCtx;
      if (ctx.state === 'suspended') ctx.resume().catch(() => {});
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = 'sine';
      osc.frequency.value = 440;
      gain.gain.setValueAtTime(0.0001, ctx.currentTime);
      gain.gain.exponentialRampToValueAtTime(0.06, ctx.currentTime + 0.04);
      gain.gain.exponentialRampToValueAtTime(0.0001, ctx.currentTime + 0.45);
      osc.connect(gain);
      gain.connect(ctx.destination);
      osc.start();
      osc.stop(ctx.currentTime + 0.48);
    } catch { /* автозапуск звука может требовать жест */ }
  };
  beep();
  state.call.ringTimer = setInterval(beep, 2200);
}

function callLogEntry(callId) {
  return (state.callLogs || []).find((item) => item.callId === callId) || null;
}

function callLogAdd(entry) {
  state.callLogs = [entry].concat((state.callLogs || []).filter((item) => item.callId !== entry.callId)).slice(0, 100);
  saveCacheSoon();
  updateCallLogBadge();
}

function callLogFinish(callId, outcome) {
  const entry = callLogEntry(callId);
  if (entry) entry.isGroup = !!(state.call.active && state.call.active.isGroup) || !!entry.isGroup;
  if (!entry) return;
  entry.outcome = outcome;
  if (!entry.endedAt) entry.endedAt = Date.now();
  entry.durationSec = Math.max(0, Math.round(((entry.endedAt || Date.now()) - entry.startedAt) / 1000));
  saveCacheSoon();
  updateCallLogBadge();
}

function updateCallLogBadge() {
  const button = $('callLogBtn');
  if (!button) return;
  const missed = (state.callLogs || []).filter((item) => item.outcome === 'missed').length;
  button.textContent = missed > 0 ? '📞 ' + missed : '📞';
  button.title = missed > 0 ? `Журнал звонков · пропущено: ${missed}` : 'Журнал звонков';
}

function callLogLabel(outcome) {
  return {
    completed: 'Завершён',
    missed: 'Пропущен',
    declined: 'Отклонён',
    busy: 'Занят',
    no_answer: 'Нет ответа',
    cancelled: 'Отменён',
    failed: 'Ошибка соединения',
    active: 'Идёт звонок',
  }[outcome] || outcome;
}

function openCallLog() {
  const list = $('callLogList');
  list.textContent = '';
  const logs = (state.callLogs || []).slice().sort((a, b) => (b.startedAt || 0) - (a.startedAt || 0));
  if (logs.length === 0) {
    list.appendChild(makeElement('div', 'call-log-empty', 'Звонков пока нет.'));
  } else {
    for (const item of logs) {
      const row = makeElement('div', 'call-log-item');
      const missed = item.outcome === 'missed' || item.outcome === 'declined' || item.outcome === 'failed';
      const icon = makeElement('div', 'call-log-icon' + (missed ? ' missed' : ''),
        item.isGroup ? '👥' : (item.video ? '📹' : '📞'));
      row.appendChild(icon);
      const main = makeElement('div', 'call-log-main');
      main.appendChild(makeElement('div', 'call-log-title',
        (item.direction === 'in' ? '↙ ' : '↗ ') + (item.isGroup ? item.peerUsername : '@' + item.peerUsername)));
      const parts = [
        item.isGroup ? 'Групповой' : (item.direction === 'in' ? 'Входящий' : 'Исходящий'),
        callLogLabel(item.outcome),
        formatDateTime(item.startedAt),
      ];
      if (item.durationSec > 0) parts.push(formatRecordTime(item.durationSec * 1000));
      main.appendChild(makeElement('div', 'call-log-meta', parts.join(' · ')));
      row.appendChild(main);
      list.appendChild(row);
    }
  }
  $('callLogOverlay').hidden = false;
}

function closeCallLog() {
  $('callLogOverlay').hidden = true;
}

function callFormatTimer(seconds) {
  const total = Math.max(0, Math.floor(seconds));
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const secs = total % 60;
  if (hours > 0) return `${hours}:${String(minutes).padStart(2, '0')}:${String(secs).padStart(2, '0')}`;
  return `${String(minutes).padStart(2, '0')}:${String(secs).padStart(2, '0')}`;
}

function callUpdateStageMode() {
  const stage = $('callStage');
  if (!stage) return;
  const active = state.call.active;
  const isGroup = !!(active && active.isGroup);
  const isVideo = !!(active && active.video);
  const isVoice = !!(active && !isGroup && !isVideo);
  stage.classList.toggle('is-voice', isVoice);
  stage.classList.toggle('is-video', !!(active && isVideo && !isGroup));
  stage.classList.toggle('is-group', isGroup);
  const kind = $('callKind');
  if (kind) kind.textContent = isGroup ? 'Групповой звонок' : isVideo ? 'Видеозвонок' : 'Аудиозвонок';
  const localWrap = $('callLocalWrap');
  const showLocal = !!(active && isVideo && !isGroup && state.call.localStream);
  if (localWrap) localWrap.hidden = !showLocal;
  const localOff = $('callLocalOff');
  if (localOff) localOff.hidden = !state.call.camOff;
  const muteBtn = $('callMuteBtn');
  if (muteBtn) {
    muteBtn.setAttribute('aria-pressed', String(!!state.call.muted));
    const label = state.call.muted ? 'Включить микрофон' : 'Выключить микрофон';
    muteBtn.title = label;
    muteBtn.setAttribute('aria-label', label);
  }
  const camBtn = $('callCamBtn');
  if (camBtn) {
    camBtn.hidden = !(active && isVideo);
    camBtn.setAttribute('aria-pressed', String(!!state.call.camOff));
    const label = state.call.camOff ? 'Включить камеру' : 'Выключить камеру';
    camBtn.title = label;
    camBtn.setAttribute('aria-label', label);
  }
  const screenBtn = $('callScreenBtn');
  if (screenBtn) screenBtn.hidden = !(active && isVideo);
  const chatBtn = $('callChatBtn');
  const canChat = !!(active && !isGroup && !active.isLink);
  if (chatBtn) chatBtn.hidden = !canChat;
  if (!canChat && $('callChatPanel') && !$('callChatPanel').hidden) callToggleCallChat(false);
}

// ---------- Отдельный эфемерный чат во время звонка ----------
const CALL_CHAT_MAX_MESSAGES = 200;

function callChatResizeInput() {
  const input = $('callChatInput');
  if (!input) return;
  input.style.height = '0px';
  input.style.height = Math.min(Math.max(input.scrollHeight, 40), 112) + 'px';
}

function callToggleCallChat(open) {
  const panel = $('callChatPanel');
  const button = $('callChatBtn');
  const stage = $('callStage');
  if (!panel || !button) return;
  const active = state.call.active;
  const canChat = !!(active && !active.isGroup && !active.isLink);
  const show = typeof open === 'boolean' ? open : panel.hidden;
  if (show && !canChat) return;
  panel.hidden = !show;
  button.classList.toggle('active', show);
  button.setAttribute('aria-expanded', String(show));
  if (stage) stage.classList.toggle('chat-open', show);
  if (show) {
    callToggleReactionPicker(false);
    state.call.chatUnread = 0;
    button.classList.remove('has-unread');
    renderCallChat();
    setTimeout(() => { try { $('callChatInput').focus({ preventScroll: true }); } catch { /* ignore */ } }, 40);
  } else {
    try { $('callChatInput').blur(); } catch { /* ignore */ }
  }
}

function renderCallChat() {
  const panel = $('callChatPanel');
  if (!panel || panel.hidden) return;
  const active = state.call.active;
  if (!active || active.isGroup || active.isLink) {
    callToggleCallChat(false);
    return;
  }
  const peer = $('callChatPeer');
  if (peer) peer.textContent = '@' + active.peerUsername;
  const list = $('callChatMessages');
  if (!list) return;
  const messages = Array.isArray(active.chatMessages) ? active.chatMessages : [];
  list.textContent = '';
  if (messages.length === 0) {
    list.appendChild(makeElement('div', 'call-chat-empty',
      'Сообщений пока нет. Это отдельный чат звонка: сообщения видны только участникам и удаляются после завершения звонка.'));
    return;
  }
  for (const msg of messages.slice(-CALL_CHAT_MAX_MESSAGES)) {
    const bubble = makeElement('div', 'call-chat-msg ' + (msg.outgoing ? 'out' : 'in'));
    bubble.appendChild(makeElement('span', null, String(msg.text || '')));
    bubble.appendChild(makeElement('span', 'call-chat-msg-meta', formatMsgTime(msg.sentAt)));
    list.appendChild(bubble);
  }
  list.scrollTop = list.scrollHeight;
}

function refreshCallChatIfOpen() {
  const panel = $('callChatPanel');
  if (panel && !panel.hidden) renderCallChat();
}

async function callDecryptChatEnvelope(envelope, fromUsername) {
  if (!envelope || typeof envelope !== 'object' || !state.identity || !state.user) return '';
  let profile = state.profiles.get(keyOf(fromUsername));
  if (!profile || !profile.signingPublicKey) {
    try { profile = await fetchProfile(fromUsername); } catch { profile = null; }
  }
  if (!profile || !profile.signingPublicKey) return '';
  if (envelope.senderId && profile.id && envelope.senderId !== profile.id) return '';
  if (envelope.recipientId && envelope.recipientId !== state.user.id) return '';
  try {
    const payload = await SC.decryptEnvelope(envelope, state.identity, profile.signingPublicKey);
    const text = String(payload && payload.text || '').trim();
    return text ? text.slice(0, 4096) : '';
  } catch {
    return '';
  }
}

async function callHandleIncomingChat(signal, fromUsername) {
  const active = state.call.active;
  if (!active || active.callId !== signal.callId) return;
  const text = await callDecryptChatEnvelope(signal.envelope, fromUsername);
  if (!text) return;
  if (!Array.isArray(active.chatMessages)) active.chatMessages = [];
  active.chatMessages.push({ id: SC.newId(), outgoing: false, text, sentAt: Date.now() });
  if (active.chatMessages.length > CALL_CHAT_MAX_MESSAGES) {
    active.chatMessages = active.chatMessages.slice(-CALL_CHAT_MAX_MESSAGES);
  }
  const panel = $('callChatPanel');
  if (panel && !panel.hidden) {
    renderCallChat();
  } else {
    state.call.chatUnread = (state.call.chatUnread || 0) + 1;
    $('callChatBtn')?.classList.add('has-unread');
  }
}

async function handleCallChatSubmit(event) {
  if (event) event.preventDefault();
  const active = state.call.active;
  if (!active || active.isGroup || active.isLink || state.call.chatSending) return;
  const input = $('callChatInput');
  const text = input.value.trim();
  if (!text) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет связи с сервером сообщений.', 'error', 2400);
    return;
  }
  state.call.chatSending = true;
  $('callChatSend').disabled = true;
  try {
    if (!state.identity || !state.user) throw new Error('Ключи устройства не загружены.');
    let profile = state.profiles.get(keyOf(active.peerUsername));
    if (!profile || !profile.id || !profile.encryptionPublicKey) {
      try { profile = await fetchProfile(active.peerUsername); }
      catch { profile = null; }
    }
    if (!profile || !profile.id || !profile.encryptionPublicKey) {
      throw new Error('Не удалось получить ключи собеседника.');
    }
    const sentAtUnixMs = Date.now();
    const envelope = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
      {
        payload: { text, kind: 'callchat', sentAtUnixMs },
        sentAtUnixMs,
        text,
      });
    const sent = await callSendSignal(active.peerUserId || profile.id, {
      type: 'chat',
      callId: active.callId,
      envelope,
    });
    if (!sent) throw new Error('Не удалось отправить сообщение в чат звонка.');
    if (!Array.isArray(active.chatMessages)) active.chatMessages = [];
    active.chatMessages.push({ id: SC.newId(), outgoing: true, text, sentAt: sentAtUnixMs });
    if (active.chatMessages.length > CALL_CHAT_MAX_MESSAGES) {
      active.chatMessages = active.chatMessages.slice(-CALL_CHAT_MAX_MESSAGES);
    }
    input.value = '';
    callChatResizeInput();
    renderCallChat();
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить сообщение.', 'error');
  } finally {
    state.call.chatSending = false;
    $('callChatSend').disabled = false;
    try { $('callChatInput').focus({ preventScroll: true }); } catch { /* ignore */ }
  }
}

function callSetStatus(text) {
  const el = $('callStatus');
  if (el) el.textContent = text;
  const mini = $('callMinimizedText');
  if (mini && state.call.active) mini.textContent = text;
}

function callStartTimer() {
  clearInterval(state.call.timer);
  const active = state.call.active;
  if (!active) return;
  const tick = () => {
    const seconds = Math.max(0, Math.floor((Date.now() - active.startedAt) / 1000));
    $('callTimer').textContent = callFormatTimer(seconds);
    $('callTimer').hidden = false;
  };
  tick();
  state.call.timer = setInterval(tick, 500);
}

function callCleanup() {
  if (state.call.active) state.call.active.closing = true;
  clearInterval(state.call.inviteTimer);
  clearInterval(state.call.acceptRetryTimer);
  clearInterval(state.call.timer);
  clearInterval(state.call.reactionTimer);
  callRing(false);
  state.call.inviteTimer = null;
  state.call.acceptRetryTimer = null;
  state.call.timer = null;
  state.call.reactionTimer = null;
  if (state.call.screenTrack) {
    try { state.call.screenTrack.stop(); } catch { /* ignore */ }
    state.call.screenTrack = null;
  }
  if (state.call.sfuRoom) {
    try {
      if (state.call.screenPublication) state.call.sfuRoom.localParticipant.unpublishTrack(state.call.screenPublication.track);
    } catch { /* ignore */ }
    try { state.call.sfuRoom.disconnect(); } catch { /* ignore */ }
    state.call.sfuRoom = null;
  }
  if (state.call.sfuWorker) {
    try { state.call.sfuWorker.terminate(); } catch { /* ignore */ }
    state.call.sfuWorker = null;
  }
  if (state.call.pc) {
    try { state.call.pc.close(); } catch { /* ignore */ }
    state.call.pc = null;
  }
  if (state.call.localStream) {
    try { state.call.localStream.getTracks().forEach((track) => track.stop()); } catch { /* ignore */ }
    state.call.localStream = null;
  }
  state.call.remoteStream = null;
  state.call.iceQueue = [];
  state.call.roster = new Map();
  state.call.keyEnvelopes = new Map();
  state.call.tiles = new Map();
  state.call.sfuE2eeActive = false;
  state.call.screenPublication = null;
  state.call.screenSharing = false;
  state.call.isGroup = false;
  state.call.isLink = false;
  state.call.e2eeKey = '';
  state.call.minimized = false;
  $('callTiles').textContent = '';
  $('callTiles').hidden = true;
  $('callE2eeBadge').hidden = true;
  $('callReactionFloat').hidden = true;
  if ($('callReactionPicker')) $('callReactionPicker').hidden = true;
  state.call.chatMessages = [];
  state.call.chatUnread = 0;
  state.call.chatSending = false;
  if ($('callChatPanel')) $('callChatPanel').hidden = true;
  if ($('callChatBtn')) {
    $('callChatBtn').classList.remove('active', 'has-unread');
    $('callChatBtn').setAttribute('aria-expanded', 'false');
  }
  if ($('callChatInput')) $('callChatInput').value = '';
  if ($('callChatMessages')) $('callChatMessages').textContent = '';
  $('callStage')?.classList.remove('chat-open');
  $('callReactionBtn')?.setAttribute('aria-expanded', 'false');
  $('callLocalVideo').srcObject = null;
  $('callRemoteVideo').srcObject = null;
  $('callRemoteAudio').srcObject = null;
  $('callStage').classList.remove('minimized');
  $('callOverlay').hidden = true;
  $('callIncomingOverlay').hidden = true;
  state.call.active = null;
  state.call.incoming = null;
  callUpdateStageMode();
  callUpdateHeaderButtons();
}

function callUpdateHeaderButtons() {
  const conv = !state.activeSpaceId && state.activeKey ? state.conversations.get(state.activeKey) : null;
  callUpdateControls(conv);
}

function callEnd(outcome = null, signalType = 'end') {
  const active = state.call.active;
  const incoming = state.call.incoming;
  if (!active && !incoming) return;
  const targetId = active ? active.peerUserId : incoming.fromUserId;
  const callId = active ? active.callId : incoming.callId;
  const isCaller = active ? active.isCaller : false;
  const connected = !!(active && active.started);
  const finalOutcome = outcome || (incoming ? 'declined'
    : connected ? 'completed'
    : isCaller ? 'cancelled' : 'declined');
  callLogFinish(callId, finalOutcome);
  callCleanup();
  const finalSignal = active && active.isGroup && signalType === 'end' ? 'groupEnd' : signalType;
  if (finalSignal && targetId) {
    callSendSignal(targetId, { type: finalSignal, callId }).catch(() => {});
  }
  if (active && active.isGroup && active.invitees && active.invitees.length > 0 && finalSignal) {
    for (const member of active.invitees) {
      if (member.userId !== targetId) {
        callSendSignal(member.userId, { type: finalSignal, callId }).catch(() => {});
      }
    }
  }
  showToast(callLogLabel(finalOutcome), finalOutcome === 'failed' ? 'error' : '', 1800);
}

function callShowIncoming(fromUserId, fromUsername, signal) {
  callCleanup();
  const profile = state.profiles.get(keyOf(fromUsername)) || null;
  const isGroup = String(signal.type || '') === 'groupInvite';
  const incoming = {
    fromUserId,
    fromUsername,
    callId: String(signal.callId || SC.newId()),
    video: !!signal.video,
    isGroup,
    groupTitle: String(signal.groupTitle || '').slice(0, 120),
    spaceId: String(signal.spaceId || '').slice(0, 120),
    topicId: signal.topicId ? String(signal.topicId).slice(0, 120) : null,
    keyEnvelope: signal.keyEnvelope || null,
    openedAt: Date.now(),
  };
  state.call.incoming = incoming;
  const title = isGroup ? (incoming.groupTitle || 'Групповой звонок') : (displayName(profile) || '@' + fromUsername);
  fillAvatar($('callIncomingAvatar'), title.slice(0, 1).toUpperCase(), profile);
  $('callIncomingName').textContent = title;
  $('callIncomingInfo').textContent = (isGroup ? '👥 Групповой ' : '') +
    (incoming.video ? '📹 Видеозвонок' : '📞 Аудиозвонок') + ' · @' + fromUsername;
  $('callAnswerAudioBtn').hidden = false;
  $('callAnswerVideoBtn').hidden = !incoming.video;
  $('callIncomingOverlay').hidden = false;
  callRing(true);
  callLogAdd({
    callId: incoming.callId,
    peerUsername: fromUsername,
    peerUserId: fromUserId,
    direction: 'in',
    video: incoming.video,
    isGroup,
    outcome: 'active',
    startedAt: Date.now(),
    durationSec: 0,
  });
  if (state.settings.notify && 'Notification' in window && Notification.permission === 'granted') {
    try {
      const notice = new Notification(title, {
        body: (isGroup ? 'Входящий групповой звонок' : 'Входящий звонок') +
          (incoming.video ? ' (видео)' : ''),
        tag: 'scweb-call-' + incoming.callId,
        icon: '/app/icons/icon-192.png',
        silent: true,
      });
      notice.onclick = () => {
        try { window.focus(); } catch { /* ignore */ }
        notice.close();
        $('callIncomingOverlay').hidden = false;
      };
    } catch { /* ignore */ }
  }
  callUpdateHeaderButtons();
}

async function callGetIceServers() {
  const creds = await api('/api/turn/credentials');
  const servers = [];
  const urls = Array.isArray(creds && creds.urls) ? creds.urls : [];
  if (urls.length > 0 && creds.username && creds.credential) {
    servers.push({ urls, username: creds.username, credential: creds.credential });
  }
  const stun = Array.isArray(creds && creds.stunUrls) ? creds.stunUrls : [];
  if (stun.length > 0) servers.push({ urls: stun });
  return servers;
}

function callFlushIceQueue() {
  const pc = state.call.pc;
  if (!pc || !pc.remoteDescription) return;
  const queue = state.call.iceQueue.splice(0, state.call.iceQueue.length);
  for (const candidate of queue) {
    pc.addIceCandidate(candidate).catch(() => {});
  }
}

async function callStartPeer(isCaller) {
  const active = state.call.active;
  if (!active || state.call.pc) return;
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || typeof RTCPeerConnection === 'undefined') {
    callEnd('failed', 'end');
    showToast('WebRTC не поддерживается этим браузером.', 'error', 3400);
    return;
  }
  let iceServers;
  try {
    iceServers = await callGetIceServers();
  } catch {
    callEnd('failed', 'end');
    showToast('TURN-сервер не настроен — звонок недоступен.', 'error', 3600);
    return;
  }
  let stream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({
      audio: true,
      video: active.video ? { facingMode: 'user' } : false,
    });
  } catch {
    callEnd('failed', 'end');
    showToast('Нет доступа к микрофону' + (active.video ? ' и камере' : '') + '.', 'error');
    return;
  }
  const pc = new RTCPeerConnection({ iceServers });
  state.call.pc = pc;
  state.call.localStream = stream;
  $('callLocalVideo').srcObject = stream;
  $('callLocalVideo').hidden = !active.video;
  callUpdateStageMode();
  stream.getTracks().forEach((track) => pc.addTrack(track, stream));

  pc.onicecandidate = (event) => {
    if (event.candidate && state.call.active) {
      callSendSignal(active.peerUserId, {
        type: 'ice', callId: active.callId, candidate: event.candidate.toJSON(),
      }).catch(() => {});
    }
  };
  pc.ontrack = (event) => {
    if (!state.call.remoteStream) state.call.remoteStream = new MediaStream();
    const remote = state.call.remoteStream;
    for (const track of (event.streams && event.streams[0] ? event.streams[0].getTracks() : [event.track])) {
      if (!remote.getTracks().some((item) => item.id === track.id)) remote.addTrack(track);
    }
    const remoteVideo = $('callRemoteVideo');
    const remoteAudio = $('callRemoteAudio');
    remoteVideo.srcObject = remote;
    remoteAudio.srcObject = remote;
    remoteVideo.hidden = !remote.getVideoTracks().some((track) => track.enabled);
    $('callRemotePlaceholder').hidden = !remoteVideo.hidden;
    remoteAudio.play().catch(() => {});
    remoteVideo.play().catch(() => {});
  };
  pc.onconnectionstatechange = async () => {
    if (!state.call.active) return;
    if (pc.connectionState === 'connected') {
      state.call.active.started = true;
      callLogFinish(active.callId, 'active');
      callSetStatus('Соединено');
      callStartTimer();
      if (state.settings.sound) playNotificationSound();
    } else if (pc.connectionState === 'disconnected' || pc.connectionState === 'failed') {
      callSetStatus('Переподключение…');
      if (pc.connectionState === 'failed' && isCaller && active.iceRetries < 2) {
        active.iceRetries = (active.iceRetries || 0) + 1;
        try {
          pc.restartIce();
          const offer = await pc.createOffer({ iceRestart: true });
          await pc.setLocalDescription(offer);
          callSendSignal(active.peerUserId, {
            type: 'offer', callId: active.callId,
            sdp: { type: pc.localDescription.type, sdp: pc.localDescription.sdp },
          }).catch(() => {});
        } catch { /* ignore */ }
      }
    } else if (pc.connectionState === 'closed') {
      callSetStatus('Звонок завершён');
    }
  };

  callSetStatus('Соединение…');
  if (isCaller) {
    try {
      const offer = await pc.createOffer({ offerToReceiveAudio: true, offerToReceiveVideo: !!active.video });
      await pc.setLocalDescription(offer);
      callSendSignal(active.peerUserId, {
        type: 'offer', callId: active.callId,
        sdp: { type: pc.localDescription.type, sdp: pc.localDescription.sdp },
      }).catch(() => {});
    } catch {
      callEnd('failed', 'end');
    }
  }
  callFlushIceQueue();
}

async function callStartOutgoing(video) {
  if (state.call.active || state.call.incoming || state.busy) return;
  const conv = !state.activeSpaceId && state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || isSelfConversation(conv) || state.blocked.has(conv.key)) return;
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  const callId = SC.newGuid();
  const profile = conv.profile;
  const active = {
    callId,
    peerUserId: profile.id,
    peerUsername: profile.username,
    video: !!video,
    isCaller: true,
    started: false,
    startedAt: Date.now(),
    openedAt: Date.now(),
    iceRetries: 0,
  };
  state.call.active = active;
  state.call.muted = false;
  state.call.camOff = false;
  state.call.minimized = false;
  fillAvatar($('callRemoteAvatar'), displayName(profile) || profile.username, profile);
  $('callRemoteName').textContent = displayName(profile) || '@' + profile.username;
  $('callRemoteVideo').hidden = true;
  $('callRemotePlaceholder').hidden = false;
  $('callTiles').hidden = true;
  $('callLocalVideo').hidden = !video;
  $('callTimer').hidden = true;
  $('callMuteBtn').classList.remove('off');
  $('callCamBtn').classList.remove('off');
  $('callStage').classList.remove('minimized');
  callUpdateStageMode();
  $('callOverlay').hidden = false;
  callSetStatus('Вызов…');
  callLogAdd({
    callId,
    peerUsername: profile.username,
    peerUserId: profile.id,
    direction: 'out',
    video: !!video,
    outcome: 'active',
    startedAt: active.startedAt,
    durationSec: 0,
  });
  const sendInvite = async () => {
    if (!state.call.active || state.call.active.callId !== callId) return;
    await callSendSignal(profile.id, { type: 'invite', callId, video: !!video });
  };
  await sendInvite();
  clearInterval(state.call.inviteTimer);
  state.call.inviteTimer = setInterval(() => {
    if (!state.call.active || state.call.active.callId !== callId) { clearInterval(state.call.inviteTimer); return; }
    if (Date.now() - active.openedAt > 45000) {
      callEnd('no_answer', 'end');
      return;
    }
    if (state.call.acceptRetryTimer) return;
    sendInvite().catch(() => {});
  }, 3000);
  callUpdateHeaderButtons();
}

async function callAcceptIncoming(videoOverride = null) {
  const incoming = state.call.incoming;
  if (!incoming) return;
  const video = videoOverride === null ? incoming.video : !!videoOverride;
  callRing(false);
  let e2eeKey = '';
  if (incoming.isGroup) {
    e2eeKey = await callResolveGroupKey(incoming);
    if (!e2eeKey) {
      showToast('Не удалось получить ключ шифрования звонка.', 'error', 3600);
      callEnd('failed', 'groupDecline');
      return;
    }
  }
  const active = {
    callId: incoming.callId,
    peerUserId: incoming.fromUserId,
    peerUsername: incoming.fromUsername,
    video,
    isCaller: false,
    isGroup: !!incoming.isGroup,
    isLink: false,
    e2eeKey,
    groupTitle: incoming.groupTitle || '',
    spaceId: incoming.spaceId || '',
    topicId: incoming.topicId || null,
    invitees: [],
    started: false,
    startedAt: Date.now(),
    openedAt: incoming.openedAt,
    iceRetries: 0,
  };
  state.call.active = active;
  state.call.incoming = null;
  state.call.muted = false;
  state.call.camOff = false;
  state.call.minimized = false;
  $('callIncomingOverlay').hidden = true;
  const profile = state.profiles.get(keyOf(incoming.fromUsername)) || null;
  const displayLabel = active.isGroup
    ? (active.groupTitle || 'Групповой звонок')
    : (displayName(profile) || '@' + incoming.fromUsername);
  fillAvatar($('callRemoteAvatar'), displayLabel.slice(0, 1).toUpperCase(), profile);
  $('callRemoteName').textContent = displayLabel;
  $('callRemoteVideo').hidden = true;
  $('callRemotePlaceholder').hidden = !!active.isGroup;
  $('callTiles').hidden = !active.isGroup;
  $('callLocalVideo').hidden = !video;
  $('callTimer').hidden = true;
  $('callMuteBtn').classList.remove('off');
  $('callCamBtn').classList.remove('off');
  $('callStage').classList.remove('minimized');
  callUpdateStageMode();
  $('callOverlay').hidden = false;
  callSetStatus('Соединение…');
  callLogFinish(active.callId, 'active');
  const sendAccept = () => callSendSignal(active.peerUserId, {
    type: active.isGroup ? 'groupAccept' : 'accept', callId: active.callId, video,
  });
  await sendAccept().catch(() => {});
  if (!active.isGroup) {
    state.call.acceptRetryTimer = setInterval(() => {
      if (!state.call.active || state.call.offerReceived || state.call.active.callId !== active.callId) {
        clearInterval(state.call.acceptRetryTimer);
        state.call.acceptRetryTimer = null;
        return;
      }
      sendAccept().catch(() => {});
    }, 2000);
    await callStartPeer(false);
  } else {
    await callStartSfu(active);
    callSendGroupRoster(active, active.peerUserId);
  }
}

async function callHandleSignal(fromUserId, fromUsername, rawSignal) {
  if (!state.user || !rawSignal) return;
  let signal;
  try { signal = typeof rawSignal === 'string' ? JSON.parse(rawSignal) : rawSignal; }
  catch { return; }
  if (!signal || typeof signal !== 'object') return;
  if (String(signal.type || '').startsWith('group')) {
    await callHandleGroupSignal(fromUserId, fromUsername, signal);
    return;
  }
  if (state.blocked.has(keyOf(fromUsername))) return;

  const active = state.call.active;
  const incoming = state.call.incoming;
  const sameCall = (candidate) => candidate && candidate.callId === signal.callId;
  const targetCall = sameCall(active) ? active : (sameCall(incoming) ? incoming : null);
  if (String(signal.type || '') === 'reaction') {
    if (active && active.callId === signal.callId) {
      callShowReaction(String(signal.emoji || ''));
    }
    return;
  }
  if (String(signal.type || '') === 'chat') {
    if (active && active.callId === signal.callId) {
      await callHandleIncomingChat(signal, fromUsername);
    }
    return;
  }

  switch (String(signal.type || '')) {
    case 'invite':
      if ((active && active.callId === signal.callId) || (incoming && incoming.callId === signal.callId)) {
        return;
      }
      if (active || incoming) {
        await callSendSignal(fromUserId, { type: 'busy', callId: signal.callId });
        return;
      }
      callShowIncoming(fromUserId, fromUsername, signal);
      break;
    case 'accept':
      if (!active || !active.isCaller || active.callId !== signal.callId) return;
      clearInterval(state.call.inviteTimer);
      state.call.inviteTimer = null;
      await callStartPeer(true);
      break;
    case 'decline':
      if (targetCall) {
        callEnd(incoming && !active ? 'declined' : 'declined', null);
        showToast('Звонок отклонён', '', 2200);
      }
      break;
    case 'busy':
      if (active && active.callId === signal.callId) {
        callEnd('busy', null);
        showToast('Собеседник занят', 'error', 2600);
      }
      break;
    case 'waiting':
      if (active && active.callId === signal.callId) callSetStatus('Собеседник на другой линии');
      break;
    case 'screen':
      if (active && active.callId === signal.callId) {
        showToast(signal.on ? 'Собеседник демонстрирует экран' : 'Демонстрация экрана остановлена', '', 2400);
        callSetStatus(signal.on ? 'Демонстрация экрана собеседника' : 'Соединено');
      }
      break;
    case 'hold':
      if (active && active.callId === signal.callId) {
        callSetStatus(signal.on ? 'Собеседник на удержании' : 'Соединено');
      }
      break;
    case 'record':
      if (active && active.callId === signal.callId) {
        showToast(signal.on ? 'Собеседник включил запись разговора' : 'Запись разговора остановлена', '', 2600);
      }
      break;
    case 'offer':
      if (!active || active.callId !== signal.callId || !state.call.pc) return;
      state.call.offerReceived = true;
      clearInterval(state.call.acceptRetryTimer);
      state.call.acceptRetryTimer = null;
      try {
        await state.call.pc.setRemoteDescription(signal.sdp || { type: 'offer', sdp: '' });
        const answer = await state.call.pc.createAnswer();
        await state.call.pc.setLocalDescription(answer);
        callSendSignal(active.peerUserId, {
          type: 'answer', callId: active.callId,
          sdp: { type: state.call.pc.localDescription.type, sdp: state.call.pc.localDescription.sdp },
        }).catch(() => {});
        callFlushIceQueue();
      } catch {
        callEnd('failed', 'end');
      }
      break;
    case 'answer':
      if (!active || active.callId !== signal.callId || !state.call.pc) return;
      try {
        if (state.call.pc.signalingState !== 'stable') await state.call.pc.setRemoteDescription(signal.sdp);
        callFlushIceQueue();
      } catch { /* ignore */ }
      break;
    case 'ice':
      if (!active || active.callId !== signal.callId || !state.call.pc) return;
      if (state.call.pc.remoteDescription) {
        try { await state.call.pc.addIceCandidate(signal.candidate); } catch { /* ignore */ }
      } else {
        state.call.iceQueue.push(signal.candidate);
      }
      break;
    case 'end':
      if (targetCall) {
        const wasIncoming = !!(incoming && incoming.callId === signal.callId);
        callEnd(wasIncoming ? 'missed' : (active && active.started ? 'completed' : 'cancelled'), null);
        showToast('Звонок завершён', '', 1800);
      }
      break;
  }
}

// ---------- Групповые звонки, SFU, ссылки, демонстрация экрана ----------
function callGenerateKey() {
  const bytes = new Uint8Array(32);
  crypto.getRandomValues(bytes);
  return btoa(String.fromCharCode.apply(null, Array.from(bytes)))
    .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

function callIsValidKey(key) {
  return typeof key === 'string' && key.length >= 32 && key.length <= 128 &&
    /^[A-Za-z0-9_-]+={0,2}$/.test(key);
}

function callIsValidCallId(id) {
  return typeof id === 'string' && id.length >= 16 && id.length <= 64 &&
    /^[A-Za-z0-9_-]+$/.test(id);
}

function callParseLink(raw) {
  if (typeof raw !== 'string') return null;
  const text = raw.trim();
  let match = /^securechat:\/\/call\/([A-Za-z0-9_-]{16,64})(?:\?[^#]*)?#(.+)$/i.exec(text);
  let callId = match ? match[1] : null;
  let fragment = match ? match[2] : null;
  if (!callId) {
    try {
      const url = new URL(text, location.origin);
      if (url.searchParams.get('call')) {
        callId = url.searchParams.get('call');
        fragment = url.hash.replace(/^#/, '');
      }
    } catch { /* ignore */ }
  }
  if (!callIsValidCallId(callId) || !fragment) return null;
  const params = new URLSearchParams(fragment);
  const key = params.get('k') || '';
  if (!callIsValidKey(key)) return null;
  const video = params.get('v') === '1' || params.get('v') === 'true';
  return { callId, key, video };
}

async function callWrapKey(recipientUsername, recipientUserId, callId, key) {
  const recipient = await api('/api/users/' + encodeURIComponent(recipientUsername));
  if (!recipient || recipient.id !== recipientUserId || !recipient.encryptionPublicKey) {
    throw new Error('Профиль участника не найден.');
  }
  const sentAtUnixMs = Date.now();
  return SC.encryptMessage(state.identity, state.user, recipient, {
    payload: { callId, key },
    sentAtUnixMs,
    expireAtUnixMs: sentAtUnixMs + 3600000,
  });
}

async function callUnwrapKey(envelope, senderUsername, expectedCallId) {
  if (!envelope || !state.identity || !senderUsername) return '';
  const sender = await api('/api/users/' + encodeURIComponent(senderUsername));
  if (!sender || !sender.signingPublicKey) return '';
  if (envelope.senderId && sender.id && envelope.senderId !== sender.id) return '';
  if (envelope.recipientId && state.user.id && envelope.recipientId !== state.user.id) return '';
  const payload = await SC.decryptEnvelope(envelope, state.identity, sender.signingPublicKey);
  if (!payload || payload.callId !== expectedCallId || !callIsValidKey(payload.key)) return '';
  return payload.key;
}

async function callResolveGroupKey(incoming) {
  if (incoming.keyEnvelope) {
    try { return await callUnwrapKey(incoming.keyEnvelope, incoming.fromUsername, incoming.callId); }
    catch { /* запросим ключ у звонящего */ }
  }
  await callSendSignal(incoming.fromUserId, {
    type: 'groupKeyRequest', callId: incoming.callId,
  }).catch(() => {});
  for (let i = 0; i < 24; i++) {
    await new Promise((resolve) => setTimeout(resolve, 100));
    const active = state.call.active;
    if (active && active.e2eeKey && active.callId === incoming.callId) return active.e2eeKey;
    if (state.call.incoming && state.call.incoming.e2eeKey &&
        state.call.incoming.callId === incoming.callId) return state.call.incoming.e2eeKey;
  }
  return '';
}

function callTileGet(userId, name, isLocal = false) {
  let tile = state.call.tiles.get(userId);
  if (tile) {
    if (name && tile.nameEl) tile.nameEl.textContent = name;
    return tile;
  }
  const el = makeElement('div', 'call-tile' + (isLocal ? ' local' : ''));
  el.dataset.uid = userId;
  const avatar = makeElement('div', 'avatar', (name || '?').slice(0, 1).toUpperCase());
  const video = document.createElement('video');
  video.autoplay = true;
  video.playsInline = true;
  video.hidden = true;
  const nameEl = makeElement('div', 'call-tile-name', name || userId);
  el.appendChild(avatar);
  el.appendChild(video);
  el.appendChild(nameEl);
  $('callTiles').appendChild(el);
  tile = { el, avatar, video, nameEl, hasVideo: false };
  state.call.tiles.set(userId, tile);
  return tile;
}

function callAttachTileTrack(userId, name, track, source = '') {
  const tile = callTileGet(userId, name);
  const mediaTrack = track && track.mediaStreamTrack ? track.mediaStreamTrack : track;
  if (!mediaTrack) return;
  const kind = source === 'screen' ? 'video' : (mediaTrack.kind || track.kind);
  if (kind !== 'video') return;
  tile.hasVideo = true;
  tile.avatar.hidden = true;
  tile.video.hidden = false;
  tile.video.srcObject = new MediaStream([mediaTrack]);
  tile.video.play().catch(() => {});
  tile.el.classList.toggle('screen', source === 'screen');
  tile.nameEl.textContent = (name || userId) + (source === 'screen' ? ' · экран' : '');
}

function callDetachTileVideo(userId) {
  const tile = state.call.tiles.get(userId);
  if (!tile) return;
  tile.hasVideo = false;
  tile.video.srcObject = null;
  tile.video.hidden = true;
  tile.avatar.hidden = false;
  tile.el.classList.remove('screen');
}

async function callLoadLiveKit() {
  if (window.LivekitClient) return window.LivekitClient;
  await new Promise((resolve, reject) => {
    const script = document.createElement('script');
    script.src = '/app/livekit-client.umd.js';
    script.onload = resolve;
    script.onerror = reject;
    document.head.appendChild(script);
  });
  if (!window.LivekitClient) throw new Error('LiveKit SDK не загружен.');
  return window.LivekitClient;
}

async function callStartSfu(active) {
  if (state.call.sfuRoom || !active) return;
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
    callEnd('failed', active.isGroup ? 'groupEnd' : 'end');
    showToast('Медиаустройства недоступны в этом браузере.', 'error');
    return;
  }
  callSetStatus('Подключение к SFU…');
  let LK;
  let sfu;
  try {
    LK = await callLoadLiveKit();
    sfu = await api('/api/calls/sfu-token', {
      method: 'POST',
      body: JSON.stringify({ callId: active.callId, displayName: state.user.username }),
    });
  } catch {
    callEnd('failed', active.isGroup ? 'groupEnd' : 'end');
    showToast('SFU-сервер недоступен.', 'error', 3400);
    return;
  }
  const options = { adaptiveStream: false, dynacast: false };
  if (active.e2eeKey) {
    if (!LK.ExternalE2EEKeyProvider || !LK.isE2EESupported || !LK.isE2EESupported()) {
      callEnd('failed', active.isGroup ? 'groupEnd' : 'end');
      showToast('Сквозное шифрование не поддерживается этим браузером.', 'error', 3600);
      return;
    }
    const provider = new LK.ExternalE2EEKeyProvider();
    await provider.setKey(active.e2eeKey);
    state.call.sfuWorker = new Worker('/app/livekit-client.e2ee.worker.js');
    options.e2ee = { keyProvider: provider, worker: state.call.sfuWorker };
  } else if (active.isGroup || active.isLink) {
    callEnd('failed', active.isGroup ? 'groupEnd' : 'end');
    showToast('Нет ключа сквозного шифрования звонка.', 'error', 3600);
    return;
  }
  let stream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({
      audio: true,
      video: active.video ? { facingMode: 'user' } : false,
    });
  } catch {
    callEnd('failed', active.isGroup ? 'groupEnd' : 'end');
    showToast('Нет доступа к микрофону' + (active.video ? ' и камере' : '') + '.', 'error');
    return;
  }
  const room = new LK.Room(options);
  state.call.sfuRoom = room;
  state.call.localStream = stream;
  callUpdateStageMode();
  room.on('encryptionError', (err) => {
    showToast('Ошибка E2EE звонка: ' + String(err && err.message || err), 'error', 4000);
  });
  room.on('participantConnected', (participant) => {
    callTileGet(participant.identity, participant.name || participant.identity);
    callUpdateCallCount();
  });
  room.on('participantDisconnected', (participant) => {
    state.call.tiles.delete(participant.identity);
    const tile = $('callTiles').querySelector('[data-uid="' + CSS.escape(participant.identity) + '"]');
    if (tile) tile.remove();
    callUpdateCallCount();
  });
  room.on('trackSubscribed', (track, publication, participant) => {
    const source = publication && publication.source === LK.Track.Source.ScreenShare ? 'screen' : '';
    callAttachTileTrack(participant.identity, participant.name || participant.identity, track, source);
  });
  room.on('trackUnsubscribed', (track, publication, participant) => {
    const source = publication && publication.source === LK.Track.Source.ScreenShare ? 'screen' : '';
    if (source || (track && (track.kind || track.mediaStreamTrack?.kind) === 'video')) {
      callDetachTileVideo(participant.identity);
    }
  });
  room.on('connectionQualityChanged', (quality) => {
    if (String(quality) === 'poor' || String(quality) === 'lost') callSetStatus('Плохое соединение');
  });
  room.on('disconnected', () => {
    if (state.call.sfuRoom === room && state.call.active && !state.call.active.closing) {
      callSetStatus('Соединение потеряно');
      showToast('Соединение с звонком потеряно', 'error', 3000);
    }
  });
  try {
    await room.connect(sfu.url, sfu.token);
    if (active.e2eeKey) {
      await room.localParticipant.setE2EEEnabled(true);
      state.call.sfuE2eeActive = room.localParticipant.isE2EEEnabled !== false;
      $('callE2eeBadge').hidden = !state.call.sfuE2eeActive;
    }
    const localTile = callTileGet(state.user.id, state.user.username + ' (вы)', true);
    localTile.el.dataset.uid = state.user.id;
    const videoTrack = stream.getVideoTracks()[0];
    if (videoTrack) {
      localTile.hasVideo = true;
      localTile.avatar.hidden = true;
      localTile.video.hidden = false;
      localTile.video.srcObject = stream;
      localTile.video.play().catch(() => {});
    }
    for (const track of stream.getTracks()) {
      try {
        await room.localParticipant.publishTrack(track, {
          source: track.kind === 'audio' ? LK.Track.Source.Microphone : LK.Track.Source.Camera,
        });
      } catch { /* ignore */ }
    }
    for (const participant of room.remoteParticipants.values()) {
      callTileGet(participant.identity, participant.name || participant.identity);
      for (const publication of participant.trackPublications.values()) {
        if (publication.track) {
          const source = publication.source === LK.Track.Source.ScreenShare ? 'screen' : '';
          callAttachTileTrack(participant.identity, participant.name || participant.identity, publication.track, source);
        }
      }
    }
    active.started = true;
    callLogFinish(active.callId, 'active');
    callSetStatus('Соединено');
    $('callTimer').hidden = false;
    callStartTimer();
    callUpdateCallCount();
    if (state.settings.sound) playNotificationSound();
  } catch (err) {
    console.error('call sfu connect failed', err && err.message ? err.message : err);
    callEnd('failed', active.isGroup ? 'groupEnd' : 'end');
    showToast('Не удалось подключиться к групповому звонку.', 'error', 3600);
  }
}

function callUpdateCallCount() {
  const active = state.call.active;
  if (!active || !active.isGroup) return;
  const count = Math.max(1, state.call.tiles.size);
  callSetStatus('Соединено · ' + count + ' ' + (count === 1 ? 'участник' : count < 5 ? 'участника' : 'участников'));
  $('callMinimizedText').textContent = (active.groupTitle || 'Групповой звонок') + ' · ' + count;
}

async function callStartOutgoingGroup(video) {
  if (state.call.active || state.call.incoming || state.busy) return;
  const space = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
  if (!space) return;
  if (space.callsEnabled === false) {
    showToast('Звонки в этом пространстве отключены администратором.', 'error', 3200);
    return;
  }
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  const members = await ensureSpaceMembers(space.id);
  const selfUsername = (state.user.username || '').toLowerCase();
  const invitees = [];
  const seen = new Set();
  for (const member of members) {
    const item = typeof member === 'string' ? { username: member, userId: '' } : member;
    const username = String(item.username || '').replace(/^@/, '');
    const userId = String(item.userId || '').slice(0, 120);
    if (!username || !userId || username.toLowerCase() === selfUsername || seen.has(username.toLowerCase())) continue;
    seen.add(username.toLowerCase());
    invitees.push({ username, userId });
    if (invitees.length >= 7) break;
  }
  if (invitees.length === 0) {
    showToast('В пространстве пока нет других участников.', 'error', 3000);
    return;
  }
  const callId = SC.newGuid().replace(/-/g, '').slice(0, 32);
  const e2eeKey = callGenerateKey();
  const active = {
    callId,
    peerUserId: '',
    peerUsername: space.name || space.id,
    video: !!video,
    isCaller: true,
    isGroup: true,
    isLink: false,
    e2eeKey,
    groupTitle: space.name || 'Групповой звонок',
    spaceId: space.id,
    topicId: state.activeTopicId || null,
    invitees,
    started: false,
    startedAt: Date.now(),
    openedAt: Date.now(),
    iceRetries: 0,
  };
  state.call.active = active;
  state.call.muted = false;
  state.call.camOff = false;
  state.call.minimized = false;
  $('callRemoteVideo').hidden = true;
  $('callRemotePlaceholder').hidden = true;
  $('callTiles').hidden = false;
  $('callTiles').textContent = '';
  $('callTimer').hidden = true;
  $('callMuteBtn').classList.remove('off');
  $('callCamBtn').classList.remove('off');
  $('callStage').classList.remove('minimized');
  callUpdateStageMode();
  $('callOverlay').hidden = false;
  callLogAdd({
    callId,
    peerUsername: active.groupTitle,
    peerUserId: '',
    direction: 'out',
    video: !!video,
    isGroup: true,
    outcome: 'active',
    startedAt: active.startedAt,
    durationSec: 0,
  });
  const displayLabel = active.groupTitle;
  fillAvatar($('callRemoteAvatar'), displayLabel.slice(0, 1).toUpperCase());
  $('callRemoteName').textContent = displayLabel;
  callSetStatus('Приглашение участников…');
  const sendInvites = async (isRetry) => {
    if (!state.call.active || state.call.active.callId !== callId) return;
    let delivered = 0;
    for (const member of invitees) {
      try {
        let envelope = state.call.keyEnvelopes.get(member.username);
        if (!envelope) {
          envelope = await callWrapKey(member.username, member.userId, callId, e2eeKey);
          state.call.keyEnvelopes.set(member.username, envelope);
          if (!member.userId && envelope.recipientId) member.userId = envelope.recipientId;
        }
        const sent = await callSendSignal(member.userId, {
          type: 'groupInvite',
          callId,
          video: !!video,
          groupTitle: active.groupTitle,
          spaceId: active.spaceId,
          topicId: active.topicId,
          keyEnvelope: envelope,
        });
        if (sent) delivered++;
      } catch { /* участник может быть недоступен */ }
    }
    if (delivered === 0 && !isRetry && state.call.active && state.call.active.callId === callId) {
      callEnd('failed', 'groupEnd');
      showToast('Нет связи с участниками звонка.', 'error', 3200);
    }
  };
  await sendInvites(false);
  clearInterval(state.call.inviteTimer);
  state.call.inviteTimer = setInterval(() => {
    if (!state.call.active || state.call.active.callId !== callId) { clearInterval(state.call.inviteTimer); return; }
    if (Date.now() - active.openedAt > 45000) { callEnd('no_answer', 'groupEnd'); return; }
    sendInvites(true).catch(() => {});
  }, 4000);
  callUpdateHeaderButtons();
}

async function callSendGroupRoster(active, targetUserId = null) {
  const members = Array.from(state.call.roster.values());
  members.push({ userId: state.user.id, username: state.user.username });
  const recipients = targetUserId ? [targetUserId] : active.invitees.map((item) => item.userId).filter(Boolean);
  for (const userId of recipients) {
    await callSendSignal(userId, { type: 'groupRoster', callId: active.callId, members }).catch(() => {});
  }
}

async function callHandleGroupSignal(fromUserId, fromUsername, signal) {
  const active = state.call.active;
  const incoming = state.call.incoming;
  const callId = String(signal.callId || '');
  if (!callId) return;
  const current = (active && active.callId === callId) ? active
    : (incoming && incoming.callId === callId) ? incoming : null;
  if (!current && String(signal.type || '') !== 'groupInvite') return;

  switch (String(signal.type || '')) {
    case 'groupInvite':
      if ((active && active.callId === callId) || (incoming && incoming.callId === callId)) {
        return;
      }
      if (active || incoming) {
        await callSendSignal(fromUserId, { type: 'groupBusy', callId });
        return;
      }
      callShowIncoming(fromUserId, fromUsername, signal);
      break;
    case 'groupAccept':
      if (!active || !active.isCaller) return;
      clearInterval(state.call.inviteTimer);
      state.call.inviteTimer = null;
      state.call.roster.set(fromUserId, { userId: fromUserId, username: fromUsername });
      const member = active.invitees.find((item) => item.userId === fromUserId ||
        item.username.toLowerCase() === (fromUsername || '').toLowerCase());
      if (member && !state.call.keyEnvelopes.has(member.username)) {
        try {
          state.call.keyEnvelopes.set(member.username,
            await callWrapKey(member.username, fromUserId, callId, active.e2eeKey));
        } catch { /* ключ будет запрошен участником */ }
      }
      const envelope = member ? state.call.keyEnvelopes.get(member.username) : null;
      await callSendSignal(fromUserId, {
        type: 'groupAccept', callId, video: active.video, keyEnvelope: envelope,
      }).catch(() => {});
      if (!state.call.sfuRoom) await callStartSfu(active);
      await callSendGroupRoster(active);
      break;
    case 'groupDecline':
    case 'groupBusy':
      if (active) showToast('@' + fromUsername + (signal.type === 'groupBusy' ? ' занят' : ' отклонил звонок'), '', 2400);
      break;
    case 'groupRoster':
      if (!active || !active.isGroup) return;
      for (const item of (Array.isArray(signal.members) ? signal.members : [])) {
        if (item && item.userId && item.username) {
          state.call.roster.set(item.userId, { userId: item.userId, username: item.username });
          callTileGet(item.userId, item.username);
        }
      }
      callUpdateCallCount();
      await callSendGroupRoster(active, fromUserId);
      break;
    case 'groupKeyRequest':
      if (!active || !active.isCaller || !active.isGroup) return;
      const requester = active.invitees.find((item) => item.userId === fromUserId ||
        item.username.toLowerCase() === (fromUsername || '').toLowerCase());
      if (!requester) return;
      try {
        const keyEnvelope = await callWrapKey(requester.username, fromUserId, callId, active.e2eeKey);
        await callSendSignal(fromUserId, { type: 'groupKey', callId, keyEnvelope }).catch(() => {});
      } catch { /* ignore */ }
      break;
    case 'groupKey':
      if (state.call.active && state.call.active.callId === callId &&
          !state.call.active.e2eeKey && signal.keyEnvelope) {
        const key = await callUnwrapKey(signal.keyEnvelope, fromUsername, callId);
        if (key) {
          state.call.active.e2eeKey = key;
          await callStartSfu(state.call.active);
        }
      } else if (state.call.incoming && state.call.incoming.callId === callId && signal.keyEnvelope) {
        state.call.incoming.keyEnvelope = signal.keyEnvelope;
        try {
          const key = await callUnwrapKey(signal.keyEnvelope, fromUsername, callId);
          if (key) state.call.incoming.e2eeKey = key;
        } catch { /* ignore */ }
      }
      break;
    case 'groupEnd':
      if (current) {
        callEnd(active ? (active.started ? 'completed' : 'cancelled') : 'missed', null);
        showToast('Звонок завершён', '', 1800);
      }
      break;
    case 'groupLeave':
      state.call.tiles.delete(fromUserId);
      const leaveTile = $('callTiles').querySelector('[data-uid="' + CSS.escape(fromUserId) + '"]');
      if (leaveTile) leaveTile.remove();
      callUpdateCallCount();
      break;
    case 'hold':
    case 'record':
    case 'screen':
    case 'waiting':
      await callHandleSignal(fromUserId, fromUsername, JSON.stringify(signal));
      break;
    case 'reaction':
      callShowReaction(String(signal.emoji || ''));
      break;
  }
}

const CALL_REACTIONS = ['❤️', '👍', '😂', '👏', '😮', '🎉', '🙏'];

function callShowReaction(emoji) {
  let value = String(emoji || '').trim();
  if (value === '❤') value = '❤️';
  if (value !== '❤️') value = value.replace(/\uFE0F/g, '');
  const matched = CALL_REACTIONS.find((item) => item === value || item.replace(/\uFE0F/g, '') === value);
  if (!matched) return;
  const el = $('callReactionFloat');
  el.textContent = matched;
  el.hidden = true;
  void el.offsetWidth;
  el.hidden = false;
  clearInterval(state.call.reactionTimer);
  state.call.reactionTimer = setInterval(() => { el.hidden = true; }, 1150);
}

function callToggleReactionPicker(open) {
  const picker = $('callReactionPicker');
  const button = $('callReactionBtn');
  if (!picker || !button) return;
  const show = typeof open === 'boolean' ? open : picker.hidden;
  if (show && $('callChatPanel') && !$('callChatPanel').hidden) callToggleCallChat(false);
  picker.hidden = !show;
  button.setAttribute('aria-expanded', String(show));
  button.classList.toggle('active', show);
}

function callSendReaction(emoji) {
  const active = state.call.active;
  if (!active) return;
  const value = CALL_REACTIONS.find((item) => item === emoji || item.replace(/\uFE0F/g, '') === String(emoji || '').replace(/\uFE0F/g, ''));
  if (!value) return;
  callToggleReactionPicker(false);
  callShowReaction(value);
  const recipients = active.isGroup
    ? (active.invitees.map((item) => item.userId).filter(Boolean).concat(
        Array.from(state.call.roster.keys())))
    : [active.peerUserId];
  for (const userId of Array.from(new Set(recipients))) {
    if (!userId || userId === state.user.id) continue;
    callSendSignal(userId, { type: 'reaction', callId: active.callId, emoji: value }).catch(() => {});
  }
}

async function callToggleScreen() {
  const active = state.call.active;
  if (!active || !navigator.mediaDevices || !navigator.mediaDevices.getDisplayMedia) {
    showToast('Демонстрация экрана недоступна в этом браузере.', 'error');
    return;
  }
  if (state.call.screenSharing) {
    if (state.call.screenTrack) state.call.screenTrack.stop();
    return;
  }
  try {
    const display = await navigator.mediaDevices.getDisplayMedia({ video: true, audio: false });
    const track = display.getVideoTracks()[0];
    if (!track) return;
    state.call.screenTrack = track;
    state.call.screenSharing = true;
    $('callScreenBtn').classList.add('off');
    const stopSharing = () => {
      if (!state.call.active) return;
      state.call.screenSharing = false;
      state.call.screenTrack = null;
      $('callScreenBtn').classList.remove('off');
      const activeCall = state.call.active;
      if (activeCall.isGroup || activeCall.isLink) {
        if (state.call.screenPublication && state.call.sfuRoom) {
          try { state.call.sfuRoom.localParticipant.unpublishTrack(state.call.screenPublication.track); }
          catch { /* ignore */ }
          state.call.screenPublication = null;
        }
      } else if (state.call.pc) {
        const cameraTrack = state.call.localStream ? state.call.localStream.getVideoTracks()[0] : null;
        const sender = state.call.pc.getSenders().find((item) => item.track && item.track.kind === 'video');
        if (sender) sender.replaceTrack(cameraTrack || null).catch(() => {});
        if (cameraTrack) {
          $('callLocalVideo').srcObject = state.call.localStream;
          $('callLocalVideo').hidden = false;
        }
      }
      const recipients = activeCall.isGroup || activeCall.isLink
        ? activeCall.invitees.map((item) => item.userId).filter(Boolean)
        : [activeCall.peerUserId];
      for (const userId of recipients) {
        callSendSignal(userId, { type: 'screen', callId: activeCall.callId, on: false, camera: !!activeCall.video })
          .catch(() => {});
      }
      callSetStatus('Соединено');
    };
    track.onended = stopSharing;
    if (active.isGroup || active.isLink) {
      if (state.call.sfuRoom) {
        state.call.screenPublication = await state.call.sfuRoom.localParticipant.publishTrack(track, {
          source: window.LivekitClient ? window.LivekitClient.Track.Source.ScreenShare : 'screen_share',
        });
        const tile = callTileGet(state.user.id, state.user.username + ' (вы)', true);
        callAttachTileTrack(state.user.id, state.user.username + ' (вы)', track, 'screen');
        tile.el.dataset.uid = state.user.id;
      }
      const recipients = active.invitees.map((item) => item.userId).filter(Boolean);
      for (const userId of recipients) {
        callSendSignal(userId, { type: 'screen', callId: active.callId, on: true, camera: !!active.video })
          .catch(() => {});
      }
    } else if (state.call.pc) {
      const sender = state.call.pc.getSenders().find((item) => item.track && item.track.kind === 'video');
      if (sender) {
        await sender.replaceTrack(track);
      } else {
        state.call.pc.addTrack(track);
      }
      $('callLocalVideo').srcObject = new MediaStream([track]);
      $('callLocalVideo').hidden = false;
      await callSendSignal(active.peerUserId, { type: 'screen', callId: active.callId, on: true, camera: !!active.video });
    }
    callSetStatus('Демонстрация экрана');
  } catch {
    showToast('Демонстрация экрана отменена.', '', 2000);
    state.call.screenSharing = false;
    $('callScreenBtn').classList.remove('off');
  }
}

function callOpenLinkDialog(mode = 'setup') {
  $('callLinkOverlay').hidden = false;
  $('callLinkSetup').hidden = mode !== 'setup';
  $('callLinkCreated').hidden = mode !== 'created';
  $('callLinkJoin').hidden = mode !== 'join';
  if (mode === 'join') $('callLinkPaste').focus();
}

function callCloseLinkDialog() {
  $('callLinkOverlay').hidden = true;
}

async function callCopyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    showToast('Ссылка скопирована', 'ok', 1600);
  } catch {
    showToast('Не удалось скопировать ссылку.', 'error');
  }
}

function callCreateLink(video) {
  const callId = SC.newGuid().replace(/-/g, '').slice(0, 32);
  const key = callGenerateKey();
  const native = 'securechat://call/' + callId + '#k=' + encodeURIComponent(key) + (video ? '&v=1' : '');
  const web = location.origin + '/app/?call=' + callId + '#k=' + encodeURIComponent(key) + (video ? '&v=1' : '');
  state.call.linkDialogData = { callId, key, video, native, web };
  $('callLinkNativeInput').value = native;
  $('callLinkWebInput').value = web;
  try { renderQrToCanvas($('callLinkQr'), web, {}); } catch { /* ignore */ }
  callOpenLinkDialog('created');
}

async function callJoinLink(link) {
  if (!link) {
    showToast('Некорректная ссылка на звонок.', 'error', 3200);
    return;
  }
  if (state.call.active || state.call.incoming) callCleanup();
  callCloseLinkDialog();
  const active = {
    callId: link.callId,
    peerUserId: '',
    peerUsername: 'Звонок по ссылке',
    video: !!link.video,
    isCaller: true,
    isGroup: true,
    isLink: true,
    e2eeKey: link.key,
    groupTitle: 'Звонок по ссылке',
    spaceId: '',
    topicId: null,
    invitees: [],
    started: false,
    startedAt: Date.now(),
    openedAt: Date.now(),
    iceRetries: 0,
  };
  state.call.active = active;
  state.call.muted = false;
  state.call.camOff = false;
  state.call.minimized = false;
  $('callRemoteVideo').hidden = true;
  $('callRemotePlaceholder').hidden = true;
  $('callTiles').textContent = '';
  $('callTiles').hidden = false;
  $('callTimer').hidden = true;
  $('callStage').classList.remove('minimized');
  callUpdateStageMode();
  $('callOverlay').hidden = false;
  $('callRemoteName').textContent = active.groupTitle;
  callLogAdd({
    callId: link.callId,
    peerUsername: active.groupTitle,
    peerUserId: '',
    direction: 'out',
    video: !!link.video,
    isGroup: true,
    outcome: 'active',
    startedAt: active.startedAt,
    durationSec: 0,
  });
  callSetStatus('Подключение…');
  await callStartSfu(active);
}

async function processPendingCallLink() {
  let link = state.pendingCallLink;
  if (!link) {
    const queryCall = new URLSearchParams(location.search).get('call');
    if (queryCall) {
      link = callParseLink(location.href);
      try {
        const clean = new URL(location.href);
        clean.searchParams.delete('call');
        clean.hash = '';
        history.replaceState(null, '', clean.pathname + clean.search + clean.hash);
      } catch { /* ignore */ }
    }
  }
  state.pendingCallLink = null;
  if (!link) return;
  if (window.confirm('Присоединиться к звонку по ссылке?')) {
    await callJoinLink(link);
  }
}

// ---------- О проекте и поддержка (честный GitHub-счётчик) ----------
const SUPPORT_REPO = 'MrGitSecretHub/SecureChatApp';

function aboutLinks() {
  const repo = 'https://github.com/' + SUPPORT_REPO;
  return {
    repo,
    releases: repo + '/releases/latest',
    docs: repo + '#документация',
    stars: '/api/about/stars',
    invite: 'https://github.com/MrGitSecretHub/SecureChatApp/releases/latest',
  };
}

function aboutOpenUrl(url) {
  try { window.open(url, '_blank', 'noopener,noreferrer'); }
  catch { showToast(url, '', 4000); }
}

function openAboutSupport() {
  $('aboutSupportVersion').textContent = APP_VERSION;
  $('aboutSupportOverlay').hidden = false;
  loadAboutStars(false);
}

function closeAboutSupport() {
  $('aboutSupportOverlay').hidden = true;
}

async function loadAboutStars(force = false) {
  const el = $('aboutStarCount');
  const hint = $('aboutStarHint');
  const cache = state.githubStars || { count: null, loadedAt: 0 };
  if (!force && typeof cache.count === 'number' && Date.now() - cache.loadedAt < 3600000) {
    el.textContent = '★ ' + Number(cache.count).toLocaleString('ru-RU');
    return;
  }
  el.textContent = '…';
  try {
    const data = await api(aboutLinks().stars, { auth: false });
    const count = data && data.stars !== null && data.stars !== undefined ? Number(data.stars) : NaN;
    if (!Number.isFinite(count) || count < 0) throw new Error('GitHub stars unavailable');
    state.githubStars = { count, loadedAt: Date.now() };
    el.textContent = '★ ' + count.toLocaleString('ru-RU');
    hint.textContent = 'Число берётся из публичного GitHub API и кэшируется на 1 час.';
  } catch {
    if (typeof cache.count === 'number') {
      el.textContent = '★ ' + Number(cache.count).toLocaleString('ru-RU');
      hint.textContent = 'GitHub API недоступен — показано последнее известное число звёзд.';
    } else {
      el.textContent = '—';
      hint.textContent = 'Не удалось получить число звёзд из GitHub API. Кнопка ниже откроет репозиторий.';
    }
  }
}

async function aboutShare() {
  const link = aboutLinks().invite;
  if (navigator.share) {
    try { await navigator.share({ title: 'SecureChat', url: link }); return; }
    catch (err) { if (err && err.name === 'AbortError') return; }
  }
  await aboutCopyLink();
}

async function aboutCopyLink() {
  try {
    await navigator.clipboard.writeText(aboutLinks().invite);
    showToast('Ссылка скопирована', 'ok', 1600);
  } catch {
    showToast('Не удалось скопировать ссылку.', 'error');
  }
}

// ---------- Настройки ----------
function settingsSection(title) {
  const section = makeElement('div', 'settings-section');
  if (title) section.appendChild(makeElement('h3', null, title));
  return section;
}

function settingsField(labelText, control, hint) {
  const label = makeElement('label', 'settings-field');
  label.appendChild(document.createTextNode(labelText));
  label.appendChild(control);
  if (hint) label.appendChild(makeElement('small', 'settings-hint', hint));
  return label;
}

function settingsSwitch(text, checked, onChange, hint) {
  const row = makeElement('div', 'settings-row');
  const info = makeElement('div', 'settings-label');
  info.appendChild(makeElement('span', null, text));
  if (hint) info.appendChild(makeElement('small', null, hint));
  const wrap = makeElement('label', 'switch');
  const checkbox = document.createElement('input');
  checkbox.type = 'checkbox';
  checkbox.checked = !!checked;
  checkbox.addEventListener('change', () => onChange(checkbox.checked));
  wrap.appendChild(checkbox);
  row.appendChild(info);
  row.appendChild(wrap);
  return row;
}

function settingsControlRow(text, control, hint) {
  const row = makeElement('div', 'settings-row');
  const info = makeElement('div', 'settings-label');
  info.appendChild(makeElement('span', null, text));
  if (hint) info.appendChild(makeElement('small', null, hint));
  row.appendChild(info);
  row.appendChild(control);
  return row;
}

function settingsSegmented(options, current, onPick) {
  const wrap = makeElement('div', 'segmented');
  for (const option of options) {
    const button = makeElement('button', option.value === current ? 'active' : '', option.label);
    button.type = 'button';
    button.addEventListener('click', () => {
      onPick(option.value);
      for (const child of wrap.children) child.classList.toggle('active', child === button);
    });
    wrap.appendChild(button);
  }
  return wrap;
}

function openSettings(tab = 'profile') {
  if (!state.user) return;
  state.settingsTab = tab || 'profile';
  state.settingsAvatarDraft = undefined;
  state.settingsCoverDraft = undefined;
  $('settingsOverlay').hidden = false;
  renderSettingsTabs();
  renderSettingsBody();
}

function closeSettings() {
  $('settingsOverlay').hidden = true;
  state.settingsAvatarDraft = undefined;
  state.settingsCoverDraft = undefined;
}

function renderSettingsTabs() {
  document.querySelectorAll('#settingsTabs .settings-tab').forEach((btn) => {
    const active = btn.dataset.settingsTab === state.settingsTab;
    btn.classList.toggle('active', active);
    btn.setAttribute('aria-selected', active ? 'true' : 'false');
  });
}

function renderSettingsBody() {
  const body = $('settingsBody');
  if (!body) return;
  body.textContent = '';
  switch (state.settingsTab) {
    case 'chats':
      buildChatsSettings(body);
      break;
    case 'appearance':
      buildAppearanceSettings(body);
      break;
    case 'notifications':
      buildNotificationsSettings(body);
      break;
    case 'security':
      buildSecuritySettings(body);
      break;
    case 'about':
      buildAboutSettings(body);
      break;
    default:
      buildProfileSettings(body);
      break;
  }
}

function readImageFileAsBase64(file, maxDim = 256) {
  return new Promise((resolve, reject) => {
    if (!file || !String(file.type || '').startsWith('image/')) {
      reject(new Error('Выберите изображение.'));
      return;
    }
    if (file.size > 8 * 1024 * 1024) {
      reject(new Error('Изображение больше 8 МБ.'));
      return;
    }
    const url = URL.createObjectURL(file);
    const img = new Image();
    img.onload = () => {
      try {
        URL.revokeObjectURL(url);
        const scale = Math.min(1, maxDim / Math.max(img.naturalWidth || 1, img.naturalHeight || 1));
        const width = Math.max(1, Math.round((img.naturalWidth || maxDim) * scale));
        const height = Math.max(1, Math.round((img.naturalHeight || maxDim) * scale));
        const canvas = document.createElement('canvas');
        canvas.width = width;
        canvas.height = height;
        const ctx = canvas.getContext('2d');
        ctx.fillStyle = '#ffffff';
        ctx.fillRect(0, 0, width, height);
        ctx.drawImage(img, 0, 0, width, height);
        resolve(canvas.toDataURL('image/jpeg', 0.86).split(',')[1]);
      } catch (err) {
        reject(err);
      }
    };
    img.onerror = () => {
      try { URL.revokeObjectURL(url); } catch { /* ignore */ }
      reject(new Error('Не удалось открыть изображение.'));
    };
    img.src = safeMediaUrl(url);
  });
}

function buildProfileSettings(body) {
  const user = state.user || {};
  const section = settingsSection('Публичный профиль');
  const previewProfile = Object.assign({}, user, {
    avatarBase64: typeof state.settingsAvatarDraft === 'string'
      ? state.settingsAvatarDraft
      : (state.settingsAvatarDraft === null ? '' : (user.avatarBase64 || '')),
  });
  const avatarRow = makeElement('div', 'profile-avatar-row');
  const avatar = makeElement('div', 'avatar');
  fillAvatar(avatar, displayName(previewProfile), previewProfile);
  avatarRow.appendChild(avatar);
  const avatarActions = makeElement('div', 'profile-avatar-actions');
  const file = document.createElement('input');
  file.type = 'file';
  file.accept = 'image/*';
  file.hidden = true;
  const pick = makeElement('button', 'ghost-btn', 'Загрузить фото');
  pick.type = 'button';
  pick.addEventListener('click', () => file.click());
  const removePhoto = makeElement('button', 'ghost-btn', 'Удалить фото');
  removePhoto.type = 'button';
  removePhoto.addEventListener('click', () => {
    state.settingsAvatarDraft = null;
    fillAvatar(avatar, displayName(user), Object.assign({}, user, { avatarBase64: '' }));
  });
  file.addEventListener('change', async () => {
    const selected = file.files && file.files[0];
    file.value = '';
    if (!selected) return;
    try {
      const base64 = await readImageFileAsBase64(selected, 256);
      state.settingsAvatarDraft = base64;
      fillAvatar(avatar, displayName(user), Object.assign({}, user, { avatarBase64: base64 }));
    } catch (err) {
      showToast(err && err.message ? err.message : 'Не удалось прочитать изображение.', 'error');
    }
  });
  avatarActions.appendChild(pick);
  avatarActions.appendChild(removePhoto);
  const historyButton = makeElement('button', 'ghost-btn', '🕘 История аватаров');
  historyButton.type = 'button';
  historyButton.addEventListener('click', () => { openAvatarHistoryOverlay().catch(() => {}); });
  avatarActions.appendChild(historyButton);
  avatarActions.appendChild(file);
  avatarRow.appendChild(avatarActions);
  section.appendChild(avatarRow);

  const coverRow = makeElement('div', 'profile-cover-row');
  const coverPreview = makeElement('div', 'profile-cover-preview');
  const applyCoverPreview = () => {
    const current = state.settingsCoverDraft !== undefined
      ? state.settingsCoverDraft
      : (user.coverBase64 || '');
    const url = current ? avatarDataUrl(current) : null;
    if (url) {
      coverPreview.style.backgroundImage = `url("${url}")`;
      coverPreview.textContent = '';
    } else {
      coverPreview.style.backgroundImage = '';
      coverPreview.textContent = 'Обложка профиля не задана';
    }
  };
  applyCoverPreview();
  const coverFile = document.createElement('input');
  coverFile.type = 'file';
  coverFile.accept = 'image/*';
  coverFile.hidden = true;
  const coverPick = makeElement('button', 'ghost-btn', 'Загрузить обложку');
  coverPick.type = 'button';
  coverPick.addEventListener('click', () => coverFile.click());
  const coverRemove = makeElement('button', 'ghost-btn', 'Удалить обложку');
  coverRemove.type = 'button';
  coverRemove.addEventListener('click', () => {
    state.settingsCoverDraft = null;
    applyCoverPreview();
  });
  coverFile.addEventListener('change', async () => {
    const selected = coverFile.files && coverFile.files[0];
    coverFile.value = '';
    if (!selected) return;
    try {
      const base64 = await readImageFileAsBase64(selected, 720);
      if (base64.length > 1024 * 1024) {
        showToast('Обложка слишком большая (максимум 1 МБ).', 'error', 2800);
        return;
      }
      state.settingsCoverDraft = base64;
      applyCoverPreview();
    } catch (err) {
      showToast(err && err.message ? err.message : 'Не удалось прочитать обложку.', 'error');
    }
  });
  const coverActions = makeElement('div', 'profile-cover-actions');
  coverActions.appendChild(coverPick);
  coverActions.appendChild(coverRemove);
  coverActions.appendChild(coverFile);
  coverRow.appendChild(coverPreview);
  coverRow.appendChild(coverActions);
  section.appendChild(coverRow);
  section.appendChild(makeElement('p', 'settings-hint', 'Имя, тег, описание, аватар и обложка видны другим пользователям. Логин @' + user.username + ' не меняется.'));

  const nicknameInput = document.createElement('input');
  nicknameInput.value = user.nickname || '';
  nicknameInput.maxLength = 64;
  nicknameInput.placeholder = 'Как вас показывать';
  section.appendChild(settingsField('Отображаемое имя', nicknameInput));

  const tagInput = document.createElement('input');
  tagInput.value = user.tag || user.username || '';
  tagInput.maxLength = 32;
  tagInput.autocapitalize = 'none';
  tagInput.spellcheck = false;
  section.appendChild(settingsField('Публичный тег', tagInput, '3–32 символа: латиница, цифры и «_».'));

  const bioInput = document.createElement('textarea');
  bioInput.value = user.bio || '';
  bioInput.maxLength = 500;
  bioInput.rows = 2;
  bioInput.placeholder = 'Несколько слов о себе';
  section.appendChild(settingsField('О себе', bioInput));

  const statusSelect = document.createElement('select');
  for (const value of ['Онлайн', 'Неактивен', 'Занят']) {
    const option = document.createElement('option');
    option.value = value;
    option.textContent = value;
    statusSelect.appendChild(option);
  }
  statusSelect.value = ['Онлайн', 'Неактивен', 'Занят'].includes(user.statusMessage) ? user.statusMessage : 'Онлайн';
  section.appendChild(settingsField('Личный статус', statusSelect));

  const statusInput = document.createElement('input');
  statusInput.value = user.statusText || '';
  statusInput.maxLength = 100;
  statusInput.placeholder = 'Например: 🎧 В дороге';
  section.appendChild(settingsField('Текстовый статус', statusInput, 'До 100 символов. Оставьте пустым, чтобы убрать статус.'));

  const statusExpiresInput = document.createElement('input');
  statusExpiresInput.type = 'datetime-local';
  const existingExpires = Number(user.statusExpiresAtUnixMs) || 0;
  if (existingExpires > Date.now()) statusExpiresInput.value = formatDateTimeLocalInput(existingExpires);
  section.appendChild(settingsField('Статус действует до', statusExpiresInput,
    'Оставьте пустым, чтобы статус не истекал автоматически.'));

  const actions = makeElement('div', 'settings-actions');
  const saveButton = makeElement('button', 'primary-btn', 'Сохранить профиль');
  saveButton.type = 'button';
  const statusBox = makeElement('div', 'settings-status');
  statusBox.setAttribute('role', 'status');
  saveButton.addEventListener('click', async () => {
    if (saveButton.disabled) return;
    const nickname = nicknameInput.value.trim();
    const tag = tagInput.value.trim().replace(/^@/, '');
    const bio = bioInput.value.trim();
    const statusMessage = statusSelect.value;
    const statusText = statusInput.value.trim();
    const statusExpiresValue = statusExpiresInput.value;
    const statusExpiresAtUnixMs = statusExpiresValue ? new Date(statusExpiresValue).getTime() : 0;
    if (nickname.length > 64) {
      statusBox.className = 'settings-status error';
      statusBox.textContent = 'Имя не длиннее 64 символов.';
      return;
    }
    if (!/^[A-Za-z0-9_]{3,32}$/.test(tag)) {
      statusBox.className = 'settings-status error';
      statusBox.textContent = 'Тег: 3–32 символа, латиница, цифры и «_».';
      return;
    }
    if (bio.length > 500) {
      statusBox.className = 'settings-status error';
      statusBox.textContent = 'Описание не длиннее 500 символов.';
      return;
    }
    if (statusText.length > 100) {
      statusBox.className = 'settings-status error';
      statusBox.textContent = 'Текстовый статус не длиннее 100 символов.';
      return;
    }
    if (statusExpiresValue && (!Number.isFinite(statusExpiresAtUnixMs) || statusExpiresAtUnixMs <= Date.now())) {
      statusBox.className = 'settings-status error';
      statusBox.textContent = 'Время окончания статуса должно быть в будущем.';
      return;
    }
    saveButton.disabled = true;
    statusBox.className = 'settings-status';
    statusBox.textContent = 'Сохранение…';
    try {
      let avatarValue = user.avatarBase64 || '';
      if (state.settingsAvatarDraft === null) avatarValue = '';
      else if (typeof state.settingsAvatarDraft === 'string') avatarValue = state.settingsAvatarDraft;
      let coverValue = user.coverBase64 || '';
      if (state.settingsCoverDraft === null) coverValue = '';
      else if (typeof state.settingsCoverDraft === 'string') coverValue = state.settingsCoverDraft;
      const updated = await api('/api/users/me/profile', {
        method: 'PUT',
        body: {
          nickname,
          tag,
          bio,
          avatarBase64: avatarValue,
          statusMessage,
          statusText,
          statusExpiresAtUnixMs: statusText ? statusExpiresAtUnixMs : 0,
          coverBase64: coverValue,
        },
      });
      if (updated && typeof updated === 'object') {
        state.user = Object.assign({}, state.user, updated);
      }
      state.settingsAvatarDraft = undefined;
      state.settingsCoverDraft = undefined;
      renderSelf();
      renderConversations();
      renderSettingsBody();
      showToast('Профиль обновлён', 'ok', 1800);
    } catch (err) {
      saveButton.disabled = false;
      statusBox.className = 'settings-status error';
      statusBox.textContent = err && err.message ? err.message : 'Не удалось сохранить профиль.';
    }
  });
  actions.appendChild(saveButton);
  actions.appendChild(statusBox);
  section.appendChild(actions);
  body.appendChild(section);
}

function buildChatsSettings(body) {
  const behavior = settingsSection('Сообщения и медиа');
  behavior.appendChild(settingsSwitch(
    'Отправлять по Enter',
    state.settings.enterToSend,
    (value) => updateSetting('enterToSend', value),
    'Если выключено, Enter переносит строку, а отправка — Ctrl+Enter.'
  ));
  const autoMode = state.settings.autoLoadMode || (state.settings.autoLoadMedia === false ? 'off' : 'all');
  behavior.appendChild(settingsControlRow(
    'Автозагрузка вложений',
    settingsSegmented([
      { value: 'all', label: 'Все' },
      { value: 'images', label: 'Только фото' },
      { value: 'off', label: 'Выкл' },
    ], autoMode, (value) => {
      updateSetting('autoLoadMode', value);
      state.settings.autoLoadMedia = value !== 'off';
      saveSettings();
      if (value === 'off') {
        clearTimeout(state.autoLoadTimer);
        state.autoLoadTimer = null;
      } else {
        scheduleAutoLoadImages();
      }
    }),
    'Фото до 15 МБ и файлы до 20 МБ. «Только фото» отключает автозагрузку видео, аудио и документов.'
  ));
  body.appendChild(behavior);

  const chatBehavior = settingsSection('Поведение чатов');
  chatBehavior.appendChild(settingsSwitch(
    'Черновики в списке чатов',
    state.settings.draftsInList !== false,
    (value) => { updateSetting('draftsInList', value); renderConversations(); },
    'Показывать сохранённый черновик в превью диалога.'
  ));
  chatBehavior.appendChild(settingsSwitch(
    'Отправлять отметки о прочтении',
    state.settings.sendReadReceipts !== false,
    (value) => updateSetting('sendReadReceipts', value),
    'Если выключено, собеседник не получит статус «прочитано».'
  ));
  chatBehavior.appendChild(settingsSwitch(
    'Отправлять статус «печатает…»',
    state.settings.sendTyping !== false,
    (value) => updateSetting('sendTyping', value),
    'Если выключено, собеседник не увидит индикатор набора текста.'
  ));
  body.appendChild(chatBehavior);

  const draftsSection = settingsSection('Черновики');
  draftsSection.appendChild(makeElement('p', 'settings-hint', 'Неотправленный текст хранится только в зашифрованном локальном кэше этого браузера и отдельно для каждого чата.'));
  const count = Object.values(state.drafts).filter((value) => value && value.trim()).length;
  draftsSection.appendChild(makeElement('p', 'settings-hint', 'Сохранено черновиков: ' + count));
  const clearButton = makeElement('button', 'ghost-btn', 'Очистить все черновики');
  clearButton.type = 'button';
  clearButton.disabled = count === 0;
  clearButton.addEventListener('click', () => {
    state.drafts = {};
    if (state.activeKey && !state.editing) {
      $('messageInput').value = '';
      autoResizeInput();
    }
    saveCacheSoon();
    renderConversations();
    renderSettingsBody();
    showToast('Черновики очищены', 'ok', 1600);
  });
  draftsSection.appendChild(clearButton);
  body.appendChild(draftsSection);
}

function buildAppearanceSettings(body) {
  const themeSection = settingsSection('Тема интерфейса');
  themeSection.appendChild(settingsControlRow(
    'Оформление',
    settingsSegmented([
      { value: 'dark', label: 'Тёмная' },
      { value: 'light', label: 'Светлая' },
      { value: 'system', label: 'Системная' },
    ], state.settings.theme, (value) => {
      updateSetting('theme', value);
      applySettings();
    })
  ));
  body.appendChild(themeSection);

  const accentSection = settingsSection('Акцентный цвет');
  const swatches = makeElement('div', 'accent-swatches');
  for (const accent of [
    { value: 'blue', label: 'Синий' },
    { value: 'violet', label: 'Фиолетовый' },
    { value: 'emerald', label: 'Изумрудный' },
    { value: 'amber', label: 'Янтарный' },
    { value: 'rose', label: 'Розовый' },
    { value: 'cyan', label: 'Бирюзовый' },
  ]) {
    const button = makeElement('button', 'accent-swatch' + ((state.settings.accent || 'blue') === accent.value ? ' active' : ''));
    button.type = 'button';
    const dot = makeElement('span', 'accent-dot accent-' + accent.value);
    button.appendChild(dot);
    button.appendChild(makeElement('span', null, accent.label));
    button.addEventListener('click', () => {
      updateSetting('accent', accent.value);
      applySettings();
      for (const sibling of swatches.children) sibling.classList.toggle('active', sibling === button);
    });
    swatches.appendChild(button);
  }
  accentSection.appendChild(swatches);
  body.appendChild(accentSection);

  const wallpaperSection = settingsSection('Фон чата');
  const previewSection = settingsSection('Предпросмотр');
  const preview = makeElement('div', 'appearance-preview wallpaper-' + (state.settings.wallpaper || 'default'));
  preview.appendChild(makeElement('div', 'preview-bubble in', 'Привет! Так выглядит сообщение в выбранной теме.'));
  preview.appendChild(makeElement('div', 'preview-bubble out', 'Отлично, теперь интерфейс настроен под меня 👍'));
  wallpaperSection.appendChild(settingsSegmented([
    { value: 'default', label: 'Стандарт' },
    { value: 'graphite', label: 'Графит' },
    { value: 'ocean', label: 'Океан' },
    { value: 'forest', label: 'Лес' },
    { value: 'sunset', label: 'Закат' },
    { value: 'none', label: 'Без обоев' },
  ], state.settings.wallpaper || 'default', (value) => {
    updateSetting('wallpaper', value);
    applySettings();
    preview.className = 'appearance-preview wallpaper-' + value;
  }));
  body.appendChild(wallpaperSection);

  const messagesSection = settingsSection('Сообщения и анимации');
  const range = document.createElement('input');
  range.type = 'range';
  range.min = '12';
  range.max = '20';
  range.step = '1';
  range.value = String(Number(state.settings.fontSize) || 14);
  const rangeValue = makeElement('span', 'settings-hint', range.value + ' px');
  range.addEventListener('input', () => {
    updateSetting('fontSize', Number(range.value) || 14);
    rangeValue.textContent = range.value + ' px';
  });
  messagesSection.appendChild(settingsField('Размер текста сообщений', range));
  messagesSection.appendChild(rangeValue);
  messagesSection.appendChild(settingsControlRow(
    'Плотность чата',
    settingsSegmented([
      { value: 'cozy', label: 'Обычная' },
      { value: 'compact', label: 'Компактная' },
    ], state.settings.density, (value) => {
      updateSetting('density', value);
      applySettings();
    })
  ));
  messagesSection.appendChild(settingsSwitch(
    'Уменьшить анимации',
    state.settings.reduceMotion,
    (value) => { updateSetting('reduceMotion', value); applySettings(); },
    'Отключает плавные переходы и анимации интерфейса.'
  ));
  body.appendChild(messagesSection);

  previewSection.appendChild(preview);
  body.appendChild(previewSection);
}

function notificationStatusText() {
  if (!('Notification' in window)) return 'Браузер не поддерживает системные уведомления.';
  if (Notification.permission === 'granted') return 'Системные уведомления разрешены.';
  if (Notification.permission === 'denied') return 'Уведомления запрещены в настройках браузера для этого сайта.';
  return 'Уведомления ещё не разрешены.';
}

function buildNotificationsSettings(body) {
  const section = settingsSection('Уведомления о новых сообщениях');
  const status = makeElement('p', 'notify-permission', notificationStatusText());
  section.appendChild(status);
  if ('Notification' in window && Notification.permission === 'default') {
    const ask = makeElement('button', 'ghost-btn', 'Разрешить уведомления');
    ask.type = 'button';
    ask.addEventListener('click', async () => {
      try {
        const permission = await Notification.requestPermission();
        status.textContent = notificationStatusText();
        if (permission === 'granted') showToast('Уведомления разрешены', 'ok', 1800);
      } catch {
        showToast('Не удалось запросить разрешение.', 'error');
      }
    });
    section.appendChild(ask);
  }
  section.appendChild(settingsSwitch('Показывать уведомления', state.settings.notify, (value) => updateSetting('notify', value)));
  section.appendChild(settingsSwitch('Звук уведомлений', state.settings.sound, (value) => updateSetting('sound', value)));
  const test = makeElement('button', 'ghost-btn', 'Проверить уведомление');
  test.type = 'button';
  test.addEventListener('click', async () => {
    if ('Notification' in window && Notification.permission === 'default') {
      try { await Notification.requestPermission(); } catch { /* ignore */ }
    }
    if (state.settings.sound) playNotificationSound();
    if ('Notification' in window && Notification.permission === 'granted') {
      try {
        new Notification('SecureChat', { body: 'Уведомления работают', icon: '/app/icons/icon-192.png', silent: true });
      } catch { /* ignore */ }
    } else {
      showToast('Системные уведомления недоступны — проверьте разрешение в браузере.', 'error', 4500);
    }
    status.textContent = notificationStatusText();
  });
  section.appendChild(test);
  section.appendChild(makeElement('p', 'settings-hint', 'Уведомления работают, пока открыт Web-клиент (вкладка или установленное PWA). Системные push-уведомления при закрытом браузере требуют отдельной настройки push-сервера.'));
  body.appendChild(section);
}

async function loadSessionsIntoSettings(container) {
  if (!container) return;
  container.textContent = '';
  container.appendChild(makeElement('p', 'settings-hint', 'Загрузка сессий…'));
  try {
    const data = await api('/api/auth/sessions');
    const sessions = Array.isArray(data && data.sessions) ? data.sessions : [];
    container.textContent = '';
    if (sessions.length === 0) {
      container.appendChild(makeElement('p', 'settings-hint', 'Активных сессий нет.'));
      return;
    }
    const trustedSessions = loadTrustedSessions();
    const activeTrusted = new Set();
    for (const session of sessions) {
      const trustedHash = await trustedSessionHash(session.deviceId || session.id);
      const isTrusted = trustedSessions.has(trustedHash);
      if (isTrusted) activeTrusted.add(trustedHash);
      const item = makeElement('div', 'session-item');
      const meta = makeElement('div', 'session-meta');
      const title = makeElement('div', 'session-title', (session.deviceName || session.platform || 'Устройство') + ' · ' + (session.platform || 'Web'));
      if (session.isCurrent) title.appendChild(makeElement('span', 'badge-current', 'это устройство'));
      if (isTrusted) title.appendChild(makeElement('span', 'badge-current', '★ доверенное'));
      meta.appendChild(title);
      const details = [
        session.appVersion ? String(session.appVersion) : '',
        'создана ' + formatDateTime(session.createdAtUnixMs),
        'активна ' + formatDateTime(session.lastSeenAtUnixMs),
      ].filter(Boolean).join(' · ');
      meta.appendChild(makeElement('div', 'session-sub', details));
      item.appendChild(meta);
      if (!session.isCurrent) {
        const revoke = makeElement('button', 'ghost-btn', 'Завершить');
        revoke.type = 'button';
        revoke.addEventListener('click', async () => {
          revoke.disabled = true;
          try {
            await api('/api/auth/sessions/' + encodeURIComponent(session.id), { method: 'DELETE' });
            showToast('Сессия завершена', 'ok', 1600);
            await loadSessionsIntoSettings(container);
          } catch (err) {
            revoke.disabled = false;
            showToast(err && err.message ? err.message : 'Не удалось завершить сессию.', 'error');
          }
        });
        item.appendChild(revoke);
      }
      const trust = makeElement('button', 'ghost-btn', isTrusted ? 'Снять доверие' : 'Доверять');
      trust.type = 'button';
      trust.addEventListener('click', async () => {
        const next = loadTrustedSessions();
        if (next.has(trustedHash)) next.delete(trustedHash);
        else next.add(trustedHash);
        await saveTrustedSessions(next);
        showToast(next.has(trustedHash) ? 'Устройство помечено как доверенное' : 'Отметка доверия снята', 'ok', 1700);
        await loadSessionsIntoSettings(container);
      });
      item.appendChild(trust);
      container.appendChild(item);
    }
    const orphanTrusted = Array.from(trustedSessions)
      .filter((hash) => /^[A-Fa-f0-9]{64}$/.test(hash) && !activeTrusted.has(hash));
    if (orphanTrusted.length > 0) {
      container.appendChild(makeElement('div', 'session-title', 'Доверенные устройства без активной сессии'));
      for (const hash of orphanTrusted) {
        const item = makeElement('div', 'session-item');
        item.appendChild(makeElement('div', 'session-meta', 'Доверенное устройство · ' + hash.slice(0, 12) + '…'));
        const remove = makeElement('button', 'ghost-btn', 'Снять доверие');
        remove.type = 'button';
        remove.addEventListener('click', async () => {
          const next = loadTrustedSessions();
          next.delete(hash);
          await saveTrustedSessions(next);
          showToast('Отметка доверия снята', 'ok', 1700);
          await loadSessionsIntoSettings(container);
        });
        item.appendChild(remove);
        container.appendChild(item);
      }
    }
  } catch (err) {
    container.textContent = '';
    container.appendChild(makeElement('p', 'settings-status error', err && err.message ? err.message : 'Не удалось загрузить сессии.'));
  }
}

async function reconnectHubWithCurrentToken() {
  if (state.hub) {
    try { await state.hub.stop(); } catch { /* ignore */ }
    state.hub = null;
  }
  try {
    await connectHub();
    await applyPresenceSetting();
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось переподключиться.', 'error', 5000);
  }
}

async function revokeOtherSessionsFromSettings(container) {
  if (!window.confirm('Завершить все остальные сессии? Текущее устройство останется в системе.')) return;
  try {
    const resp = await api('/api/auth/sessions/revoke-others', { method: 'POST', body: deviceInfo() });
    if (resp && resp.token) state.token = resp.token;
    await reconnectHubWithCurrentToken();
    showToast('Другие сессии завершены', 'ok', 1800);
    await loadSessionsIntoSettings(container);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось завершить другие сессии.', 'error', 5000);
  }
}

async function changePassword(currentPassword, newPassword) {
  const username = state.user.username;
  const currentAuthSecret = await SC.deriveAuthSecret(currentPassword, username);
  const newAuthSecret = await SC.deriveAuthSecret(newPassword, username);
  const resp = await api('/api/auth/change-password', {
    method: 'POST',
    body: { currentAuthSecret, newAuthSecret },
  });
  if (!resp || !resp.token) throw new Error('Сервер не выдал новый токен.');
  state.token = resp.token;

  let saved = false;
  for (let attempt = 0; attempt < 3 && !saved; attempt++) {
    try {
      const backup = await SC.encryptIdentityBackup(state.identity, username, newPassword);
      const fingerprint = await SC.fingerprintFromPublicKey(state.identity.signingPublicKey);
      await api('/api/users/me/identity', {
        method: 'PUT',
        rawBody: new TextEncoder().encode(backup),
        contentType: 'application/octet-stream',
        headers: { 'X-Identity-Fingerprint': fingerprint },
      });
      saved = true;
    } catch {
      if (attempt < 2) await new Promise((resolve) => setTimeout(resolve, 600));
    }
  }
  if (!saved) {
    throw new Error('Пароль изменён, но резервную копию ключей не удалось обновить. Не выходите из аккаунта и попробуйте сохранить копию ещё раз.');
  }

  state.password = newPassword;
  clearTimeout(state.saveTimer);
  state.saveTimer = null;
  try {
    if (state.cacheDataKey) localStorage.removeItem(state.cacheDataKey);
    if (state.cacheSaltKey) localStorage.removeItem(state.cacheSaltKey);
  } catch { /* ignore */ }
  await initCache(newPassword);
  await saveCacheNow();
  await reconnectHubWithCurrentToken();
  renderSelf();
}

function buildSecuritySettings(body) {
  const hiddenSection = settingsSection('Скрытые чаты');
  const hiddenCount = Array.from(state.conversations.values()).filter((conv) => conv.hidden).length;
  hiddenSection.appendChild(makeElement('p', 'settings-hint',
    `PIN скрытых чатов: ${hasHiddenPin() ? 'задан' : 'не задан'} · скрытых чатов: ${hiddenCount}. Скрытые чаты не показываются в общем списке, поиске и счётчике непрочитанных.`));
  const hiddenActions = makeElement('div', 'settings-actions');
  const pinButton = makeElement('button', 'ghost-btn', hasHiddenPin() ? 'Изменить PIN' : 'Задать PIN');
  pinButton.type = 'button';
  pinButton.addEventListener('click', () => { configureHiddenPin().catch(() => {}); });
  hiddenActions.appendChild(pinButton);
  if (hiddenCount > 0 && hasHiddenPin()) {
    const openHidden = makeElement('button', 'ghost-btn', 'Открыть скрытые чаты');
    openHidden.type = 'button';
    openHidden.addEventListener('click', () => {
      promptUnlockHiddenChats().then((ok) => {
        if (!ok) return;
        state.hiddenUnlocked = true;
        state.folderFilter = 'hidden';
        closeSettings();
        renderFolderTabs();
        renderConversations();
      }).catch(() => {});
    });
    hiddenActions.appendChild(openHidden);
  }
  hiddenSection.appendChild(hiddenActions);
  hiddenSection.appendChild(makeElement('p', 'settings-hint', 'PIN хранится только в этом браузере. Для скрытия чата используйте меню «⋯» рядом с чатом.'));
  body.appendChild(hiddenSection);

  const blockedSection = settingsSection('Заблокированные пользователи');
  const blockedNames = Array.from(state.blocked);
  if (blockedNames.length === 0) {
    blockedSection.appendChild(makeElement('p', 'settings-hint', 'Нет заблокированных пользователей. Заблокировать собеседника можно в меню «⋯» рядом с чатом.'));
  } else {
    for (const blockedKey of blockedNames) {
      const conv = state.conversations.get(blockedKey);
      const item = makeElement('div', 'session-item');
      item.appendChild(makeElement('div', 'session-meta', '@' + (conv ? conv.profile.username : blockedKey)));
      const unblock = makeElement('button', 'ghost-btn', 'Разблокировать');
      unblock.type = 'button';
      unblock.addEventListener('click', () => {
        if (conv) toggleBlockedConversation(conv);
        else {
          state.blocked.delete(blockedKey);
          saveCacheSoon();
          renderSettingsBody();
        }
      });
      item.appendChild(unblock);
      blockedSection.appendChild(item);
    }
  }
  body.appendChild(blockedSection);

  const privacy = settingsSection('Приватность');
  privacy.appendChild(settingsSwitch(
    'Скрывать статус «онлайн»',
    state.settings.hidePresence,
    async (value) => {
      updateSetting('hidePresence', value);
      await applyPresenceSetting();
      showToast(value ? 'Статус скрыт от других пользователей' : 'Статус снова виден', 'ok', 1800);
    },
    'Другие пользователи не будут видеть ваш онлайн-статус.'
  ));
  privacy.appendChild(settingsSwitch(
    'Скрывать текст в уведомлениях',
    state.settings.hideNotificationPreview,
    (value) => updateSetting('hideNotificationPreview', value),
    'В системных уведомлениях будет показываться только «Новое сообщение».'
  ));
  privacy.appendChild(settingsSwitch(
    'Размывать чат при потере фокуса',
    state.settings.blurOnBlur,
    (value) => {
      updateSetting('blurOnBlur', value);
      applyPrivacyBlur();
    },
    'Содержимое скрывается, когда окно браузера неактивно.'
  ));
  const autoLogoutSelect = document.createElement('select');
  for (const [value, label] of [
    ['0', 'Никогда'],
    ['5', 'Через 5 минут'],
    ['15', 'Через 15 минут'],
    ['30', 'Через 30 минут'],
    ['60', 'Через 60 минут'],
  ]) {
    const option = document.createElement('option');
    option.value = value;
    option.textContent = label;
    autoLogoutSelect.appendChild(option);
  }
  autoLogoutSelect.value = String(Number(state.settings.autoLogoutMinutes) || 0);
  autoLogoutSelect.addEventListener('change', () => {
    updateSetting('autoLogoutMinutes', Number(autoLogoutSelect.value) || 0);
    resetAutoLogoutTimer();
    showToast(Number(autoLogoutSelect.value) > 0 ? 'Автовыход по бездействию включён' : 'Автовыход отключён', 'ok', 1600);
  });
  privacy.appendChild(settingsField(
    'Автовыход при бездействии',
    autoLogoutSelect,
    'Завершает сессию, если в браузере не было активности указанное время.'
  ));
  body.appendChild(privacy);

  const dataSection = settingsSection('Ключи и локальные данные');
  dataSection.appendChild(makeElement('p', 'settings-hint', 'Отпечаток ключа: ' + ((state.user && state.user.fingerprint) || '—')));
  const backupActions = makeElement('div', 'settings-actions');
  const backupButton = makeElement('button', 'ghost-btn', 'Пересохранить копию ключей');
  backupButton.type = 'button';
  const backupStatus = makeElement('span', 'settings-status');
  backupStatus.setAttribute('role', 'status');
  backupButton.addEventListener('click', async () => {
    if (backupButton.disabled) return;
    backupButton.disabled = true;
    backupStatus.className = 'settings-status';
    backupStatus.textContent = 'Шифрование и сохранение…';
    try {
      await backupIdentityNow();
      backupStatus.className = 'settings-status ok';
      backupStatus.textContent = 'Копия ключей обновлена на сервере.';
      showToast('Резервная копия ключей обновлена', 'ok', 1800);
    } catch (err) {
      backupStatus.className = 'settings-status error';
      backupStatus.textContent = err && err.message ? err.message : 'Не удалось сохранить копию ключей.';
    } finally {
      backupButton.disabled = false;
    }
  });
  backupActions.appendChild(backupButton);
  backupActions.appendChild(backupStatus);
  dataSection.appendChild(backupActions);
  dataSection.appendChild(makeElement('p', 'settings-hint', 'Копия ключей шифруется паролем и нужна для входа в Web на новом устройстве. Экспорт SCKEY1 можно сохранить в надёжном месте.'));

  const backupPass = document.createElement('input');
  backupPass.type = 'password';
  backupPass.autocomplete = 'new-password';
  backupPass.placeholder = 'Пароль бэкапа';
  backupPass.maxLength = 256;
  const backupPayload = document.createElement('textarea');
  backupPayload.rows = 3;
  backupPayload.placeholder = 'Вставьте бэкап SCKEY1 сюда';
  backupPayload.spellcheck = false;
  backupPayload.maxLength = 20000;
  dataSection.appendChild(settingsField('Пароль бэкапа', backupPass));
  dataSection.appendChild(settingsField('Бэкап SCKEY1', backupPayload));

  const keyActions = makeElement('div', 'settings-actions');
  const keyStatus = makeElement('span', 'settings-status');
  keyStatus.setAttribute('role', 'status');
  const setKeyStatus = (text, kind = '') => {
    keyStatus.className = 'settings-status' + (kind ? ' ' + kind : '');
    keyStatus.textContent = text || '';
  };
  const exportKeys = makeElement('button', 'ghost-btn', 'Экспорт ключей');
  exportKeys.type = 'button';
  exportKeys.addEventListener('click', async () => {
    if (exportKeys.disabled) return;
    const pass = backupPass.value;
    if (!pass) { setKeyStatus('Введите пароль бэкапа.', 'error'); return; }
    exportKeys.disabled = true;
    setKeyStatus('Шифрование…');
    try {
      const payload = await SC.encryptIdentityBackup(state.identity, state.user.username, pass);
      backupPayload.value = payload;
      try { await navigator.clipboard.writeText(payload); } catch { /* ignore */ }
      setKeyStatus('Зашифрованный бэкап скопирован в буфер. Сохраните его в безопасном месте.', 'ok');
    } catch (err) {
      setKeyStatus(err && err.message ? err.message : 'Не удалось экспортировать ключи.', 'error');
    } finally {
      exportKeys.disabled = false;
    }
  });
  const checkKeys = makeElement('button', 'ghost-btn', 'Проверить бэкап');
  checkKeys.type = 'button';
  checkKeys.addEventListener('click', async () => {
    if (checkKeys.disabled) return;
    const pass = backupPass.value;
    const payload = backupPayload.value.trim();
    if (!pass) { setKeyStatus('Введите пароль бэкапа.', 'error'); return; }
    if (!payload) { setKeyStatus('Вставьте бэкап SCKEY1.', 'error'); return; }
    checkKeys.disabled = true;
    setKeyStatus('Проверка…');
    try {
      const wrapper = await SC.decryptIdentityBackup(payload, pass);
      const identity = normalizePairingIdentity(wrapper.identity);
      const ok = !!identity && keyOf(wrapper.username || '') === keyOf(state.user.username) &&
        identity.signingPublicKey === state.user.signingPublicKey &&
        identity.encryptionPublicKey === state.user.encryptionPublicKey;
      setKeyStatus(ok ? 'Бэкап проверен: шифрование и пароль корректны.' : 'Проверка не удалась: ключи не совпадают.', ok ? 'ok' : 'error');
    } catch (err) {
      setKeyStatus(err && err.message ? err.message : 'Не удалось проверить бэкап.', 'error');
    } finally {
      checkKeys.disabled = false;
    }
  });
  const importKeys = makeElement('button', 'ghost-btn', 'Импорт ключей');
  importKeys.type = 'button';
  importKeys.addEventListener('click', async () => {
    if (importKeys.disabled) return;
    const pass = backupPass.value;
    const payload = backupPayload.value.trim();
    if (!pass) { setKeyStatus('Введите пароль бэкапа.', 'error'); return; }
    if (!payload) { setKeyStatus('Вставьте бэкап SCKEY1.', 'error'); return; }
    if (!window.confirm('Импорт заменит ключи на этом устройстве. Продолжить?')) return;
    importKeys.disabled = true;
    setKeyStatus('Расшифровка и проверка…');
    try {
      const wrapper = await SC.decryptIdentityBackup(payload, pass);
      if (keyOf(wrapper.username || '') !== keyOf(state.user.username)) throw new Error('Бэкап от другого аккаунта.');
      const identity = normalizePairingIdentity(wrapper.identity);
      if (!identity) throw new Error('Бэкап ключей неполный.');
      if ((state.user.signingPublicKey && identity.signingPublicKey !== state.user.signingPublicKey) ||
          (state.user.encryptionPublicKey && identity.encryptionPublicKey !== state.user.encryptionPublicKey)) {
        throw new Error('Ключи из бэкапа не совпадают с ключами аккаунта.');
      }
      state.identity = identity;
      await backupIdentityNow();
      saveCacheSoon();
      backupPass.value = '';
      setKeyStatus('Ключи восстановлены. Резервная копия на сервере обновлена.', 'ok');
      showToast('Ключи импортированы', 'ok', 2000);
    } catch (err) {
      setKeyStatus(err && err.message ? err.message : 'Не удалось импортировать ключи.', 'error');
    } finally {
      importKeys.disabled = false;
    }
  });
  keyActions.appendChild(exportKeys);
  keyActions.appendChild(checkKeys);
  keyActions.appendChild(importKeys);
  dataSection.appendChild(keyActions);
  dataSection.appendChild(keyStatus);
  dataSection.appendChild(settingsSwitch(
    'Очищать локальный кэш при выходе',
    state.settings.clearCacheOnLogout,
    (value) => updateSetting('clearCacheOnLogout', value),
    'Удаляет зашифрованный кэш сообщений, папки и черновики из этого браузера при выходе.'
  ));
  body.appendChild(dataSection);

  const recoverySection = settingsSection('Резервный код');
  recoverySection.appendChild(makeElement('p', 'settings-hint',
    'Сид-код нужен для сброса пароля без почты. Он хранится только в зашифрованном кэше этого браузера.'));
  const recoveryInfo = makeElement('p', 'settings-hint', '');
  const updateRecoveryInfo = () => {
    recoveryInfo.textContent = state.recoveryCode
      ? 'Сид-код сохранён в этом браузере.'
      : 'На этом устройстве сид-код не сохранён. Выпустите новый — старый перестанет работать.';
  };
  updateRecoveryInfo();
  recoverySection.appendChild(recoveryInfo);
  const showRecoveryBtn = makeElement('button', 'ghost-btn', 'Скачать сид-код');
  showRecoveryBtn.type = 'button';
  showRecoveryBtn.addEventListener('click', async () => {
    if (!state.recoveryCode) {
      showToast('На этом устройстве код не сохранён. Выпустите новый.', 'error', 3400);
      return;
    }
    await showRecoveryModal(state.recoveryCode, state.user.username);
  });
  const regenPass = document.createElement('input');
  regenPass.type = 'password';
  regenPass.autocomplete = 'current-password';
  regenPass.placeholder = 'Введите текущий пароль';
  regenPass.maxLength = 256;
  recoverySection.appendChild(settingsField('Текущий пароль для перевыпуска', regenPass, 'Старый сид-код перестанет работать.'));
  const regenActions = makeElement('div', 'settings-actions');
  const regenBtn = makeElement('button', 'ghost-btn', 'Новый сид-код');
  regenBtn.type = 'button';
  const regenStatus = makeElement('span', 'settings-status');
  regenStatus.setAttribute('role', 'status');
  regenBtn.addEventListener('click', async () => {
    if (regenBtn.disabled) return;
    const pass = regenPass.value;
    if (pass.length < 8) {
      regenStatus.className = 'settings-status error';
      regenStatus.textContent = 'Введите текущий пароль.';
      return;
    }
    regenBtn.disabled = true;
    regenStatus.className = 'settings-status';
    regenStatus.textContent = 'Выпуск нового сид-кода…';
    try {
      const currentAuthSecret = await SC.deriveAuthSecret(pass, state.user.username);
      const resp = await api('/api/auth/recovery/regenerate', {
        method: 'POST',
        body: { currentAuthSecret },
      });
      const code = resp && resp.recoveryCode ? String(resp.recoveryCode) : '';
      if (!code) throw new Error('Сервер не выдал новый сид-код.');
      state.recoveryCode = code;
      regenPass.value = '';
      saveCacheSoon();
      updateRecoveryInfo();
      regenStatus.className = 'settings-status ok';
      regenStatus.textContent = 'Новый сид-код выпущен.';
      await showRecoveryModal(code, state.user.username);
    } catch (err) {
      regenStatus.className = 'settings-status error';
      regenStatus.textContent = err && err.message ? err.message : 'Не удалось выпустить новый код.';
    } finally {
      regenBtn.disabled = false;
    }
  });
  regenActions.appendChild(showRecoveryBtn);
  regenActions.appendChild(regenBtn);
  recoverySection.appendChild(regenActions);
  recoverySection.appendChild(regenStatus);
  body.appendChild(recoverySection);

  const passwordSection = settingsSection('Сменить пароль');
  passwordSection.appendChild(makeElement('p', 'settings-hint', 'После смены пароля другие сессии завершаются, а локальный кэш и резервная копия ключей перешифровываются новым паролем.'));
  const currentInput = document.createElement('input');
  currentInput.type = 'password';
  currentInput.autocomplete = 'current-password';
  currentInput.placeholder = 'Текущий пароль';
  currentInput.maxLength = 256;
  const newInput = document.createElement('input');
  newInput.type = 'password';
  newInput.autocomplete = 'new-password';
  newInput.placeholder = 'Новый пароль (не короче 8 символов)';
  newInput.maxLength = 256;
  const confirmInput = document.createElement('input');
  confirmInput.type = 'password';
  confirmInput.autocomplete = 'new-password';
  confirmInput.placeholder = 'Повторите новый пароль';
  confirmInput.maxLength = 256;
  passwordSection.appendChild(settingsField('Текущий пароль', currentInput));
  passwordSection.appendChild(settingsField('Новый пароль', newInput));
  passwordSection.appendChild(settingsField('Повтор нового пароля', confirmInput));
  const passwordActions = makeElement('div', 'settings-actions');
  const passwordButton = makeElement('button', 'primary-btn', 'Сменить пароль');
  passwordButton.type = 'button';
  const passwordStatus = makeElement('div', 'settings-status');
  passwordStatus.setAttribute('role', 'status');
  passwordButton.addEventListener('click', async () => {
    if (passwordButton.disabled) return;
    const current = currentInput.value;
    const next = newInput.value;
    if (!current) {
      passwordStatus.className = 'settings-status error';
      passwordStatus.textContent = 'Введите текущий пароль.';
      return;
    }
    if (next.length < 8) {
      passwordStatus.className = 'settings-status error';
      passwordStatus.textContent = 'Новый пароль должен быть не короче 8 символов.';
      return;
    }
    if (next !== confirmInput.value) {
      passwordStatus.className = 'settings-status error';
      passwordStatus.textContent = 'Новые пароли не совпадают.';
      return;
    }
    if (next === current) {
      passwordStatus.className = 'settings-status error';
      passwordStatus.textContent = 'Новый пароль должен отличаться от текущего.';
      return;
    }
    passwordButton.disabled = true;
    passwordStatus.className = 'settings-status';
    passwordStatus.textContent = 'Смена пароля и перешифрование…';
    try {
      await changePassword(current, next);
      currentInput.value = '';
      newInput.value = '';
      confirmInput.value = '';
      passwordStatus.className = 'settings-status ok';
      passwordStatus.textContent = 'Пароль изменён, ключи и кэш перешифрованы.';
      showToast('Пароль изменён', 'ok', 2200);
    } catch (err) {
      passwordStatus.className = 'settings-status error';
      passwordStatus.textContent = err && err.message ? err.message : 'Не удалось сменить пароль.';
    } finally {
      passwordButton.disabled = false;
    }
  });
  passwordActions.appendChild(passwordButton);
  passwordActions.appendChild(passwordStatus);
  passwordSection.appendChild(passwordActions);
  body.appendChild(passwordSection);

  const sessionsSection = settingsSection('Устройства и сеансы');
  sessionsSection.appendChild(makeElement('p', 'settings-hint',
    'Здесь перечислены устройства, на которых выполнен вход. Чтобы привязать новое устройство, откройте на нём Web → «Войти по QR», а на доверенном PC/Android — «Настройки → Устройства и сеансы → Привязать новое устройство». Отметки доверия хранятся только в этом браузере.'));
  const sessionsBox = makeElement('div');
  sessionsBox.style.display = 'flex';
  sessionsBox.style.flexDirection = 'column';
  sessionsBox.style.gap = '8px';
  sessionsSection.appendChild(sessionsBox);
  const sessionActions = makeElement('div', 'settings-actions');
  const revokeOthers = makeElement('button', 'ghost-btn', 'Завершить другие сессии');
  revokeOthers.type = 'button';
  revokeOthers.addEventListener('click', () => { revokeOtherSessionsFromSettings(sessionsBox); });
  const logoutAll = makeElement('button', 'ghost-btn danger-btn', 'Выйти на всех устройствах');
  logoutAll.type = 'button';
  logoutAll.addEventListener('click', async () => {
    if (!window.confirm('Выйти на всех устройствах, включая это? Потребуется снова войти.')) return;
    try {
      await api('/api/auth/revoke-all', { method: 'POST' });
      showToast('Вы вышли на всех устройствах', 'ok', 2000);
      await resetForAuth();
    } catch (err) {
      showToast(err && err.message ? err.message : 'Не удалось выйти на всех устройствах.', 'error');
    }
  });
  const refreshSessions = makeElement('button', 'ghost-btn', 'Обновить список');
  refreshSessions.type = 'button';
  refreshSessions.addEventListener('click', () => { loadSessionsIntoSettings(sessionsBox); });
  const clearTrust = makeElement('button', 'ghost-btn', 'Снять все отметки доверия');
  clearTrust.type = 'button';
  clearTrust.addEventListener('click', async () => {
    await saveTrustedSessions(new Set());
    showToast('Отметки доверия сняты', 'ok', 1700);
    loadSessionsIntoSettings(sessionsBox);
  });
  sessionActions.appendChild(revokeOthers);
  sessionActions.appendChild(logoutAll);
  sessionActions.appendChild(refreshSessions);
  sessionActions.appendChild(clearTrust);
  sessionsSection.appendChild(sessionActions);
  body.appendChild(sessionsSection);
  loadSessionsIntoSettings(sessionsBox);
}

function buildAboutSettings(body) {
  const user = state.user || {};
  const about = settingsSection('SecureChat Web');
  const addRow = (label, value) => {
    const row = makeElement('div', 'settings-about-row');
    row.appendChild(makeElement('span', null, label));
    row.appendChild(makeElement('span', null, value));
    about.appendChild(row);
  };
  addRow('Версия Web-клиента', APP_VERSION);
  addRow('Логин', '@' + (user.username || '—'));
  addRow('Публичный тег', '@' + (user.tag || user.username || '—'));
  addRow('Отпечаток ключа', user.fingerprint || '—');
  addRow('Шифрование', 'E2EE · WebCrypto P-256 / AES-256-GCM');
  about.appendChild(makeElement('p', 'settings-hint', 'Ключи шифрования создаются и хранятся в браузере. Сервер получает только зашифрованные конверты и вложения.'));
  const supportBtn = makeElement('button', 'primary-btn', '⭐ О проекте и поддержка');
  supportBtn.type = 'button';
  supportBtn.addEventListener('click', () => {
    $('settingsOverlay').hidden = true;
    openAboutSupport();
  });
  const supportActions = makeElement('div', 'settings-actions');
  supportActions.appendChild(supportBtn);
  about.appendChild(supportActions);
  body.appendChild(about);

  const service = settingsSection('Обновления и обслуживание');
  const check = makeElement('button', 'ghost-btn', 'Проверить обновления');
  check.type = 'button';
  check.addEventListener('click', async () => {
    try {
      if ('serviceWorker' in navigator) {
        const registration = await navigator.serviceWorker.getRegistration('/app/');
        if (registration) await registration.update();
      }
      showToast('Проверка обновлений выполнена. При наличии новой версии страница перезагрузится.', 'ok', 4000);
    } catch {
      showToast('Не удалось проверить обновления.', 'error');
    }
  });
  const reload = makeElement('button', 'ghost-btn', 'Перезагрузить приложение');
  reload.type = 'button';
  reload.addEventListener('click', () => location.reload());
  const actions = makeElement('div', 'settings-actions');
  actions.appendChild(check);
  actions.appendChild(reload);
  service.appendChild(actions);
  body.appendChild(service);
}

// ---------- Опросы, стикеры и эмодзи ----------
function resetComposerActionButtons() {
  if (state.activeSpaceId) {
    updateSpaceComposerState();
    return;
  }
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  const canPost = !!conv && !state.blocked.has(conv.key);
  const selfChat = !!conv && isSelfConversation(conv);
  $('sendBtn').disabled = !canPost;
  $('attachBtn').disabled = !canPost;
  $('voiceBtn').disabled = !canPost;
  if ($('pollBtn')) $('pollBtn').disabled = !canPost;
  if ($('spaceScheduleBtn')) $('spaceScheduleBtn').hidden = true;
  if ($('videoCircleBtn')) { $('videoCircleBtn').disabled = !canPost; $('videoCircleBtn').hidden = !canPost || selfChat; }
  if ($('viewOnceBtn')) { $('viewOnceBtn').disabled = !canPost; $('viewOnceBtn').hidden = !canPost || selfChat; }
  if ($('scheduleMsgBtn')) { $('scheduleMsgBtn').disabled = !canPost; $('scheduleMsgBtn').hidden = !conv; }
  if ($('messageInput')) $('messageInput').disabled = false;
}

async function flushOutbox() {
  if (state.flushingOutbox || !state.token || !state.identity || !state.hub ||
      state.hub.state !== signalR.HubConnectionState.Connected || state.outbox.length === 0) {
    return;
  }
  state.flushingOutbox = true;
  let sent = 0;
  try {
    for (const item of state.outbox.slice()) {
      const conv = state.conversations.get(item.conversationKey);
      const msg = conv ? conv.messages.find((entry) => entry.id === item.id) : null;
      if (!conv) {
        state.outbox = state.outbox.filter((entry) => entry.id !== item.id);
        continue;
      }
      let profile = conv.profile;
      if (!profile.id || !profile.encryptionPublicKey || !profile.signingPublicKey) {
        try {
          const fresh = await fetchProfile(profile.username);
          conv.profile = mergeProfileFields(conv.profile, fresh);
          state.profiles.set(conv.key, conv.profile);
          profile = conv.profile;
        } catch {
          break;
        }
      }
      try {
        const sentAtUnixMs = item.sentAt || Date.now();
        const payload = Object.assign({ text: item.text, kind: 'text', sentAtUnixMs }, item.payload || {});
        payload.text = item.text;
        payload.kind = payload.kind || 'text';
        payload.sentAtUnixMs = sentAtUnixMs;
        const text = item.text;
        const envelope = await SC.encryptMessage(
          state.identity,
          { id: state.user.id, username: state.user.username },
          { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
          { id: item.id, sentAtUnixMs, text, payload });
        const selfPayload = Object.assign({}, payload, {
          syncPeerUsername: profile.username,
          syncPeerUserId: profile.id,
        });
        const selfCopy = await SC.encryptMessage(
          state.identity,
          { id: state.user.id, username: state.user.username },
          { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
          { id: item.id, sentAtUnixMs, text, payload: selfPayload });
        const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
        if (!result || !result.accepted) break;
        state.outbox = state.outbox.filter((entry) => entry.id !== item.id);
        if (msg) msg.status = 'доставлено';
        sent += 1;
        saveCacheSoon();
        renderConversations();
        if (state.activeKey === conv.key) renderMessages();
      } catch {
        break;
      }
    }
  } finally {
    state.flushingOutbox = false;
    if (sent > 0) {
      saveCacheSoon();
      showToast(sent === 1 ? 'Сообщение из очереди отправлено' : `Отправлено из очереди: ${sent}`, 'ok', 1900);
    }
  }
}

async function deliverEncryptedMessage(conv, payload, localMessage) {
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    throw new Error('Нет подключения к серверу сообщений.');
  }
  let profile = conv.profile;
  if (!profile.id || !profile.encryptionPublicKey || !profile.signingPublicKey) {
    const fresh = await fetchProfile(profile.username);
    conv.profile = mergeProfileFields(conv.profile, fresh);
    state.profiles.set(conv.key, conv.profile);
    profile = conv.profile;
  }
  const sentAtUnixMs = localMessage.sentAt || Date.now();
  const text = String(payload.text || '');
  const envelope = await SC.encryptMessage(
    state.identity,
    { id: state.user.id, username: state.user.username },
    { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
    { id: localMessage.id, sentAtUnixMs, text, payload });
  const selfPayload = Object.assign({}, payload, {
    syncPeerUsername: profile.username,
    syncPeerUserId: profile.id,
  });
  const selfCopy = await SC.encryptMessage(
    state.identity,
    { id: state.user.id, username: state.user.username },
    { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
    { id: localMessage.id, sentAtUnixMs, text, payload: selfPayload });
  const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
  if (!result || !result.accepted) {
    throw new Error((result && result.error) || 'Сервер отклонил сообщение.');
  }
  conv.messages.push(localMessage);
  conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
  saveCacheSoon();
  renderConversations();
  if (state.activeKey === conv.key) renderMessages();
}

async function sendStickerMessage(glyph) {
  const text = String(glyph || '').trim();
  if (!text) return;
  if (state.activeSpaceId) {
    insertEmoji(text);
    return;
  }
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || state.busy) return;
  if (!isSelfConversation(conv) && state.blocked.has(conv.key)) {
    showToast('Пользователь заблокирован. Разблокируйте его в меню чата.', 'error', 2400);
    return;
  }
  const replyFields = replyPayloadFields();
  const replySnapshot = state.replyTo ? {
    replyToText: state.replyTo.text,
    replyToSender: state.replyTo.sender,
  } : null;
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  if ($('pollBtn')) $('pollBtn').disabled = true;
  try {
    const sentAtUnixMs = Date.now();
    const id = SC.newId();
    const payload = Object.assign({ kind: 'sticker', text, sentAtUnixMs }, replyFields);
    const localMessage = {
      id,
      text,
      rawText: text,
      kind: 'sticker',
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: isSelfConversation(conv) ? 'сохранено' : 'доставлено',
      reactions: [],
      edited: false,
    };
    if (replySnapshot) {
      localMessage.replyToText = replySnapshot.replyToText;
      localMessage.replyToSender = replySnapshot.replyToSender;
    }
    if (isSelfConversation(conv)) {
      conv.messages.push(localMessage);
      conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
      saveCacheSoon();
      renderConversations();
      renderMessages();
    } else {
      await deliverEncryptedMessage(conv, payload, localMessage);
    }
    cancelReply();
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить стикер.', 'error');
  } finally {
    state.busy = false;
    resetComposerActionButtons();
  }
}

async function sendPollMessage(conv, pollData) {
  if (!conv || state.busy) return;
  if (!isSelfConversation(conv) && state.blocked.has(conv.key)) {
    throw new Error('Пользователь заблокирован — отправка опроса невозможна.');
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  try {
    const json = JSON.stringify(pollData);
    const sentAtUnixMs = Date.now();
    const id = SC.newId();
    const payload = { kind: 'poll', text: json, sentAtUnixMs };
    const localMessage = {
      id,
      text: formatPayloadText(payload),
      rawText: json,
      kind: 'poll',
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: isSelfConversation(conv) ? 'сохранено' : 'доставлено',
      reactions: [],
      edited: false,
    };
    if (isSelfConversation(conv)) {
      conv.messages.push(localMessage);
      conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
      saveCacheSoon();
      renderConversations();
      renderMessages();
    } else {
      await deliverEncryptedMessage(conv, payload, localMessage);
    }
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить опрос.', 'error');
    throw err;
  } finally {
    state.busy = false;
    resetComposerActionButtons();
  }
}

async function sendPollVote(conv, pollMessage, poll, indexes) {
  if (!conv || !poll || state.busy) return;
  if (!isSelfConversation(conv) && state.blocked.has(conv.key)) {
    showToast('Пользователь заблокирован.', 'error');
    return;
  }
  const normalized = normalizePollIndexes(indexes, poll.options.length);
  if (normalized.length === 0) return;
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  try {
    const sentAtUnixMs = Date.now();
    const id = SC.newId();
    const json = JSON.stringify({
      PollId: poll.id,
      OptionIndex: normalized[0],
      OptionIndexes: normalized,
    });
    const payload = { kind: 'pollvote', text: json, sentAtUnixMs };
    const localMessage = {
      id,
      text: 'Голос в опросе',
      rawText: json,
      kind: 'pollvote',
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: isSelfConversation(conv) ? 'сохранено' : 'доставлено',
      reactions: [],
      edited: false,
    };
    if (isSelfConversation(conv)) {
      conv.messages.push(localMessage);
      saveCacheSoon();
      renderMessages();
    } else {
      await deliverEncryptedMessage(conv, payload, localMessage);
    }
    if (pollMessage) state.pollPicks.delete(pollMessage.id);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить голос.', 'error');
    throw err;
  } finally {
    state.busy = false;
    resetComposerActionButtons();
  }
}

const EMOJI_CATEGORIES = [
  { label: 'Смайлы', items: ['😀','😃','😄','😁','😆','😅','🤣','😂','🙂','🙃','😉','😊','😇','🥰','😍','🤩','😘','😗','😚','😙','🥲','😋','😛','😜','🤪','😝','🤑','🤗','🤭','🤫','🤔','🤐','🤨','😐','😑','😶','😏','😒','🙄','😬','🤥','😌','😔','😪','🤤','😴','😷','🤒','🤕','🤢','🤮','🤧','🥵','🥶','🥴','😵','🤯','🤠','🥳','🥸','😎','🤓','🧐','😕','😟','🙁','😮','😯','😲','😳','🥺','😦','😧','😨','😰','😥','😢','😭','😱','😖','😣','😞','😓','😩','😫','🥱','😤','😡','😠','🤬','😈','👿','💀','💩','🤡','👻','👽','🤖'] },
  { label: 'Жесты', items: ['👍','👎','👌','✌️','🤞','🤟','🤘','🤙','👈','👉','👆','👇','☝️','👋','🤚','🖐️','✋','🖖','👏','🙌','🤲','🙏','✍️','💅','🤳','💪','🦾','🫶','🤝','🫡'] },
  { label: 'Сердца', items: ['❤️','🧡','💛','💚','💙','💜','🖤','🤍','🤎','💔','❣️','💕','💞','💓','💗','💖','💘','💝','💟','♥️','💋','💌','🔥','✨','💥','💫','💦','💤'] },
  { label: 'Животные', items: ['🐶','🐱','🐭','🐹','🐰','🦊','🐻','🐼','🐨','🐯','🦁','🐮','🐷','🐸','🐵','🙈','🙉','🙊','🐔','🐧','🐦','🐤','🦆','🦅','🦉','🦄','🐝','🦋','🐌','🐞','🐢','🐍','🐙','🦑','🦀','🐬','🐳','🐋','🐟','🐠','🐡','🦈','🐊','🐘','🦒','🐕','🐈','🐓','🦃'] },
  { label: 'Еда', items: ['🍏','🍎','🍐','🍊','🍋','🍌','🍉','🍇','🍓','🫐','🍈','🍒','🍑','🥭','🍍','🥥','🥝','🍅','🥑','🍆','🥔','🥕','🌽','🌶️','🥒','🥬','🥦','🧄','🧅','🍄','🥜','🌰','🍞','🥐','🥖','🫓','🥨','🧀','🥚','🍳','🧈','🥞','🧇','🥓','🍔','🍟','🍕','🌭','🥪','🌮','🌯','🥙','🍗','🍖','🍝','🍜','🍲','🍛','🍣','🍱','🍤','🍙','🍚','🍘','🍥','🥟','🍦','🍰','🎂','🧁','🍫','🍬','🍭','🍮','🍯','☕','🍵','🧋','🥤','🍺','🍻'] },
  { label: 'Разное', items: ['⚽','🏀','🏈','⚾','🎾','🏐','🏉','🎱','🏓','🏸','🥊','🎯','🎮','🕹️','🎲','🎰','🧩','🎨','🎭','🎬','🎤','🎧','🎼','🎹','🥁','🎷','🎺','🎸','🪕','🚗','🚕','🚙','🚌','🏎️','🚓','🚑','🚒','🚚','🚀','✈️','🚁','🚲','🛵','🏍️','⛵','🚢','⌚','📱','💻','⌨️','🖥️','🖨️','📷','📹','🎥','📺','📻','🎙️','⏰','⌛','💡','🔦','🔌','🔋','💎','🔒','🔑','🗝️','🔨','🛠️','⚙️','🧲','🧪','🔬','🔭','📡','💉','💊','🩹','🩺','🌍','🌎','🌏','🗺️','🧭','⛰️','🌋','🏕️','🏖️','🏠','🏢','🏰','⛪','🕌','🗼','🌉','🎡','🎢','🎪','🎁','🎈','🎉','🎊','🎃','🎄','🎆','🎇','🧨','✨','🎓','📚','📖','📝','✏️','🖊️','🖋️','📌','📎','📁','📂','📅','📆','📊','📈','📉','🧾','💰','💳','✉️','📦','📮','🏷️','🚩','🏁','🏆','🥇','🥈','🥉','⚡','❄️','💧','🌊','🌈','☀️','🌙','⭐','🌟','💫','☄️','🌑','🌕','🔴','🟠','🟡','🟢','🔵','🟣','⚫','⚪'] },
];

const STICKER_CATEGORIES = [
  { label: 'Лица', items: ['😂','😍','🥳','😎','🤯','😱','🤔','😅','🥹','😭','😡','🤗','😴','🤡','🫠','🙃','😏','🥺'] },
  { label: 'Жесты', items: ['👍','👎','🙏','👏','💪','🤝','🖖','✌️','🤞','🫶','👌','🤌','☝️','🫡'] },
  { label: 'Праздник и дела', items: ['🔥','💥','✨','🎉','🎁','🏆','🚀','💎','🍕','🍺','☕','⚽','🎮','🎧','🍀','🌸'] },
  { label: 'Животные', items: ['🐶','🐱','🦊','🐻','🐼','🐸','🐵','🦄','🐙','🦋','🐢','🐝','🐷','🐮','🐹','🦉'] },
  { label: 'Знаки', items: ['❤️','💚','💜','💯','⭐','⚡','❓','❗','✅','❌','🚩','🎯','🔒','🔑','💀','👻'] },
];

function appendCustomPackSection(panel, kind) {
  const section = makeElement('div', 'custom-pack-section');
  const head = makeElement('div', 'custom-pack-head');
  head.appendChild(makeElement('strong', null, kind === 'gif' ? 'Мои GIF' : 'Мои стикеры'));
  const importBtn = makeElement('button', 'ghost-btn custom-pack-import-btn',
    kind === 'gif' ? '＋ Импорт GIF' : '＋ Импорт стикеров');
  importBtn.type = 'button';
  const input = document.createElement('input');
  input.type = 'file';
  input.multiple = true;
  input.accept = kind === 'gif' ? 'image/gif,.gif' : 'image/png,image/webp,image/jpeg,image/gif';
  input.hidden = true;
  input.addEventListener('change', () => {
    const files = input.files ? Array.from(input.files) : [];
    input.value = '';
    importCustomPackFiles(kind, files).catch(() => {});
  });
  importBtn.addEventListener('click', () => input.click());
  head.appendChild(importBtn);
  head.appendChild(input);
  section.appendChild(head);
  const packs = (state.customPacks || []).filter((pack) => pack && pack.kind === kind && (pack.items || []).length > 0);
  if (packs.length === 0) {
    section.appendChild(makeElement('div', 'custom-pack-empty', kind === 'gif'
      ? 'Импортируйте свои GIF-файлы — они хранятся зашифрованными локально и отправляются как зашифрованные вложения.'
      : 'Импортируйте PNG, WebP или JPG — они станут вашими стикерами и отправятся как зашифрованные вложения.'));
    panel.appendChild(section);
    return;
  }
  for (const pack of packs) {
    const grid = makeElement('div', 'custom-pack-grid');
    for (const item of pack.items) {
      const tile = makeElement('div', 'custom-pack-tile');
      const open = makeElement('button', 'custom-pack-open');
      open.type = 'button';
      open.title = item.fileName || (kind === 'gif' ? 'Отправить GIF' : 'Отправить стикер');
      const placeholder = makeElement('span', 'custom-pack-placeholder', kind === 'gif' ? '🎞' : '✨');
      open.appendChild(placeholder);
      const img = document.createElement('img');
      img.className = 'custom-pack-img';
      img.alt = item.fileName || '';
      img.hidden = true;
      open.appendChild(img);
      ensurePackItemUrl(item).then((url) => {
        if (!img.isConnected) return;
        img.src = safeMediaUrl(url);
        img.hidden = false;
        placeholder.hidden = true;
      }).catch(() => { /* оставляем заглушку */ });
      open.addEventListener('click', () => { sendCustomPackItem(pack, item).catch(() => {}); });
      tile.appendChild(open);
      const remove = makeElement('button', 'custom-pack-remove', '✕');
      remove.type = 'button';
      remove.title = 'Удалить из пака';
      remove.setAttribute('aria-label', 'Удалить из пака');
      remove.addEventListener('click', (event) => {
        event.stopPropagation();
        deleteCustomPackItem(pack.id, item.id).catch(() => {});
      });
      tile.appendChild(remove);
      grid.appendChild(tile);
    }
    section.appendChild(grid);
  }
  panel.appendChild(section);
}

function renderEmojiPanel() {
  const panel = $('emojiPanel');
  if (!panel) return;
  if (!state.emojiPanelOpen) {
    panel.hidden = true;
    panel.textContent = '';
    return;
  }
  panel.hidden = false;
  panel.textContent = '';
  const tabs = makeElement('div', 'emoji-tabs');
  for (const mode of [
    { id: 'emoji', label: '😀 Эмодзи' },
    { id: 'stickers', label: '✨ Стикеры' },
    { id: 'gif', label: '🎞 GIF' },
  ]) {
    const button = makeElement('button', 'emoji-tab' + (state.emojiTab === mode.id ? ' active' : ''), mode.label);
    button.type = 'button';
    button.addEventListener('click', () => {
      state.emojiTab = mode.id;
      state.emojiCategory = 0;
      renderEmojiPanel();
    });
    tabs.appendChild(button);
  }
  panel.appendChild(tabs);
  if (state.emojiTab === 'gif') {
    appendCustomPackSection(panel, 'gif');
    return;
  }
  const categories = state.emojiTab === 'stickers' ? STICKER_CATEGORIES : EMOJI_CATEGORIES;
  if (state.emojiCategory >= categories.length) state.emojiCategory = 0;
  const catRow = makeElement('div', 'emoji-cats');
  categories.forEach((category, index) => {
    const button = makeElement('button', 'emoji-cat' + (state.emojiCategory === index ? ' active' : ''), category.label);
    button.type = 'button';
    button.addEventListener('click', () => {
      state.emojiCategory = index;
      renderEmojiPanel();
    });
    catRow.appendChild(button);
  });
  panel.appendChild(catRow);
  const grid = makeElement('div', 'emoji-grid' + (state.emojiTab === 'stickers' ? ' emoji-sticker-grid' : ''));
  const items = (categories[state.emojiCategory] && categories[state.emojiCategory].items) || [];
  for (const glyph of items) {
    const cell = makeElement('button', 'emoji-cell', glyph);
    cell.type = 'button';
    cell.title = state.emojiTab === 'stickers' ? 'Отправить стикер' : 'Вставить эмодзи';
    cell.addEventListener('click', () => {
      if (state.emojiTab === 'stickers') sendStickerMessage(glyph);
      else insertEmoji(glyph);
    });
    grid.appendChild(cell);
  }
  panel.appendChild(grid);
  if (state.emojiTab === 'stickers') appendCustomPackSection(panel, 'sticker');
}

function toggleEmojiPanel(force) {
  state.emojiPanelOpen = typeof force === 'boolean' ? force : !state.emojiPanelOpen;
  renderEmojiPanel();
}

function closeEmojiPanel() {
  if (!state.emojiPanelOpen) return;
  state.emojiPanelOpen = false;
  renderEmojiPanel();
}

function insertEmoji(glyph) {
  const input = $('messageInput');
  if (!input || input.disabled) return;
  const start = Number.isInteger(input.selectionStart) ? input.selectionStart : input.value.length;
  const end = Number.isInteger(input.selectionEnd) ? input.selectionEnd : input.value.length;
  input.value = input.value.slice(0, start) + glyph + input.value.slice(end);
  const position = start + glyph.length;
  try { input.setSelectionRange(position, position); } catch { /* ignore */ }
  input.dispatchEvent(new Event('input', { bubbles: true }));
  try { input.focus({ preventScroll: true }); } catch { /* ignore */ }
}

function refreshPollOptionUi() {
  const quiz = !!$('pollQuizInput').checked;
  const multiple = !!$('pollMultipleInput').checked;
  if (quiz && !multiple) {
    let found = false;
    for (const entry of state.pollOptionRows) {
      if (entry.check.checked) {
        if (found) entry.check.checked = false;
        else found = true;
      }
    }
  }
  for (const entry of state.pollOptionRows) entry.label.hidden = !quiz;
  $('pollAddOptionBtn').disabled = state.pollOptionRows.length >= 10;
}

function addPollOptionRow(value = '') {
  if (state.pollOptionRows.length >= 10) return;
  const list = $('pollOptionList');
  const row = makeElement('div', 'poll-option-row');
  const input = document.createElement('input');
  input.type = 'text';
  input.maxLength = 120;
  input.placeholder = 'Вариант ' + (state.pollOptionRows.length + 1);
  input.value = value;
  const label = makeElement('label', 'poll-correct-label');
  const check = document.createElement('input');
  check.type = 'checkbox';
  label.appendChild(check);
  label.appendChild(document.createTextNode(' верный'));
  const remove = makeElement('button', 'icon-btn', '✕');
  remove.type = 'button';
  remove.title = 'Удалить вариант';
  const entry = { row, input, label, check };
  remove.addEventListener('click', () => {
    if (state.pollOptionRows.length <= 2) {
      input.value = '';
      showToast('Нужно минимум два варианта.', 'error', 1600);
      return;
    }
    const index = state.pollOptionRows.indexOf(entry);
    if (index >= 0) state.pollOptionRows.splice(index, 1);
    row.remove();
    refreshPollOptionUi();
  });
  check.addEventListener('change', () => {
    if (check.checked && !$('pollMultipleInput').checked) {
      for (const other of state.pollOptionRows) {
        if (other !== entry) other.check.checked = false;
      }
    }
    refreshPollOptionUi();
  });
  row.appendChild(input);
  row.appendChild(label);
  row.appendChild(remove);
  list.appendChild(row);
  state.pollOptionRows.push(entry);
  refreshPollOptionUi();
}

function openPollCreate() {
  if (state.activeSpaceId) {
    const space = state.spaces.get(state.activeSpaceId);
    if (!space || !space.canPost) {
      showToast('Создавать опросы могут авторы и администраторы пространства.', 'error', 3000);
      return;
    }
  } else if (!state.activeKey) {
    return;
  } else {
    const conv = state.conversations.get(state.activeKey);
    if (conv && state.blocked.has(conv.key)) {
      showToast('Пользователь заблокирован — создание опроса недоступно.', 'error', 2600);
      return;
    }
    if (isActiveSpaceTopicClosed()) {
      showToast('Тема закрыта — создание опроса недоступно.', 'error', 2600);
      return;
    }
  }
  $('pollQuestionInput').value = '';
  $('pollQuizInput').checked = false;
  $('pollMultipleInput').checked = false;
  $('pollRevealInput').checked = true;
  $('pollCreateStatus').textContent = '';
  $('pollCreateStatus').className = 'settings-status';
  $('pollOptionList').textContent = '';
  state.pollOptionRows = [];
  addPollOptionRow();
  addPollOptionRow();
  $('pollOverlay').hidden = false;
  refreshPollOptionUi();
  setTimeout(() => { try { $('pollQuestionInput').focus(); } catch { /* ignore */ } }, 30);
}

function closePollCreate() {
  $('pollOverlay').hidden = true;
  state.pollOptionRows = [];
  $('pollOptionList').textContent = '';
}

async function submitPollCreate() {
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  const activeSpace = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
  if ((!conv && !activeSpace) || state.busy) return;
  if (activeSpace && !activeSpace.canPost) {
    showToast('В этом пространстве нельзя создавать опросы.', 'error');
    return;
  }
  const question = $('pollQuestionInput').value.trim();
  const options = state.pollOptionRows.map((entry) => entry.input.value.trim());
  const quiz = !!$('pollQuizInput').checked;
  const multiple = !!$('pollMultipleInput').checked;
  const reveal = !!$('pollRevealInput').checked;
  const correct = quiz
    ? state.pollOptionRows.map((entry, index) => entry.check.checked ? index : -1).filter((index) => index >= 0)
    : [];
  const status = $('pollCreateStatus');
  const fail = (message) => {
    status.className = 'settings-status error';
    status.textContent = message;
  };
  if (!question) return fail('Введите вопрос.');
  if (question.length > 300) return fail('Вопрос не длиннее 300 символов.');
  if (options.length < 2 || options.length > 10) return fail('Нужно от 2 до 10 вариантов.');
  if (options.some((option) => !option)) return fail('Заполните все варианты.');
  if (options.some((option) => option.length > 120)) return fail('Вариант не длиннее 120 символов.');
  if (quiz && correct.length === 0) return fail('Отметьте хотя бы один правильный ответ.');
  if (quiz && !multiple && correct.length !== 1) return fail('В одиночной викторине должен быть один правильный ответ.');
  const poll = {
    Id: SC.newGuid(),
    Question: question,
    Options: options,
    IsQuiz: quiz,
    AllowMultiple: multiple,
    CorrectOptionIndexes: correct,
    RevealAfterVote: reveal,
  };
  const button = $('pollCreateBtn');
  button.disabled = true;
  status.className = 'settings-status';
  status.textContent = 'Публикация опроса…';
  try {
    if (activeSpace) await sendSpacePoll(activeSpace.id, poll);
    else await sendPollMessage(conv, poll);
    closePollCreate();
    showToast('Опрос опубликован', 'ok', 1700);
  } catch (err) {
    fail(err && err.message ? err.message : 'Не удалось создать опрос.');
  } finally {
    button.disabled = false;
  }
}

// ---------- Глобальный поиск и мультивыбор ----------
function openGlobalSearch() {
  if (!state.user) return;
  $('globalSearchOverlay').hidden = false;
  $('globalSearchInput').value = '';
  renderGlobalSearchResults('');
  setTimeout(() => { try { $('globalSearchInput').focus(); } catch { /* ignore */ } }, 30);
}

function closeGlobalSearch() {
  $('globalSearchOverlay').hidden = true;
  $('globalSearchInput').value = '';
  $('globalSearchResults').textContent = '';
}

function makeSnippet(text, needle, maxLength = 140) {
  const clean = String(text || '').replace(/\s+/g, ' ').trim();
  if (!clean) return '';
  const pos = clean.toLowerCase().indexOf(needle);
  if (pos < 0 || clean.length <= maxLength) return clean.slice(0, maxLength);
  const start = Math.max(0, pos - 40);
  return (start > 0 ? '…' : '') + clean.slice(start, start + maxLength) + (start + maxLength < clean.length ? '…' : '');
}

function jumpToMessage(conversationKey, messageId) {
  if (!state.conversations.has(conversationKey)) return;
  if (state.activeKey !== conversationKey || state.activeSpaceId) {
    openConversation(conversationKey);
  }
  state.focusMessageId = messageId;
  renderMessages();
  setTimeout(() => {
    if (state.focusMessageId === messageId) state.focusMessageId = null;
  }, 2500);
}

async function jumpToSpaceMessage(spaceId, messageId) {
  if (state.activeSpaceId !== spaceId) await openSpace(spaceId);
  state.focusSpaceMessageId = messageId;
  renderMessages();
  setTimeout(() => {
    if (state.focusSpaceMessageId === messageId) state.focusSpaceMessageId = null;
  }, 2500);
}

function renderGlobalSearchResults(query) {
  const container = $('globalSearchResults');
  if (!container) return;
  container.textContent = '';
  const needle = String(query || '').trim().toLowerCase();
  if (needle.length < 2) {
    container.appendChild(makeElement('div', 'gs-empty', 'Введите минимум 2 символа для поиска по сообщениям, файлам и контактам.'));
    return;
  }
  const convMatches = [];
  const messageMatches = [];
  const spaceMatches = [];
  for (const conv of state.conversations.values()) {
    if (conv.hidden || state.blocked.has(conv.key)) continue;
    const hay = [conversationName(conv), conv.profile.username, conv.profile.tag, conv.alias, conv.note]
      .filter(Boolean).join(' ').toLowerCase();
    if (hay.includes(needle) && convMatches.length < 12) convMatches.push(conv);
    const messages = conv.messages;
    for (let i = messages.length - 1; i >= 0 && messageMatches.length < 70; i -= 1) {
      const msg = messages[i];
      if (msg.kind === 'pollvote') continue;
      const text = [msg.text, msg.caption, msg.media && msg.media.fileName].filter(Boolean).join(' ');
      const rawHay = [text, msg.rawText].filter(Boolean).join(' ').toLowerCase();
      if (!rawHay.includes(needle)) continue;
      messageMatches.push({ conv, msg, text });
    }
  }
  for (const [spaceId, messages] of state.spaceMessages.entries()) {
    const space = state.spaces.get(spaceId);
    if (!space || !Array.isArray(messages)) continue;
    for (let i = messages.length - 1; i >= 0 && spaceMatches.length < 30; i -= 1) {
      const msg = messages[i];
      if (msg.decryptError || msg.kind === 'pollvote') continue;
      const text = msg.kind === 'poll' && msg.poll ? msg.poll.question : formatSpaceMessageText(msg);
      const hay = [text, msg.senderUsername].filter(Boolean).join(' ').toLowerCase();
      if (!hay.includes(needle)) continue;
      spaceMatches.push({ space, msg, text });
    }
  }
  if (convMatches.length === 0 && messageMatches.length === 0 && spaceMatches.length === 0) {
    container.appendChild(makeElement('div', 'gs-empty', 'Ничего не найдено.'));
    return;
  }
  if (convMatches.length > 0) {
    container.appendChild(makeElement('div', 'gs-group-title', 'Контакты и чаты'));
    const seen = new Set();
    for (const conv of convMatches) {
      if (seen.has(conv.key)) continue;
      seen.add(conv.key);
      const item = makeElement('button', 'gs-item');
      item.type = 'button';
      item.appendChild(makeAvatar(conversationName(conv), conv.profile));
      const main = makeElement('div', 'gs-main');
      main.appendChild(makeElement('div', 'gs-title', conversationName(conv)));
      const tag = conv.profile.tag ? '@' + conv.profile.tag : '@' + conv.profile.username;
      main.appendChild(makeElement('div', 'gs-sub', [conv.alias, tag].filter(Boolean).join(' · ')));
      item.appendChild(main);
      item.addEventListener('click', () => {
        closeGlobalSearch();
        openConversation(conv.key);
      });
      container.appendChild(item);
    }
  }
  if (messageMatches.length > 0) {
    container.appendChild(makeElement('div', 'gs-group-title', 'Сообщения'));
    for (const entry of messageMatches) {
      const item = makeElement('button', 'gs-item');
      item.type = 'button';
      item.appendChild(makeAvatar(conversationName(entry.conv), entry.conv.profile));
      const main = makeElement('div', 'gs-main');
      main.appendChild(makeElement('div', 'gs-title', conversationName(entry.conv)));
      main.appendChild(makeElement('div', 'gs-sub', makeSnippet(entry.text, needle)));
      item.appendChild(main);
      item.appendChild(makeElement('span', 'gs-time', formatConvTime(entry.msg.sentAt)));
      item.addEventListener('click', () => {
        closeGlobalSearch();
        jumpToMessage(entry.conv.key, entry.msg.id);
      });
      container.appendChild(item);
    }
  }
  if (spaceMatches.length > 0) {
    container.appendChild(makeElement('div', 'gs-group-title', 'Пространства'));
    for (const entry of spaceMatches) {
      const item = makeElement('button', 'gs-item');
      item.type = 'button';
      const icon = makeElement('div', 'space-icon');
      fillSpaceAvatar(icon, entry.space);
      item.appendChild(icon);
      const main = makeElement('div', 'gs-main');
      main.appendChild(makeElement('div', 'gs-title', entry.space.name + (entry.msg.senderUsername ? ' · @' + entry.msg.senderUsername : '')));
      main.appendChild(makeElement('div', 'gs-sub', makeSnippet(entry.text, needle)));
      item.appendChild(main);
      item.appendChild(makeElement('span', 'gs-time', formatConvTime(entry.msg.sentAt)));
      item.addEventListener('click', () => {
        closeGlobalSearch();
        jumpToSpaceMessage(entry.space.id, entry.msg.id).catch(() => {});
      });
      container.appendChild(item);
    }
  }
}

function switchAdjacentConversation(delta) {
  const items = getVisibleConversations();
  if (items.length === 0) return;
  const current = state.activeKey ? items.findIndex((conv) => conv.key === state.activeKey) : -1;
  let next = current < 0 ? 0 : (current + delta + items.length) % items.length;
  openConversation(items[next].key);
}

function updateSelectionUi() {
  const bar = $('multiSelectBar');
  if (!bar) return;
  bar.hidden = !state.selectionMode;
  const btn = $('multiSelectBtn');
  if (btn) btn.classList.toggle('active', state.selectionMode);
  if (!state.selectionMode) return;
  const count = state.selectedIds.size;
  $('multiSelectCount').textContent = 'Выбрано: ' + count;
  $('multiSelectCopy').disabled = count === 0;
  $('multiSelectDelete').disabled = count === 0;
}

function startSelectionMode() {
  if (!state.activeKey || state.activeSpaceId) {
    showToast('Выбор сообщений доступен в личных чатах и «Избранном».', 'error', 2600);
    return;
  }
  state.selectionMode = true;
  state.selectedIds.clear();
  closeEmojiPanel();
  cancelReply();
  updateSelectionUi();
  renderMessages();
}

function clearSelectionState() {
  state.selectionMode = false;
  state.selectedIds.clear();
  updateSelectionUi();
}

function cancelSelectionMode() {
  clearSelectionState();
  if (state.activeKey) renderMessages();
}

function toggleSelectionAll() {
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || !state.selectionMode) return;
  const ids = conv.messages.filter((msg) => msg.kind !== 'pollvote').map((msg) => msg.id);
  const allSelected = ids.length > 0 && ids.every((id) => state.selectedIds.has(id));
  state.selectedIds.clear();
  if (!allSelected) ids.forEach((id) => state.selectedIds.add(id));
  updateSelectionUi();
  renderMessages();
}

async function copySelectedMessages() {
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || state.selectedIds.size === 0) return;
  const parts = [];
  for (const msg of conv.messages) {
    if (!state.selectedIds.has(msg.id)) continue;
    const text = String(msg.caption || msg.text || (msg.media && msg.media.fileName) || '').trim();
    if (text) parts.push(text);
  }
  if (parts.length === 0) return;
  try {
    await navigator.clipboard.writeText(parts.join('\n\n'));
    showToast('Выбранные сообщения скопированы', 'ok', 1700);
  } catch {
    showToast('Не удалось скопировать.', 'error');
  }
}

async function deleteSelectedMessages() {
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || state.selectedIds.size === 0) return;
  const ids = Array.from(state.selectedIds);
  if (!window.confirm(`Удалить выбранные сообщения (${ids.length}) ${isSelfConversation(conv) ? 'из «Избранного»' : 'для всех участников чата'}?`)) return;
  if (!isSelfConversation(conv) && (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected)) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  try {
    if (!isSelfConversation(conv)) {
      for (const messageId of ids) {
        const ok = await state.hub.invoke('DeletePrivateMessage', messageId);
        if (!ok) throw new Error('Сервер не разрешил удалить сообщение.');
      }
    }
    conv.messages = conv.messages.filter((msg) => !ids.includes(msg.id));
    state.outbox = state.outbox.filter((item) => !ids.includes(item.id));
    conv.lastAt = conv.messages.reduce((max, msg) => Math.max(max, msg.sentAt || 0), 0);
    clearSelectionState();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    showToast(ids.length === 1 ? 'Сообщение удалено' : 'Сообщения удалены', 'ok', 1700);
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось удалить сообщения.', 'error');
  }
}

function conversationName(conv) {
  const alias = conv && typeof conv.alias === 'string' ? conv.alias.trim() : '';
  return alias || displayName(conv && conv.profile);
}

function updateActiveChatHeader(conv) {
  callUpdateControls(conv);
  if (!conv || state.activeSpaceId || state.activeKey !== conv.key) return;
  fillAvatar($('chatAvatar'), conversationName(conv), conv.profile);
  $('chatName').textContent = conversationName(conv);
  if (isSelfConversation(conv)) {
    $('chatSub').textContent = 'Сохранённые сообщения · локально в этом браузере';
    return;
  }
  const publicTag = conv.profile.tag ? '@' + conv.profile.tag : '@' + conv.profile.username;
  const note = conv.note ? ' · ' + conv.note.slice(0, 100) : '';
  const blocked = state.blocked.has(conv.key) ? ' · 🚫 заблокирован' : '';
  $('chatSub').textContent = `${publicTag} · ключ ${conv.profile.fingerprint || '—'}${note}${blocked}`;
}

function applyContactMetaEntry(conv, entry) {
  if (!conv || !entry || isSelfConversation(conv)) return false;
  let changed = false;
  const legacy = Number(entry.updatedAtUnixMs) || 0;
  const perField = (Number(entry.aliasUpdatedAtUnixMs) || 0) > 0 ||
    (Number(entry.noteUpdatedAtUnixMs) || 0) > 0 ||
    (Number(entry.favoriteUpdatedAtUnixMs) || 0) > 0 ||
    (Number(entry.pinnedUpdatedAtUnixMs) || 0) > 0;
  const mergeField = (incoming, incomingTsRaw, current, currentTsRaw) => {
    const incomingTs = Number(incomingTsRaw) || 0;
    const currentTs = Number(currentTsRaw) || 0;
    let apply = incomingTs > currentTs;
    if (!apply && incomingTs === 0 && currentTs === 0) {
      const incomingEmpty = typeof incoming === 'string' ? !incoming.trim() : !incoming;
      const currentEmpty = typeof current === 'string' ? !current.trim() : !current;
      if (!incomingEmpty && currentEmpty) apply = true;
    }
    if (!apply) return { value: current, ts: currentTs, changed: false };
    return { value: incoming === undefined ? current : incoming, ts: Math.max(currentTs, incomingTs), changed: true };
  };
  const aliasResult = mergeField(
    String(entry.alias || '').trim().slice(0, 64),
    perField ? entry.aliasUpdatedAtUnixMs : legacy,
    conv.alias || '',
    conv.aliasUpdatedAt || 0);
  if ((conv.alias || '') !== aliasResult.value) { conv.alias = aliasResult.value; changed = true; }
  if ((conv.aliasUpdatedAt || 0) !== aliasResult.ts) { conv.aliasUpdatedAt = aliasResult.ts; changed = true; }
  const noteResult = mergeField(
    String(entry.note || '').trim().slice(0, 500),
    perField ? entry.noteUpdatedAtUnixMs : legacy,
    conv.note || '',
    conv.noteUpdatedAt || 0);
  if ((conv.note || '') !== noteResult.value) { conv.note = noteResult.value; changed = true; }
  if ((conv.noteUpdatedAt || 0) !== noteResult.ts) { conv.noteUpdatedAt = noteResult.ts; changed = true; }
  const favoriteResult = mergeField(
    !!entry.isFavorite,
    perField ? entry.favoriteUpdatedAtUnixMs : legacy,
    !!conv.favorite,
    conv.favoriteUpdatedAt || 0);
  if (!!conv.favorite !== !!favoriteResult.value) { conv.favorite = !!favoriteResult.value; changed = true; }
  if ((conv.favoriteUpdatedAt || 0) !== favoriteResult.ts) { conv.favoriteUpdatedAt = favoriteResult.ts; changed = true; }
  const pinnedResult = mergeField(
    !!entry.isPinned,
    perField ? entry.pinnedUpdatedAtUnixMs : legacy,
    !!conv.pinned,
    conv.pinnedUpdatedAt || 0);
  if (!!conv.pinned !== !!pinnedResult.value) { conv.pinned = !!pinnedResult.value; changed = true; }
  if ((conv.pinnedUpdatedAt || 0) !== pinnedResult.ts) { conv.pinnedUpdatedAt = pinnedResult.ts; changed = true; }
  return changed;
}

function applyRemoteContactMeta(remote) {
  if (!remote || typeof remote !== 'object' || !remote.contacts || typeof remote.contacts !== 'object') return false;
  let changed = false;
  for (const [username, entry] of Object.entries(remote.contacts)) {
    const conv = state.conversations.get(keyOf(username));
    if (!conv || isSelfConversation(conv)) continue;
    if (applyContactMetaEntry(conv, entry)) changed = true;
  }
  if (changed) {
    saveCacheSoon();
    renderConversations();
    if (state.activeKey) updateActiveChatHeader(state.conversations.get(state.activeKey));
  }
  return changed;
}

async function syncContactMetaFromServer() {
  if (!state.token || !state.identity || !state.user) return;
  try {
    const data = await api('/api/users/me/contact-meta');
    if (!data || typeof data !== 'object' || !data.payload) return;
    const json = await SC.decryptSyncText(state.identity, state.user.username, data.payload);
    const remote = JSON.parse(json);
    applyRemoteContactMeta(remote);
  } catch { /* ignore */ }
}

function scheduleContactMetaSync(delay = 900) {
  clearTimeout(state.contactMetaSyncTimer);
  state.contactMetaSyncTimer = setTimeout(() => {
    syncContactMetaFromServer().catch(() => {});
  }, delay);
}

function scheduleContactMetaUpload() {
  clearTimeout(state.contactMetaTimer);
  state.contactMetaTimer = setTimeout(() => {
    uploadContactMeta().catch(() => {});
  }, 800);
}

async function uploadContactMeta() {
  if (!state.token || !state.identity || !state.user) return;
  let remoteContacts = {};
  try {
    const data = await api('/api/users/me/contact-meta');
    if (data && data.payload) {
      const json = await SC.decryptSyncText(state.identity, state.user.username, data.payload);
      const remote = JSON.parse(json);
      if (remote && remote.contacts && typeof remote.contacts === 'object') remoteContacts = remote.contacts;
    }
  } catch { /* создадим новый пакет */ }
  const remoteByLower = new Map();
  const merged = {};
  for (const [name, entry] of Object.entries(remoteContacts)) {
    merged[name] = entry;
    remoteByLower.set(keyOf(name), name);
  }
  let maxUpdated = 0;
  for (const conv of state.conversations.values()) {
    if (isSelfConversation(conv)) continue;
    const hasLocal = !!(conv.alias || conv.note || conv.favorite || conv.pinned ||
      conv.aliasUpdatedAt || conv.noteUpdatedAt || conv.favoriteUpdatedAt || conv.pinnedUpdatedAt);
    if (!hasLocal) continue;
    const remoteName = remoteByLower.get(conv.key);
    const key = remoteName || conv.profile.username;
    const remote = remoteName ? remoteContacts[remoteName] : {};
    const legacy = Number(remote.updatedAtUnixMs) || 0;
    const perField = (Number(remote.aliasUpdatedAtUnixMs) || 0) > 0 ||
      (Number(remote.noteUpdatedAtUnixMs) || 0) > 0 ||
      (Number(remote.favoriteUpdatedAtUnixMs) || 0) > 0 ||
      (Number(remote.pinnedUpdatedAtUnixMs) || 0) > 0;
    const choose = (localValue, localTsRaw, remoteValue, remoteTsRaw) => {
      const localTs = Number(localTsRaw) || 0;
      const remoteTs = Number(remoteTsRaw) || 0;
      if (localTs > remoteTs) return [localValue, localTs];
      if (remoteTs > localTs) return [remoteValue, remoteTs];
      if (localTs === 0 && remoteTs === 0) {
        const localNon = typeof localValue === 'string' ? !!localValue.trim() : !!localValue;
        return localNon ? [localValue, 0] : [remoteValue, 0];
      }
      return [localValue, localTs];
    };
    const aliasPair = choose(conv.alias || '', conv.aliasUpdatedAt || 0,
      String(remote.alias || '').trim().slice(0, 64),
      perField ? Number(remote.aliasUpdatedAtUnixMs) || 0 : legacy);
    const notePair = choose(conv.note || '', conv.noteUpdatedAt || 0,
      String(remote.note || '').trim().slice(0, 500),
      perField ? Number(remote.noteUpdatedAtUnixMs) || 0 : legacy);
    const favoritePair = choose(!!conv.favorite, conv.favoriteUpdatedAt || 0,
      !!remote.isFavorite,
      perField ? Number(remote.favoriteUpdatedAtUnixMs) || 0 : legacy);
    const pinnedPair = choose(!!conv.pinned, conv.pinnedUpdatedAt || 0,
      !!remote.isPinned,
      perField ? Number(remote.pinnedUpdatedAtUnixMs) || 0 : legacy);
    conv.alias = String(aliasPair[0] || '');
    conv.aliasUpdatedAt = Number(aliasPair[1]) || 0;
    conv.note = String(notePair[0] || '');
    conv.noteUpdatedAt = Number(notePair[1]) || 0;
    conv.favorite = !!favoritePair[0];
    conv.favoriteUpdatedAt = Number(favoritePair[1]) || 0;
    conv.pinned = !!pinnedPair[0];
    conv.pinnedUpdatedAt = Number(pinnedPair[1]) || 0;
    const updatedAt = Math.max(conv.aliasUpdatedAt, conv.noteUpdatedAt, conv.favoriteUpdatedAt, conv.pinnedUpdatedAt);
    maxUpdated = Math.max(maxUpdated, updatedAt);
    merged[key] = {
      alias: conv.alias,
      note: conv.note,
      isFavorite: !!conv.favorite,
      updatedAtUnixMs: updatedAt,
      aliasUpdatedAtUnixMs: conv.aliasUpdatedAt,
      noteUpdatedAtUnixMs: conv.noteUpdatedAt,
      favoriteUpdatedAtUnixMs: conv.favoriteUpdatedAt,
      isPinned: !!conv.pinned,
      pinnedUpdatedAtUnixMs: conv.pinnedUpdatedAt,
    };
  }
  const payload = { version: 1, updatedAtUnixMs: maxUpdated, contacts: merged };
  try {
    const encrypted = await SC.encryptSyncText(state.identity, state.user.username, JSON.stringify(payload));
    const fingerprint = state.user.fingerprint || await SC.fingerprintFromPublicKey(state.identity.signingPublicKey);
    await api('/api/users/me/contact-meta', {
      method: 'PUT',
      body: { payload: encrypted },
      headers: { 'X-Identity-Fingerprint': fingerprint },
    });
    saveCacheSoon();
    renderConversations();
    if (state.activeKey) updateActiveChatHeader(state.conversations.get(state.activeKey));
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось синхронизировать заметки контактов.', 'error', 4000);
  }
}

function openContactMetaEditor(conv) {
  if (!conv) return;
  document.querySelectorAll('.contact-editor-overlay').forEach((node) => node.remove());
  const overlay = makeElement('div', 'picker-overlay contact-editor-overlay');
  const card = makeElement('div', 'picker-card');
  const head = makeElement('div', 'picker-head');
  head.appendChild(makeElement('h2', null, 'Контакт: ' + displayName(conv.profile)));
  const close = makeElement('button', 'icon-btn', '✕');
  close.type = 'button';
  head.appendChild(close);
  card.appendChild(head);
  const aliasInput = document.createElement('input');
  aliasInput.type = 'text';
  aliasInput.maxLength = 64;
  aliasInput.placeholder = 'Локальное имя (видно только вам)';
  aliasInput.value = conv.alias || '';
  card.appendChild(settingsField('Имя контакта', aliasInput));
  const noteInput = document.createElement('textarea');
  noteInput.rows = 3;
  noteInput.maxLength = 500;
  noteInput.placeholder = 'Заметка о контакте';
  noteInput.value = conv.note || '';
  card.appendChild(settingsField('Заметка', noteInput, 'Хранится в зашифрованном виде и синхронизируется между вашими устройствами.'));
  const actions = makeElement('div', 'settings-actions');
  const save = makeElement('button', 'primary-btn', 'Сохранить');
  save.type = 'button';
  const clear = makeElement('button', 'ghost-btn', 'Очистить');
  clear.type = 'button';
  const cancel = makeElement('button', 'ghost-btn', 'Отмена');
  cancel.type = 'button';
  const dismiss = () => overlay.remove();
  close.addEventListener('click', dismiss);
  cancel.addEventListener('click', dismiss);
  overlay.addEventListener('click', (event) => { if (event.target === overlay) dismiss(); });
  clear.addEventListener('click', () => { aliasInput.value = ''; noteInput.value = ''; });
  save.addEventListener('click', () => {
    const now = Date.now();
    const nextAlias = aliasInput.value.trim().slice(0, 64);
    const nextNote = noteInput.value.trim().slice(0, 500);
    let changed = false;
    if ((conv.alias || '') !== nextAlias) { conv.alias = nextAlias; conv.aliasUpdatedAt = now; changed = true; }
    if ((conv.note || '') !== nextNote) { conv.note = nextNote; conv.noteUpdatedAt = now; changed = true; }
    if (changed) {
      saveCacheSoon();
      scheduleContactMetaUpload();
      renderConversations();
      updateActiveChatHeader(conv);
      showToast('Контакт сохранён', 'ok', 1600);
    }
    dismiss();
  });
  actions.appendChild(save);
  actions.appendChild(clear);
  actions.appendChild(cancel);
  card.appendChild(actions);
  overlay.appendChild(card);
  document.body.appendChild(overlay);
  setTimeout(() => { try { aliasInput.focus(); } catch { /* ignore */ } }, 30);
}

// ---------- Скрытые чаты PIN, блокировки и доверенные устройства ----------
function hasHiddenPin() {
  try {
    const raw = localStorage.getItem('scweb.hidden.pin');
    if (!raw) return false;
    const parsed = JSON.parse(raw);
    return !!(parsed && parsed.salt && parsed.hash);
  } catch {
    return false;
  }
}

async function derivePinHash(pin, saltBytes) {
  const material = await crypto.subtle.importKey(
    'raw', new TextEncoder().encode(pin), 'PBKDF2', false, ['deriveBits']);
  const bits = await crypto.subtle.deriveBits(
    { name: 'PBKDF2', salt: saltBytes, iterations: 150000, hash: 'SHA-256' },
    material, 256);
  return SC.b64(new Uint8Array(bits));
}

async function setHiddenPin(pin) {
  const salt = SC.randomBytes(16);
  const hash = await derivePinHash(pin, salt);
  try {
    localStorage.setItem('scweb.hidden.pin', JSON.stringify({ salt: SC.b64(salt), hash }));
  } catch {
    throw new Error('Не удалось сохранить PIN в браузере.');
  }
}

async function verifyHiddenPin(pin) {
  try {
    const raw = JSON.parse(localStorage.getItem('scweb.hidden.pin') || 'null');
    if (!raw || !raw.salt || !raw.hash) return false;
    const hash = await derivePinHash(pin, SC.unb64(raw.salt));
    return hash === raw.hash;
  } catch {
    return false;
  }
}

function askPin(title, options = {}) {
  return new Promise((resolve) => {
    document.querySelectorAll('.pin-dialog-overlay').forEach((node) => node.remove());
    const overlay = makeElement('div', 'picker-overlay pin-dialog-overlay');
    const card = makeElement('div', 'picker-card');
    const head = makeElement('div', 'picker-head');
    head.appendChild(makeElement('h2', null, title));
    card.appendChild(head);
    const hint = options.confirm
      ? 'PIN из 4–8 цифр. Он защитит скрытые чаты на этом устройстве.'
      : 'Введите PIN скрытых чатов.';
    card.appendChild(makeElement('p', 'settings-hint', hint));
    const input = document.createElement('input');
    input.type = 'password';
    input.inputMode = 'numeric';
    input.maxLength = 8;
    input.autocomplete = 'off';
    input.placeholder = options.confirm ? 'Новый PIN (4–8 цифр)' : 'PIN';
    card.appendChild(input);
    const confirmInput = options.confirm ? document.createElement('input') : null;
    if (confirmInput) {
      confirmInput.type = 'password';
      confirmInput.inputMode = 'numeric';
      confirmInput.maxLength = 8;
      confirmInput.autocomplete = 'off';
      confirmInput.placeholder = 'Повторите PIN';
      const field = makeElement('label', 'settings-field');
      field.appendChild(confirmInput);
      card.appendChild(field);
    }
    const status = makeElement('div', 'settings-status');
    card.appendChild(status);
    const actions = makeElement('div', 'settings-actions');
    const ok = makeElement('button', 'primary-btn', 'Подтвердить');
    ok.type = 'button';
    const cancel = makeElement('button', 'ghost-btn', 'Отмена');
    cancel.type = 'button';
    actions.appendChild(ok);
    actions.appendChild(cancel);
    card.appendChild(actions);
    overlay.appendChild(card);
    document.body.appendChild(overlay);
    let done = false;
    const closeWith = (value) => {
      if (done) return;
      done = true;
      state.pinResolver = null;
      overlay.remove();
      resolve(value);
    };
    state.pinResolver = () => closeWith(null);
    cancel.addEventListener('click', () => closeWith(null));
    overlay.addEventListener('click', (event) => { if (event.target === overlay) closeWith(null); });
    const submit = async () => {
      const pin = input.value.trim();
      if (!/^\d{4,8}$/.test(pin)) {
        status.className = 'settings-status error';
        status.textContent = 'PIN должен состоять из 4–8 цифр.';
        return;
      }
      if (confirmInput && confirmInput.value.trim() !== pin) {
        status.className = 'settings-status error';
        status.textContent = 'PIN-коды не совпадают.';
        return;
      }
      ok.disabled = true;
      status.textContent = 'Проверка…';
      if (typeof options.verify === 'function') {
        let valid = false;
        try { valid = await options.verify(pin); } catch { valid = false; }
        if (!valid) {
          ok.disabled = false;
          status.className = 'settings-status error';
          status.textContent = 'Неверный PIN.';
          input.value = '';
          if (confirmInput) confirmInput.value = '';
          try { input.focus(); } catch { /* ignore */ }
          return;
        }
      }
      closeWith(pin);
    };
    ok.addEventListener('click', () => { submit().catch(() => {}); });
    for (const field of [input, confirmInput].filter(Boolean)) {
      field.addEventListener('keydown', (event) => {
        if (event.key === 'Enter') { event.preventDefault(); submit().catch(() => {}); }
      });
    }
    setTimeout(() => { try { input.focus(); } catch { /* ignore */ } }, 30);
  });
}

async function configureHiddenPin() {
  if (hasHiddenPin()) {
    const current = await askPin('Текущий PIN скрытых чатов', { verify: verifyHiddenPin });
    if (current === null) return;
  }
  const pin = await askPin('Новый PIN скрытых чатов', { confirm: true });
  if (pin === null) return;
  try {
    await setHiddenPin(pin);
    state.hiddenUnlocked = false;
    showToast('PIN скрытых чатов сохранён', 'ok', 1900);
    renderSettingsBody();
    renderFolderTabs();
    renderConversations();
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось сохранить PIN.', 'error');
  }
}

async function promptUnlockHiddenChats() {
  if (!hasHiddenPin()) {
    showToast('Сначала задайте PIN скрытых чатов в разделе «Безопасность».', 'error', 3200);
    return false;
  }
  const pin = await askPin('Скрытые чаты', { verify: verifyHiddenPin });
  return pin !== null;
}

function setConversationHidden(conv, hidden) {
  if (!conv || isSelfConversation(conv)) {
    showToast('«Избранное» нельзя скрыть.', 'error', 2000);
    return;
  }
  if (hidden && !hasHiddenPin()) {
    showToast('Сначала задайте PIN скрытых чатов в настройках → Безопасность.', 'error', 3200);
    return;
  }
  conv.hidden = !!hidden;
  saveCacheSoon();
  if (hidden && state.activeKey === conv.key) {
    closeConversationOnMobile();
  }
  if (!hidden && state.folderFilter === 'hidden') state.folderFilter = 'all';
  renderFolderTabs();
  renderConversations();
  if (state.activeKey === conv.key) renderMessages();
  showToast(hidden ? 'Чат скрыт. Открыть его можно через 🙈 в папках.' : 'Чат снова виден в списке', 'ok', 2200);
}

function toggleBlockedConversation(conv) {
  if (!conv || isSelfConversation(conv)) return;
  if (state.blocked.has(conv.key)) {
    state.blocked.delete(conv.key);
    showToast('Пользователь разблокирован', 'ok', 1700);
  } else {
    state.blocked.add(conv.key);
    showToast('Пользователь заблокирован. Его сообщения не будут доставляться.', 'ok', 2400);
  }
  saveCacheSoon();
  renderConversations();
  renderForwardList($('forwardSearch').value || '');
  if (state.activeKey === conv.key) {
    updateActiveChatHeader(conv);
    updateBlockedControls(conv);
    renderMessages();
  }
  if (!$('settingsOverlay').hidden && state.settingsTab === 'security') renderSettingsBody();
}

function updateBlockedControls(conv) {
  if (!conv || state.activeSpaceId) return;
  const blocked = state.blocked.has(conv.key);
  const selfChat = isSelfConversation(conv);
  if (blocked) {
    $('messageInput').disabled = true;
    $('messageInput').placeholder = 'Пользователь заблокирован';
    $('sendBtn').disabled = true;
    $('attachBtn').disabled = true;
    $('voiceBtn').disabled = true;
    if ($('pollBtn')) $('pollBtn').disabled = true;
    if ($('videoCircleBtn')) { $('videoCircleBtn').disabled = true; $('videoCircleBtn').hidden = true; }
    if ($('viewOnceBtn')) { $('viewOnceBtn').disabled = true; $('viewOnceBtn').hidden = true; }
    if ($('scheduleMsgBtn')) { $('scheduleMsgBtn').disabled = true; $('scheduleMsgBtn').hidden = false; }
    resetViewOnce();
  } else {
    $('messageInput').disabled = false;
    $('messageInput').placeholder = 'Сообщение…';
    $('sendBtn').disabled = false;
    $('attachBtn').disabled = false;
    $('voiceBtn').disabled = false;
    if ($('pollBtn')) $('pollBtn').disabled = false;
    if ($('videoCircleBtn')) { $('videoCircleBtn').disabled = false; $('videoCircleBtn').hidden = selfChat; }
    if ($('viewOnceBtn')) { $('viewOnceBtn').disabled = false; $('viewOnceBtn').hidden = selfChat; }
    if ($('scheduleMsgBtn')) { $('scheduleMsgBtn').disabled = false; $('scheduleMsgBtn').hidden = false; }
  }
}

function loadTrustedSessions() {
  try {
    const raw = JSON.parse(localStorage.getItem('scweb.trusted.sessions') || '[]');
    return new Set(Array.isArray(raw)
      ? raw.filter((value) => typeof value === 'string' && /^[A-Fa-f0-9]{64}$/.test(value))
      : []);
  } catch {
    return new Set();
  }
}

async function trustedSessionHash(identifier) {
  return SC.sha256Hex(SC.utf8(String(identifier || '')));
}

async function saveTrustedSessions(set) {
  try {
    const hashes = Array.from(set).filter((value) => /^[A-Fa-f0-9]{64}$/.test(value));
    localStorage.setItem('scweb.trusted.sessions', JSON.stringify(hashes));
  } catch { /* ignore */ }
}

// ---------- Досье: профиль, медиа и файлы ----------
function dossierMediaCategory(msg) {
  if (!msg || !msg.media || !msg.media.id || msg.decryptError) return null;
  const contentType = String(msg.media.contentType || '').toLowerCase();
  const kind = String(msg.kind || '').toLowerCase();
  if (kind === 'image' || contentType.startsWith('image/')) return 'photo';
  if (kind === 'video' || kind === 'videocircle' || contentType.startsWith('video/')) return 'video';
  if (kind === 'voice' || contentType.startsWith('audio/')) return 'audio';
  return 'file';
}

function extractDossierUrls(text) {
  const out = [];
  const value = String(text || '');
  const re = /https?:\/\/[^\s<>"']+/gi;
  let match;
  while ((match = re.exec(value))) {
    const url = match[0].replace(/[),.;:!?]+$/, '');
    if (url && !out.includes(url)) out.push(url);
  }
  return out;
}

function dossierItemTitle(msg, category) {
  const media = msg.media || {};
  if (category === 'audio') {
    return String(msg.kind || '').toLowerCase() === 'voice'
      ? 'Голосовое сообщение'
      : (media.fileName || 'Аудиофайл');
  }
  if (category === 'photo') return media.fileName || 'Фото';
  if (category === 'video') {
    return String(msg.kind || '').toLowerCase() === 'videocircle'
      ? 'Видеосообщение'
      : (media.fileName || 'Видео');
  }
  if (category === 'file') return media.fileName || 'Файл';
  return media.fileName || 'Файл';
}

function getDossierItems(conv) {
  const items = [];
  if (!conv || !Array.isArray(conv.messages)) return items;
  for (let i = conv.messages.length - 1; i >= 0; i -= 1) {
    const msg = conv.messages[i];
    if (!msg || msg.kind === 'pollvote' || msg.decryptError) continue;
    if (msg.isOnce && !msg.outgoing) continue;
    const date = Number(msg.sentAt) || 0;
    const category = dossierMediaCategory(msg);
    const text = String(msg.text || msg.rawText || '');
    if (category) {
      const media = msg.media || {};
      const durationMs = Number(media.durationMs) || 0;
      items.push({
        key: String(msg.id || ''),
        category,
        msg,
        date,
        durationMs,
        size: Number(media.size) || 0,
        title: dossierItemTitle(msg, category),
        subtitle: '',
        urls: extractDossierUrls(text),
        searchText: [media.fileName, media.contentType, text, msg.caption, category, dossierItemTitle(msg, category)]
          .filter(Boolean).join(' ').toLowerCase(),
      });
    } else {
      const urls = extractDossierUrls(text);
      if (urls.length > 0) {
        items.push({
          key: String(msg.id || ''),
          category: 'link',
          msg,
          date,
          durationMs: 0,
          size: 0,
          title: urls[0],
          subtitle: text,
          urls,
          searchText: [text, urls.join(' '), 'ссылка'].join(' ').toLowerCase(),
        });
      }
    }
  }
  items.sort((a, b) => (b.date - a.date) || String(b.key).localeCompare(String(a.key)));
  return items;
}

function dossierCounts(items) {
  const counts = { all: items.length, photo: 0, video: 0, audio: 0, file: 0, link: 0 };
  for (const item of items) {
    if (Object.prototype.hasOwnProperty.call(counts, item.category)) counts[item.category] += 1;
  }
  return counts;
}

function dossierPlural(n, one, few, many) {
  const mod10 = n % 10;
  const mod100 = n % 100;
  if (mod10 === 1 && mod100 !== 11) return one;
  if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return few;
  return many;
}

function dossierSummary(counts) {
  return [
    `${counts.photo} фото`,
    `${counts.video} видео`,
    `${counts.audio} аудио`,
    `${counts.file} ${dossierPlural(counts.file, 'файл', 'файла', 'файлов')}`,
    `${counts.link} ${dossierPlural(counts.link, 'ссылка', 'ссылки', 'ссылок')}`,
  ].join(' · ');
}

function dossierItemMeta(item) {
  const time = formatMsgTime(item.date);
  if (item.category === 'link') {
    const text = String(item.subtitle || item.title || '').replace(/\s+/g, ' ').trim();
    return time + (text ? ' · ' + text.slice(0, 140) : '');
  }
  const media = item.msg.media || {};
  const parts = [time];
  if (item.durationMs > 0) parts.push(formatPlaybackTime(item.durationMs / 1000));
  if (item.size > 0) parts.push(formatBytes(item.size));
  const fileName = String(media.fileName || '');
  const ext = fileName.includes('.') ? fileName.split('.').pop() : '';
  if (ext && ext.length <= 5) parts.push(ext.toUpperCase());
  return parts.join(' · ');
}

function getDossierFilteredItems(conv) {
  const filter = state.dossier.filter || 'all';
  const query = String(state.dossier.query || '').trim().toLowerCase();
  return getDossierItems(conv).filter((item) =>
    (filter === 'all' || item.category === filter) &&
    (!query || item.searchText.includes(query)));
}

async function copyDossierValue(value, label = '') {
  if (!value || value === '—') return;
  try {
    await navigator.clipboard.writeText(String(value));
    showToast(label ? `${label} скопирован` : 'Скопировано', 'ok', 1500);
  } catch {
    showToast('Не удалось скопировать в буфер обмена.', 'error');
  }
}

function addDossierInfoRow(parent, label, value, options = {}) {
  const row = makeElement('div', 'dossier-info-row');
  row.appendChild(makeElement('div', 'dossier-info-label', label));
  const val = makeElement('div', 'dossier-info-value' + (options.plain ? ' plain' : ''), value || '—');
  row.appendChild(val);
  if (options.copy && value && value !== '—') {
    const button = makeElement('button', 'dossier-copy-btn', '⧉');
    button.type = 'button';
    button.title = 'Копировать';
    button.setAttribute('aria-label', 'Копировать: ' + label);
    button.addEventListener('click', () => copyDossierValue(value, label));
    row.appendChild(button);
  }
  parent.appendChild(row);
}

function showDossierLightbox(url, title) {
  document.querySelectorAll('.dossier-lightbox').forEach((node) => node.remove());
  const box = makeElement('div', 'dossier-lightbox');
  const bar = makeElement('div', 'dossier-lightbox-bar');
  bar.appendChild(makeElement('div', 'dossier-lightbox-title', title || 'Фото'));
  const actions = makeElement('div', 'dossier-lightbox-actions');
  const download = document.createElement('a');
  download.href = safeMediaUrl(url);
  download.download = title || 'photo';
  download.textContent = 'Скачать';
  actions.appendChild(download);
  const close = makeElement('button', null, 'Закрыть');
  close.type = 'button';
  close.addEventListener('click', () => box.remove());
  actions.appendChild(close);
  bar.appendChild(actions);
  box.appendChild(bar);
  const img = document.createElement('img');
  img.src = safeMediaUrl(url);
  img.alt = title || 'Фото';
  box.appendChild(img);
  box.addEventListener('click', (event) => { if (event.target === box) box.remove(); });
  document.body.appendChild(box);
}

async function openDossierPhoto(item) {
  if (!item || !item.msg || !item.msg.media) return;
  const media = item.msg.media;
  let url = state.mediaUrls.get(media.id);
  if (!url) url = await ensureMediaLoaded(item.msg);
  if (!url) return;
  showDossierLightbox(url, media.fileName || 'Фото');
}

function openDossierLink(url) {
  if (!url) return;
  try {
    const anchor = document.createElement('a');
    anchor.href = safeMediaUrl(url);
    anchor.target = '_blank';
    anchor.rel = 'noopener noreferrer';
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
  } catch {
    showToast('Не удалось открыть ссылку.', 'error');
  }
}

function openDossierItem(item, conv) {
  if (!item) return;
  if (item.category === 'photo') {
    openDossierPhoto(item).catch(() => {});
  } else if (item.category === 'video') {
    closeDossierPanel();
    openVideoPlayer(conv, item.msg).catch(() => {});
  } else if (item.category === 'audio') {
    closeDossierPanel();
    openMiniPlayer(conv, item.msg).catch(() => {});
  } else if (item.category === 'file') {
    ensureMediaLoaded(item.msg, true).catch(() => {});
  } else if (item.category === 'link') {
    openDossierLink(item.urls && item.urls[0]);
  }
}

function createDossierItemElement(item, conv) {
  const row = makeElement('div', 'dossier-item');
  row.dataset.category = item.category;
  row.dataset.messageId = item.msg.id || '';
  const thumb = makeElement('button', 'dossier-thumb');
  thumb.type = 'button';
  const media = item.msg.media || {};
  const url = item.category === 'photo' ? (state.mediaUrls.get(media.id) || mediaThumbUrl(media)) : null;
  if (url) {
    const img = document.createElement('img');
    img.src = safeMediaUrl(url);
    img.alt = '';
    img.loading = 'lazy';
    thumb.appendChild(img);
  } else {
    const icons = { photo: '🖼', video: '🎬', audio: item.msg.kind === 'voice' ? '🎤' : '🎵', file: '📎', link: '🔗' };
    thumb.textContent = icons[item.category] || '📎';
    if (state.mediaLoading.has(media.id)) thumb.title = 'Загрузка…';
  }
  thumb.addEventListener('click', (event) => { event.stopPropagation(); openDossierItem(item, conv); });
  row.appendChild(thumb);

  const main = makeElement('button', 'dossier-item-main');
  main.type = 'button';
  main.appendChild(makeElement('div', 'dossier-item-title', item.title));
  main.appendChild(makeElement('div', 'dossier-item-sub', dossierItemMeta(item)));
  main.addEventListener('click', () => openDossierItem(item, conv));
  row.appendChild(main);

  const tools = makeElement('div', 'dossier-item-tools');
  if (item.category === 'link') {
    const copy = makeElement('button', 'dossier-tool', '⧉');
    copy.type = 'button';
    copy.title = 'Копировать ссылку';
    copy.setAttribute('aria-label', 'Копировать ссылку');
    copy.addEventListener('click', (event) => {
      event.stopPropagation();
      copyDossierValue(item.urls && item.urls[0], 'Ссылка');
    });
    tools.appendChild(copy);
  } else {
    const download = makeElement('button', 'dossier-tool', '⇩');
    download.type = 'button';
    download.title = 'Скачать';
    download.setAttribute('aria-label', 'Скачать ' + item.title);
    download.addEventListener('click', (event) => {
      event.stopPropagation();
      ensureMediaLoaded(item.msg, true).catch(() => {});
    });
    tools.appendChild(download);
  }
  const jump = makeElement('button', 'dossier-tool', '↗');
  jump.type = 'button';
  jump.title = 'Показать в чате';
  jump.setAttribute('aria-label', 'Показать в чате');
  jump.addEventListener('click', (event) => {
    event.stopPropagation();
    closeDossierPanel();
    jumpToMessage(conv.key, item.msg.id);
  });
  tools.appendChild(jump);
  row.appendChild(tools);
  return row;
}

function fillDossierMediaList(list, conv) {
  if (!list) return;
  list.textContent = '';
  const items = getDossierFilteredItems(conv);
  if (items.length === 0) {
    const empty = makeElement('div', 'dossier-empty');
    empty.appendChild(makeElement('div', 'empty-mark', state.dossier.query ? '🔎' : '📂'));
    const message = state.dossier.query
      ? 'Ничего не найдено. Попробуйте изменить запрос.'
      : 'В этой категории пока нет файлов и ссылок.';
    empty.appendChild(document.createTextNode(message));
    list.appendChild(empty);
    return;
  }
  let lastDay = null;
  for (const item of items) {
    const day = formatDay(item.date);
    if (day !== lastDay) {
      lastDay = day;
      list.appendChild(makeElement('div', 'dossier-date', day));
    }
    list.appendChild(createDossierItemElement(item, conv));
  }
}

function scheduleDossierPhotoLoads(conv) {
  if (!state.dossier.open || state.dossier.tab !== 'media' || state.dossier.photoQueueRunning) return;
  const items = getDossierFilteredItems(conv).filter((item) => {
    if (item.category !== 'photo' || !item.msg.media) return false;
    const id = item.msg.media.id;
    return !state.mediaUrls.has(id) && !state.mediaFailed.has(id) && !state.mediaLoading.has(id) &&
      (Number(item.msg.media.size) || 0) <= 15 * 1024 * 1024;
  }).slice(0, 10);
  if (items.length === 0) return;
  state.dossier.photoQueueRunning = true;
  let index = 0;
  const next = () => {
    if (!state.dossier.open || state.dossier.tab !== 'media') {
      state.dossier.photoQueueRunning = false;
      return;
    }
    if (index >= items.length) {
      state.dossier.photoQueueRunning = false;
      const currentList = document.getElementById('dossierMediaList');
      if (currentList) fillDossierMediaList(currentList, conv);
      return;
    }
    const item = items[index++];
    const id = item.msg.media.id;
    if (state.mediaUrls.has(id) || state.mediaFailed.has(id) || state.mediaLoading.has(id)) {
      next();
      return;
    }
    ensureMediaLoaded(item.msg).catch(() => {}).finally(() => {
      if (state.dossier.open && state.dossier.tab === 'media') {
        const currentList = document.getElementById('dossierMediaList');
        if (currentList) fillDossierMediaList(currentList, conv);
      }
      setTimeout(next, 70);
    });
  };
  next();
}

function renderDossierProfile(container, conv, counts) {
  const wrap = makeElement('div', 'dossier-profile');
  const name = conversationName(conv);
  const self = isSelfConversation(conv);
  const coverUrl = !self ? avatarDataUrl(conv.profile.coverBase64) : null;
  if (coverUrl) {
    const cover = makeElement('div', 'dossier-cover');
    cover.style.backgroundImage = safeCssImageUrl(coverUrl);
    wrap.appendChild(cover);
  }
  const hero = makeElement('div', 'dossier-hero');
  const avatar = makeAvatar(name, conv.profile);
  avatar.classList.add('dossier-avatar');
  hero.appendChild(avatar);
  hero.appendChild(makeElement('div', 'dossier-name', name));
  hero.appendChild(makeElement('div', 'dossier-tag', self
    ? 'Сохранённые сообщения и вложения'
    : '@' + (conv.profile.tag || conv.profile.username)));
  if (self) {
    hero.appendChild(makeElement('div', 'dossier-self-note', 'Локально в этом браузере'));
  } else {
    const statusParts = [];
    const statusExpires = Number(conv.profile.statusExpiresAtUnixMs) || 0;
    if (conv.profile.statusText && (!statusExpires || statusExpires > Date.now())) statusParts.push(conv.profile.statusText);
    if (conv.profile.statusMessage && conv.profile.statusMessage !== 'Онлайн') statusParts.push(conv.profile.statusMessage);
    if (statusParts.length) hero.appendChild(makeElement('div', 'dossier-tag', statusParts.join(' · ').slice(0, 220)));
    if (conv.profile.bio) hero.appendChild(makeElement('div', 'dossier-tag', conv.profile.bio.slice(0, 300)));
  }
  wrap.appendChild(hero);
  if (conv.note) {
    const note = makeElement('div', 'dossier-note');
    note.appendChild(makeElement('strong', null, 'Заметка'));
    note.appendChild(document.createTextNode(conv.note));
    wrap.appendChild(note);
  }

  const actions = makeElement('div', 'dossier-actions');
  const addAction = (label, icon, handler, options = {}) => {
    const button = makeElement('button', 'dossier-action-btn' + (options.active ? ' active' : '') + (options.danger ? ' danger' : ''));
    button.type = 'button';
    button.textContent = `${icon} ${label}`;
    button.addEventListener('click', handler);
    actions.appendChild(button);
  };
  addAction('Написать', '💬', () => {
    closeDossierPanel();
    if (state.blocked.has(conv.key)) {
      showToast('Пользователь заблокирован. Разблокируйте его в меню чата.', 'error', 2600);
      return;
    }
    try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
  });
  addAction('Поиск в чате', '🔍', () => {
    closeDossierPanel();
    openChatSearch();
  });
  if (!self && !state.blocked.has(conv.key)) {
    addAction('Позвонить', '📞', () => {
      closeDossierPanel();
      callStartOutgoing(false).catch(() => {});
    });
    addAction('Видеозвонок', '📹', () => {
      closeDossierPanel();
      callStartOutgoing(true).catch(() => {});
    });
  }
  if (!isSelfConversation(conv)) {
    addAction(conv.muted ? 'Включить звук' : 'Без звука', conv.muted ? '🔔' : '🔕', () => {
      setConversationFlag(conv, 'muted', !conv.muted);
      renderDossier();
    }, { active: conv.muted });
    addAction(conv.favorite ? 'Убрать из избранного' : 'В избранное', conv.favorite ? '★' : '☆', () => {
      setConversationFlag(conv, 'favorite', !conv.favorite);
      renderDossier();
    }, { active: conv.favorite });
    addAction('Заметка и имя', '📝', () => {
      closeDossierPanel();
      openContactMetaEditor(conv);
    });
    const blocked = state.blocked.has(conv.key);
    addAction(blocked ? 'Разблокировать' : 'Заблокировать', blocked ? '✅' : '🚫', () => {
      toggleBlockedConversation(conv);
      renderDossier();
    }, { danger: !blocked });
  }
  wrap.appendChild(actions);

  const stats = makeElement('div', 'dossier-stats');
  const statDefs = [
    ['photo', 'Фото'],
    ['video', 'Видео'],
    ['audio', 'Голосовые'],
    ['file', 'Файлы'],
    ['link', 'Ссылки'],
  ];
  for (const [key, label] of statDefs) {
    const button = makeElement('button', 'dossier-stat');
    button.type = 'button';
    button.appendChild(makeElement('strong', null, String(counts[key] || 0)));
    button.appendChild(makeElement('span', null, label));
    button.addEventListener('click', () => {
      state.dossier.tab = 'media';
      state.dossier.filter = key;
      state.dossier.query = '';
      $('dossierBody').scrollTop = 0;
      renderDossier();
    });
    stats.appendChild(button);
  }
  wrap.appendChild(stats);

  const info = makeElement('div', 'dossier-info');
  const infoUser = self ? state.user.username : conv.profile.username;
  const infoTag = self ? (state.user.tag || state.user.username) : (conv.profile.tag || conv.profile.username);
  const infoFingerprint = (self ? state.user.fingerprint : conv.profile.fingerprint) || '—';
  const infoId = (self ? state.user.id : conv.profile.id) || '—';
  addDossierInfoRow(info, self ? 'Аккаунт' : 'Пользователь', '@' + infoUser, { plain: true, copy: true });
  addDossierInfoRow(info, 'Тег', '@' + infoTag, { plain: true, copy: true });
  addDossierInfoRow(info, 'Отпечаток ключа', infoFingerprint, { copy: true });
  addDossierInfoRow(info, 'ID', infoId, {});
  wrap.appendChild(info);
  container.appendChild(wrap);
}

function renderDossierMedia(container, conv, counts) {
  const wrap = makeElement('div', 'dossier-media');
  wrap.appendChild(makeElement('div', 'dossier-media-summary', dossierSummary(counts)));
  const filters = makeElement('div', 'dossier-filters');
  const filterDefs = [
    ['all', 'Все'],
    ['photo', 'Фото'],
    ['video', 'Видео'],
    ['audio', 'Голосовые'],
    ['file', 'Файлы'],
    ['link', 'Ссылки'],
  ];
  for (const [key, label] of filterDefs) {
    const button = makeElement('button', 'dossier-filter' + (state.dossier.filter === key ? ' active' : ''),
      `${label} · ${counts[key] || 0}`);
    button.type = 'button';
    button.addEventListener('click', () => {
      state.dossier.filter = key;
      $('dossierBody').scrollTop = 0;
      renderDossier();
    });
    filters.appendChild(button);
  }
  wrap.appendChild(filters);

  const searchRow = makeElement('div', 'dossier-search-row');
  const search = document.createElement('input');
  search.type = 'search';
  search.placeholder = 'Поиск по файлам и подписям…';
  search.maxLength = 200;
  search.autocomplete = 'off';
  search.value = state.dossier.query || '';
  const list = makeElement('div', 'dossier-media-list' + (state.dossier.grid ? ' grid' : ''));
  list.id = 'dossierMediaList';
  const layout = makeElement('button', 'ghost-btn dossier-layout-btn', state.dossier.grid ? '☰' : '▦');
  layout.type = 'button';
  layout.title = state.dossier.grid ? 'Показать списком' : 'Показать сеткой';
  layout.setAttribute('aria-label', layout.title);
  layout.addEventListener('click', () => {
    state.dossier.grid = !state.dossier.grid;
    renderDossier();
  });
  search.addEventListener('input', () => {
    state.dossier.query = search.value;
    fillDossierMediaList(list, conv);
    scheduleDossierPhotoLoads(conv);
  });
  searchRow.appendChild(search);
  searchRow.appendChild(layout);
  wrap.appendChild(searchRow);
  wrap.appendChild(list);
  fillDossierMediaList(list, conv);
  container.appendChild(wrap);
  scheduleDossierPhotoLoads(conv);
}

function renderDossier() {
  if (!state.dossier.open) return;
  const panel = $('dossierPanel');
  if (!panel || panel.hidden) return;
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || state.activeSpaceId) {
    closeDossierPanel();
    return;
  }
  const tab = state.dossier.tab === 'media' ? 'media' : 'profile';
  state.dossier.tab = tab;
  const items = getDossierItems(conv);
  const counts = dossierCounts(items);
  $('dossierTitle').textContent = tab === 'media' ? 'Медиа и файлы' : 'Досье';
  $('dossierSubtitle').textContent = tab === 'media'
    ? dossierSummary(counts)
    : (isSelfConversation(conv)
      ? 'Локально в этом браузере'
      : '@' + (conv.profile.tag || conv.profile.username));
  for (const [btnId, key] of [['dossierTabProfile', 'profile'], ['dossierTabMedia', 'media']]) {
    const button = $(btnId);
    if (!button) continue;
    const active = key === tab;
    button.classList.toggle('active', active);
    button.setAttribute('aria-selected', String(active));
  }
  const body = $('dossierBody');
  const scrollTop = body.scrollTop;
  body.textContent = '';
  if (tab === 'media') renderDossierMedia(body, conv, counts);
  else renderDossierProfile(body, conv, counts);
  body.scrollTop = scrollTop;
  if (tab === 'media') scheduleDossierPhotoLoads(conv);
}

async function refreshDossierProfile(conv) {
  if (!conv || isSelfConversation(conv) || !conv.profile || !conv.profile.username) return;
  try {
    const fresh = await fetchProfile(conv.profile.username);
    if (!fresh || !fresh.id) return;
    conv.profile = ensureProfileCache(mergeProfileFields(conv.profile, fresh));
    if (state.activeKey === conv.key) updateActiveChatHeader(conv);
    scheduleDossierRefresh();
  } catch { /* оставляем сохранённый профиль */ }
}

function switchDossierTab(tab) {
  const next = tab === 'media' ? 'media' : 'profile';
  if (state.dossier.tab === next) { renderDossier(); return; }
  state.dossier.tab = next;
  const body = $('dossierBody');
  if (body) body.scrollTop = 0;
  renderDossier();
}

function openDossierPanel(tab = 'profile') {
  if (!state.activeKey || state.activeSpaceId) return;
  const conv = state.conversations.get(state.activeKey);
  if (!conv) return;
  if (state.dossier.conversationKey !== conv.key) {
    state.dossier.conversationKey = conv.key;
    state.dossier.filter = 'all';
    state.dossier.query = '';
    state.dossier.grid = false;
  }
  state.dossier.tab = tab === 'media' ? 'media' : 'profile';
  state.dossier.open = true;
  const panel = $('dossierPanel');
  const scrim = $('dossierScrim');
  panel.hidden = false;
  scrim.hidden = false;
  const body = $('dossierBody');
  if (body) body.scrollTop = 0;
  renderDossier();
  refreshDossierProfile(conv).catch(() => {});
  try { $('dossierClose').focus({ preventScroll: true }); } catch { /* ignore */ }
}

function closeDossierPanel() {
  const panel = $('dossierPanel');
  const scrim = $('dossierScrim');
  if (panel) panel.hidden = true;
  if (scrim) scrim.hidden = true;
  state.dossier.open = false;
  state.dossier.photoQueueRunning = false;
  clearTimeout(state.dossierRefreshTimer);
  state.dossierRefreshTimer = null;
  document.querySelectorAll('.dossier-lightbox').forEach((node) => node.remove());
}

function scheduleDossierRefresh() {
  if (!state.dossier.open) return;
  clearTimeout(state.dossierRefreshTimer);
  state.dossierRefreshTimer = setTimeout(() => {
    state.dossierRefreshTimer = null;
    if (state.dossier.open) renderDossier();
  }, 90);
}

function bindUi() {
  $('authForm').addEventListener('submit', handleLogin);
  $('registerSubmit').addEventListener('click', handleRegister);
  $('restoreKeyBtn').addEventListener('click', () => { handleRestoreKeysClick().catch(() => {}); });
  $('recoveryOpen').addEventListener('click', openRecoveryOverlay);
  $('recoveryClose').addEventListener('click', closeRecoveryOverlay);
  $('recoveryCancel').addEventListener('click', closeRecoveryOverlay);
  $('recoveryForm').addEventListener('submit', handleRecoverySubmit);
  $('recoveryOverlay').addEventListener('click', (event) => {
    if (event.target === $('recoveryOverlay')) closeRecoveryOverlay();
  });
  $('logoutBtn').addEventListener('click', handleLogout);
  $('newChatForm').addEventListener('submit', handleNewChat);
  $('settingsBtn').addEventListener('click', () => openSettings(state.settingsTab || 'profile'));
  $('settingsClose').addEventListener('click', closeSettings);
  $('settingsOverlay').addEventListener('click', (event) => {
    if (event.target === $('settingsOverlay')) closeSettings();
  });
  $('settingsTabs').addEventListener('click', (event) => {
    const tab = event.target && event.target.closest ? event.target.closest('[data-settings-tab]') : null;
    if (!tab) return;
    state.settingsTab = tab.dataset.settingsTab || 'profile';
    state.settingsAvatarDraft = undefined;
    renderSettingsTabs();
    renderSettingsBody();
  });
  $('forwardClose').addEventListener('click', closeForwardPicker);
  $('forwardOverlay').addEventListener('click', (event) => {
    if (event.target === $('forwardOverlay')) closeForwardPicker();
  });
  $('forwardSearch').addEventListener('input', () => renderForwardList($('forwardSearch').value));
  $('createSpaceBtn').addEventListener('click', openSpaceCreate);
  $('refreshSpacesBtn').addEventListener('click', () => { loadSpaces().catch(() => {}); });
  $('spaceCreateClose').addEventListener('click', closeSpaceCreate);
  $('spaceCreateOverlay').addEventListener('click', (event) => {
    if (event.target === $('spaceCreateOverlay')) closeSpaceCreate();
  });
  $('spaceCreateSubmit').addEventListener('click', () => { submitCreateSpace().catch(() => {}); });
  $('qrLoginOpen').addEventListener('click', () => {
    $('qrOverlay').hidden = false;
    startQrPairing().catch(() => {});
  });
  $('qrClose').addEventListener('click', () => closeQrOverlay());
  $('qrOverlay').addEventListener('click', (event) => {
    if (event.target === $('qrOverlay')) closeQrOverlay();
  });
  $('qrRetry').addEventListener('click', () => { startQrPairing().catch(() => {}); });
  $('qrCopy').addEventListener('click', async () => {
    const qrText = state.qr && state.qr.qrText;
    if (!qrText) return;
    try {
      await navigator.clipboard.writeText(qrText);
      showToast('QR-код скопирован текстом', 'ok', 1800);
    } catch {
      showToast('Буфер обмена недоступен.', 'error', 2200);
    }
  });
  $('qrSasConfirm').addEventListener('click', () => { completeQrPairingLogin().catch(() => {}); });
  $('chatDossierBtn').addEventListener('click', () => openDossierPanel('profile'));
  $('dossierClose').addEventListener('click', closeDossierPanel);
  $('dossierScrim').addEventListener('click', closeDossierPanel);
  $('dossierTabProfile').addEventListener('click', () => switchDossierTab('profile'));
  $('dossierTabMedia').addEventListener('click', () => switchDossierTab('media'));
  $('chatAvatar').addEventListener('click', () => {
    if (state.activeKey && !state.activeSpaceId) openDossierPanel('profile');
  });
  $('chatName').addEventListener('click', () => {
    if (state.activeKey && !state.activeSpaceId) openDossierPanel('profile');
  });
  document.querySelectorAll('[data-password-toggle]').forEach((button) => {
    button.addEventListener('click', () => {
      const id = button.getAttribute('data-password-toggle');
      const input = id ? $(id) : null;
      if (!input) return;
      const show = input.type === 'password';
      input.type = show ? 'text' : 'password';
      button.textContent = show ? 'Скрыть' : 'Показать';
      const label = show ? 'Скрыть пароль' : 'Показать пароль';
      button.setAttribute('aria-label', label);
      button.title = label;
      try { input.focus({ preventScroll: true }); } catch { /* ignore */ }
    });
  });
  document.querySelectorAll('.auth-password').forEach((input) => {
    const capsHint = () => {
      const field = input.closest('.auth-field');
      return field ? field.querySelector('.auth-caps') : null;
    };
    const updateCaps = (event) => {
      const hint = capsHint();
      if (!hint) return;
      let on = false;
      try { on = !!(event.getModifierState && event.getModifierState('CapsLock')); } catch { on = false; }
      hint.hidden = !on;
    };
    input.addEventListener('keydown', updateCaps);
    input.addEventListener('keyup', updateCaps);
    input.addEventListener('blur', () => {
      const hint = capsHint();
      if (hint) hint.hidden = true;
    });
  });
  $('authThemeToggle').addEventListener('click', toggleAuthTheme);
  const toggleSpaceTopicsPanel = async () => {
    const space = state.activeSpaceId ? state.spaces.get(state.activeSpaceId) : null;
    if (!space || !spaceSupportsTopics(space)) return;
    state.spaceTopicsOpen = !state.spaceTopicsOpen;
    if (state.spaceTopicsOpen) await ensureSpaceTopics(space.id, true);
    renderSpaceTopicsPanel();
    renderSpaceToolbar();
    renderMessages();
  };
  $('spaceTopicsBtn').addEventListener('click', () => { toggleSpaceTopicsPanel().catch(() => {}); });
  $('spaceTopicsToggle').addEventListener('click', () => { toggleSpaceTopicsPanel().catch(() => {}); });
  $('spacePinnedBtn').addEventListener('click', openSpacePinnedOverlay);
  $('spaceScheduledBtn').addEventListener('click', openSpaceScheduleOverlay);
  $('spaceScheduleBtn').addEventListener('click', openSpaceScheduleOverlay);
  $('spaceMembersBtn').addEventListener('click', () => { openSpaceManage(state.activeSpaceId, 'members').catch(() => {}); });
  $('spaceManageBtn').addEventListener('click', () => { openSpaceManage(state.activeSpaceId, '').catch(() => {}); });
  $('spaceInviteBtn').addEventListener('click', () => { openSpaceManage(state.activeSpaceId, 'invite').catch(() => {}); });
  $('spaceSettingsBtn').addEventListener('click', () => { openSpaceManage(state.activeSpaceId, 'settings').catch(() => {}); });
  $('spaceManageClose').addEventListener('click', closeSpaceManage);
  $('spaceManageOverlay').addEventListener('click', (event) => {
    if (event.target === $('spaceManageOverlay')) closeSpaceManage();
  });
  $('spaceScheduleClose').addEventListener('click', closeSpaceScheduleOverlay);
  $('spaceScheduleOverlay').addEventListener('click', (event) => {
    if (event.target === $('spaceScheduleOverlay')) closeSpaceScheduleOverlay();
  });
  $('spaceScheduleSubmit').addEventListener('click', () => { submitScheduledSpacePost().catch(() => {}); });
  $('spaceMentionsBtn').addEventListener('click', jumpToNextSpaceMention);
  $('spaceCommentsClose').addEventListener('click', closeSpaceComments);
  $('spaceCommentsOverlay').addEventListener('click', (event) => {
    if (event.target === $('spaceCommentsOverlay')) closeSpaceComments();
  });
  $('spaceCommentsSend').addEventListener('click', () => { sendSpaceComment().catch(() => {}); });
  $('spaceCommentsInput').addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      sendSpaceComment().catch(() => {});
    }
  });
  $('storyAudienceInput').addEventListener('change', () => {
    const isSpace = $('storyAudienceInput').value === 'space';
    $('storySpaceField').hidden = !isSpace;
  });
  $('folderClose').addEventListener('click', closeFolderManager);
  $('folderOverlay').addEventListener('click', (event) => {
    if (event.target === $('folderOverlay')) closeFolderManager();
  });
  $('folderNewBtn').addEventListener('click', () => {
    state.folderEditing = null;
    renderFolderManager();
    try { $('folderNameInput').focus(); } catch { /* ignore */ }
  });
  $('folderSaveBtn').addEventListener('click', saveFolderFromForm);
  $('folderDeleteBtn').addEventListener('click', () => {
    if (state.folderEditing) deleteFolderByName(state.folderEditing);
  });
  $('storyClose').addEventListener('click', closeStoryViewer);
  $('storyDelete').addEventListener('click', () => { deleteCurrentStory().catch(() => {}); });
  $('storyViewsBtn').addEventListener('click', () => {
    const viewer = state.storyViewer;
    const story = viewer && viewer.items[viewer.index];
    if (story && story.isMine && !viewer.isHighlight) openStoryViewersOverlay(story.id).catch(() => {});
  });
  $('storyHighlightBtn').addEventListener('click', () => {
    const viewer = state.storyViewer;
    const story = viewer && viewer.items[viewer.index];
    if (story && story.isMine && !viewer.isHighlight) saveStoryHighlight(story);
  });
  $('storySaveBtn').addEventListener('click', () => {
    const viewer = state.storyViewer;
    const story = viewer && viewer.items[viewer.index];
    if (story) downloadStoryFile(story);
  });
  $('storyPauseBtn').addEventListener('click', toggleStoryPause);
  $('storyPrev').addEventListener('click', prevStory);
  $('storyNext').addEventListener('click', nextStory);
  $('storyReplySend').addEventListener('click', () => { sendStoryReply().catch(() => {}); });
  $('storyReplyInput').addEventListener('keydown', (event) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      sendStoryReply().catch(() => {});
    }
  });
  $('storyViewer').addEventListener('click', (event) => {
    if (event.target === $('storyViewer')) closeStoryViewer();
  });
  $('storyComposeClose').addEventListener('click', closeStoryCompose);
  $('storyCompose').addEventListener('click', (event) => {
    if (event.target === $('storyCompose')) closeStoryCompose();
  });
  $('storyPickImageBtn').addEventListener('click', () => $('storyImageInput').click());
  $('storyPickVideoBtn').addEventListener('click', () => $('storyVideoInput').click());
  $('storyImageInput').addEventListener('change', async () => {
    const input = $('storyImageInput');
    const file = input.files && input.files[0];
    input.value = '';
    if (!file) return;
    try {
      const base64 = await readImageFileAsBase64(file, 1080);
      state.storyComposeImage = base64;
      state.storyComposeVideo = '';
      state.storyComposeVideoContentType = '';
      $('storyVideoInput').value = '';
      $('storyImageName').textContent = (file.name || 'Фото') + ' · ' + formatBytes(file.size);
    } catch (err) {
      state.storyComposeImage = null;
      $('storyImageName').textContent = 'Без фото и видео';
      showToast(err && err.message ? err.message : 'Не удалось прочитать изображение.', 'error');
    }
  });
  $('storyVideoInput').addEventListener('change', async () => {
    const input = $('storyVideoInput');
    const file = input.files && input.files[0];
    input.value = '';
    if (!file) return;
    if (file.size > 4 * 1024 * 1024) {
      showToast('Видео для истории: максимум 4 МБ.', 'error', 3200);
      return;
    }
    try {
      const bytes = new Uint8Array(await file.arrayBuffer());
      state.storyComposeVideo = SC.b64(bytes);
      state.storyComposeVideoContentType = file.type || 'video/mp4';
      state.storyComposeImage = null;
      $('storyImageInput').value = '';
      $('storyImageName').textContent = '🎬 ' + (file.name || 'Видео') + ' · ' + formatBytes(file.size);
    } catch {
      state.storyComposeVideo = '';
      $('storyImageName').textContent = 'Без фото и видео';
      showToast('Не удалось прочитать видео.', 'error');
    }
  });
  $('storyStickerTypeInput').addEventListener('change', () => {
    const kind = $('storyStickerTypeInput').value;
    $('storyStickerFields').hidden = !kind;
    $('storyStickerOptionsInput').hidden = kind !== 'poll';
  });
  $('storyExcludeBtn').addEventListener('click', openStoryExcludeOverlay);
  $('storyExcludeClose').addEventListener('click', closeStoryExcludeOverlay);
  $('storyExcludeOverlay').addEventListener('click', (event) => {
    if (event.target === $('storyExcludeOverlay')) closeStoryExcludeOverlay();
  });
  $('storyExcludeSearch').addEventListener('input', renderStoryExcludeList);
  $('storyExcludeApply').addEventListener('click', applyStoryExclusions);
  $('storyPublishBtn').addEventListener('click', () => { publishStory().catch(() => {}); });
  $('pollBtn').addEventListener('click', openPollCreate);
  $('pollClose').addEventListener('click', closePollCreate);
  $('pollOverlay').addEventListener('click', (event) => {
    if (event.target === $('pollOverlay')) closePollCreate();
  });
  $('pollAddOptionBtn').addEventListener('click', () => addPollOptionRow());
  $('pollQuizInput').addEventListener('change', refreshPollOptionUi);
  $('pollMultipleInput').addEventListener('change', refreshPollOptionUi);
  $('pollCreateBtn').addEventListener('click', () => { submitPollCreate().catch(() => {}); });
  $('emojiBtn').addEventListener('click', () => toggleEmojiPanel());
  $('aiBtn').addEventListener('click', openAiChat);
  $('callAudioBtn').addEventListener('click', () => { callStartOutgoing(false).catch(() => {}); });
  $('callVideoBtn').addEventListener('click', () => { callStartOutgoing(true).catch(() => {}); });
  $('callLogBtn').addEventListener('click', openCallLog);
  $('aboutSupportClose').addEventListener('click', closeAboutSupport);
  $('aboutSupportOverlay').addEventListener('click', (event) => {
    if (event.target === $('aboutSupportOverlay')) closeAboutSupport();
  });
  $('aboutStarBtn').addEventListener('click', () => aboutOpenUrl(aboutLinks().repo));
  $('aboutStarRefresh').addEventListener('click', () => { loadAboutStars(true).catch(() => {}); });
  $('aboutShareBtn').addEventListener('click', () => { aboutShare().catch(() => {}); });
  $('aboutCopyLinkBtn').addEventListener('click', () => { aboutCopyLink().catch(() => {}); });
  $('aboutReleasesBtn').addEventListener('click', () => aboutOpenUrl(aboutLinks().releases));
  $('aboutDocsBtn').addEventListener('click', () => aboutOpenUrl(aboutLinks().docs));
  $('aboutRepoBtn').addEventListener('click', () => aboutOpenUrl(aboutLinks().repo));
  $('spaceCallBtn').addEventListener('click', () => { callStartOutgoingGroup(false).catch(() => {}); });
  $('spaceCallLinkBtn').addEventListener('click', () => callOpenLinkDialog('setup'));
  $('callLinkClose').addEventListener('click', callCloseLinkDialog);
  $('callLinkAudioBtn').addEventListener('click', () => callCreateLink(false));
  $('callLinkVideoBtn').addEventListener('click', () => callCreateLink(true));
  $('callLinkJoinOpenBtn').addEventListener('click', () => callOpenLinkDialog('join'));
  $('callLinkJoinBtn').addEventListener('click', () => {
    const link = callParseLink($('callLinkPaste').value);
    if (!link) { showToast('Некорректная ссылка на звонок.', 'error', 3200); return; }
    $('callLinkPaste').value = '';
    callJoinLink(link).catch(() => {});
  });
  $('callLinkStartBtn').addEventListener('click', () => {
    if (state.call.linkDialogData) callJoinLink(callParseLink(state.call.linkDialogData.web)).catch(() => {});
  });
  $('callLinkDoneBtn').addEventListener('click', callCloseLinkDialog);
  $('callLinkNativeCopy').addEventListener('click', () => { callCopyText($('callLinkNativeInput').value).catch(() => {}); });
  $('callLinkWebCopy').addEventListener('click', () => { callCopyText($('callLinkWebInput').value).catch(() => {}); });
  $('callLinkOverlay').addEventListener('click', (event) => {
    if (event.target === $('callLinkOverlay')) callCloseLinkDialog();
  });
  $('callScreenBtn').addEventListener('click', () => { callToggleScreen().catch(() => {}); });
  $('callReactionBtn').setAttribute('aria-expanded', 'false');
  $('callReactionBtn').addEventListener('click', (event) => {
    event.stopPropagation();
    callToggleReactionPicker();
  });
  $('callChatBtn').addEventListener('click', (event) => {
    event.stopPropagation();
    callToggleCallChat();
  });
  $('callChatClose').addEventListener('click', () => callToggleCallChat(false));
  $('callChatForm').addEventListener('submit', (event) => { handleCallChatSubmit(event).catch(() => {}); });
  $('callChatInput').addEventListener('input', callChatResizeInput);
  $('callChatInput').addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      $('callChatForm').requestSubmit();
    }
  });
  document.querySelectorAll('.call-reaction-choice').forEach((button) => {
    button.addEventListener('click', (event) => {
      event.stopPropagation();
      const emoji = button.getAttribute('data-emoji') || '';
      if (emoji) callSendReaction(emoji);
    });
  });
  $('callStage').addEventListener('click', (event) => {
    const picker = $('callReactionPicker');
    if (!picker || picker.hidden) return;
    const target = event.target;
    if (target && target.closest && (target.closest('#callReactionPicker') || target.closest('#callReactionBtn'))) return;
    callToggleReactionPicker(false);
  });
  $('callLogClose').addEventListener('click', closeCallLog);
  $('callLogOverlay').addEventListener('click', (event) => {
    if (event.target === $('callLogOverlay')) closeCallLog();
  });
  $('callLogClearBtn').addEventListener('click', () => {
    if (!window.confirm('Очистить журнал звонков?')) return;
    state.callLogs = [];
    saveCacheSoon();
    updateCallLogBadge();
    openCallLog();
    showToast('Журнал звонков очищен', 'ok', 1600);
  });
  $('callDeclineBtn').addEventListener('click', () => callEnd('declined', 'decline'));
  $('callAnswerAudioBtn').addEventListener('click', () => { callAcceptIncoming(false).catch(() => {}); });
  $('callAnswerVideoBtn').addEventListener('click', () => { callAcceptIncoming(true).catch(() => {}); });
  $('callEndBtn').addEventListener('click', () => callEnd(null, 'end'));
  $('callMinEndBtn').addEventListener('click', () => callEnd(null, 'end'));
  $('callMuteBtn').addEventListener('click', () => {
    const stream = state.call.localStream;
    if (!stream) return;
    state.call.muted = !state.call.muted;
    stream.getAudioTracks().forEach((track) => { track.enabled = !state.call.muted; });
    $('callMuteBtn').classList.toggle('off', state.call.muted);
    $('callMuteBtn').textContent = state.call.muted ? '🔇' : '🎤';
    callUpdateStageMode();
  });
  $('callCamBtn').addEventListener('click', () => {
    const stream = state.call.localStream;
    if (!stream) return;
    state.call.camOff = !state.call.camOff;
    stream.getVideoTracks().forEach((track) => { track.enabled = !state.call.camOff; });
    $('callCamBtn').classList.toggle('off', state.call.camOff);
    $('callCamBtn').textContent = state.call.camOff ? '🚫' : '📹';
    callUpdateStageMode();
  });
  $('callMinBtn').addEventListener('click', () => {
    state.call.minimized = true;
    callToggleReactionPicker(false);
    $('callStage').classList.add('minimized');
  });
  $('callExpandBtn').addEventListener('click', () => {
    state.call.minimized = false;
    $('callStage').classList.remove('minimized');
  });
  $('aiCloseBtn').addEventListener('click', closeAiChat);
  $('aiBackBtn').addEventListener('click', () => $('aiShell').classList.toggle('sidebar-open'));
  $('aiNewChatBtn').addEventListener('click', () => {
    aiCreateSession();
    $('aiShell').classList.remove('sidebar-open');
    try { $('aiInput').focus({ preventScroll: true }); } catch { /* ignore */ }
  });
  $('aiSearchInput').addEventListener('input', () => {
    state.aiSearch = $('aiSearchInput').value;
    renderAiSessions();
  });
  $('aiStyleSelect').addEventListener('change', () => {
    const session = aiEnsureSession(true);
    session.style = $('aiStyleSelect').value;
    state.aiSettings.style = session.style;
    aiTouchSession(session);
    aiSaveSessions();
    renderAiMessages();
  });
  $('aiRetryBtn').addEventListener('click', aiRetryLast);
  $('aiExportBtn').addEventListener('click', aiExportSession);
  $('aiSettingsBtn').addEventListener('click', openAiSettings);
  $('aiComposer').addEventListener('submit', (event) => {
    event.preventDefault();
    aiGenerate(aiEnsureSession(true), false).catch(() => {});
  });
  $('aiInput').addEventListener('input', autoResizeAiInput);
  $('aiInput').addEventListener('keydown', (event) => {
    if (event.key !== 'Enter') return;
    const wantsSend = state.settings.enterToSend
      ? !event.shiftKey
      : (event.ctrlKey || event.metaKey);
    if (wantsSend) {
      event.preventDefault();
      aiGenerate(aiEnsureSession(true), false).catch(() => {});
    }
  });
  $('aiStopBtn').addEventListener('click', aiStopGeneration);
  $('aiSettingsClose').addEventListener('click', closeAiSettings);
  $('aiSettingsOverlay').addEventListener('click', (event) => {
    if (event.target === $('aiSettingsOverlay')) closeAiSettings();
  });
  $('aiProviderSelect').addEventListener('change', () => {
    const provider = aiProviderByCode($('aiProviderSelect').value);
    $('aiBaseUrlInput').value = provider.baseUrl;
    $('aiModelInput').value = provider.defaultModel;
    $('aiSettingsStatus').textContent = '';
  });
  $('aiKeyToggle').addEventListener('click', () => {
    const input = $('aiApiKeyInput');
    const shown = input.type === 'text';
    input.type = shown ? 'password' : 'text';
    $('aiKeyToggle').textContent = shown ? 'Показать' : 'Скрыть';
  });
  $('aiLoadModelsBtn').addEventListener('click', () => { loadAiModels().catch(() => {}); });
  $('aiSettingsSave').addEventListener('click', saveAiSettings);
  $('aiSettingsClearKey').addEventListener('click', clearAiApiKey);
  $('viewOnceBtn').addEventListener('click', toggleViewOnce);
  $('videoCircleBtn').addEventListener('click', () => { openCircleRecorder().catch(() => {}); });
  $('circleCancelBtn').addEventListener('click', () => cancelCircleRecording(false));
  $('circleSendBtn').addEventListener('click', () => finishCircleRecording(true));
  $('scheduleMsgBtn').addEventListener('click', openScheduleMessageOverlay);
  $('scheduledPrivateOpen').addEventListener('click', openScheduleMessageOverlay);
  $('scheduleMessageClose').addEventListener('click', closeScheduleMessageOverlay);
  $('scheduleMessageOverlay').addEventListener('click', (event) => {
    if (event.target === $('scheduleMessageOverlay')) closeScheduleMessageOverlay();
  });
  $('scheduleMessageSubmit').addEventListener('click', () => { submitScheduledPrivateMessage().catch(() => {}); });
  $('globalSearchBtn').addEventListener('click', openGlobalSearch);
  $('globalSearchClose').addEventListener('click', closeGlobalSearch);
  $('globalSearchOverlay').addEventListener('click', (event) => {
    if (event.target === $('globalSearchOverlay')) closeGlobalSearch();
  });
  $('globalSearchInput').addEventListener('input', () => {
    clearTimeout(state.globalSearchTimer);
    const value = $('globalSearchInput').value;
    state.globalSearchTimer = setTimeout(() => renderGlobalSearchResults(value), 100);
  });
  $('globalSearchInput').addEventListener('keydown', (event) => {
    if (event.key === 'Enter') {
      const first = $('globalSearchResults').querySelector('.gs-item');
      if (first) {
        event.preventDefault();
        first.click();
      }
    }
  });
  $('multiSelectBtn').addEventListener('click', () => {
    if (state.selectionMode) cancelSelectionMode();
    else startSelectionMode();
  });
  $('multiSelectAll').addEventListener('click', toggleSelectionAll);
  $('multiSelectCopy').addEventListener('click', () => { copySelectedMessages().catch(() => {}); });
  $('multiSelectDelete').addEventListener('click', () => { deleteSelectedMessages().catch(() => {}); });
  $('multiSelectCancel').addEventListener('click', cancelSelectionMode);
  $('chatSearchBtn').addEventListener('click', () => {
    if ($('chatSearchBar').hidden) openChatSearch();
    else closeChatSearch();
  });
  $('chatSearchInput').addEventListener('input', () => {
    state.searchQuery = $('chatSearchInput').value;
    state.searchIndex = 0;
    renderMessages();
  });
  $('chatSearchInput').addEventListener('keydown', (event) => {
    if (event.key === 'Enter') {
      event.preventDefault();
      navigateSearch(event.shiftKey ? -1 : 1);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      closeChatSearch();
    }
  });
  $('chatSearchPrev').addEventListener('click', () => navigateSearch(-1));
  $('chatSearchNext').addEventListener('click', () => navigateSearch(1));
  $('chatSearchClose').addEventListener('click', () => closeChatSearch());
  document.addEventListener('keydown', (event) => {
    const mod = event.ctrlKey || event.metaKey;
    if (mod && !event.altKey && event.key.toLowerCase() === 'k') {
      event.preventDefault();
      openGlobalSearch();
      return;
    }
    if (mod && !event.altKey && event.key === ',') {
      event.preventDefault();
      openSettings(state.settingsTab || 'profile');
      return;
    }
    if (mod && !event.altKey && !event.shiftKey && event.key.toLowerCase() === 'f' &&
        state.activeKey && !state.activeSpaceId) {
      event.preventDefault();
      openChatSearch();
      return;
    }
    if (mod && event.shiftKey && event.key.toLowerCase() === 'm' && state.activeKey && !state.activeSpaceId) {
      const conv = state.conversations.get(state.activeKey);
      if (conv) {
        event.preventDefault();
        setConversationFlag(conv, 'muted', !conv.muted);
      }
      return;
    }
    if (event.altKey && (event.key === 'ArrowUp' || event.key === 'ArrowDown')) {
      event.preventDefault();
      switchAdjacentConversation(event.key === 'ArrowDown' ? 1 : -1);
      return;
    }
    if (event.key === 'Escape') {
      if (document.querySelector('.pin-dialog-overlay')) {
        if (state.pinResolver) state.pinResolver();
        return;
      }
      if (document.querySelector('.contact-editor-overlay')) {
        document.querySelectorAll('.contact-editor-overlay').forEach((node) => node.remove());
        return;
      }
      if (document.querySelector('.action-sheet-overlay')) {
        const cancel = document.querySelector('.action-sheet-overlay .action-sheet-cancel');
        if (cancel) cancel.click();
        return;
      }
      if (document.querySelector('.text-dialog-overlay')) {
        const cancel = document.querySelector('.text-dialog-overlay .text-dialog-cancel');
        if (cancel) cancel.click();
        return;
      }
      if (!$('aboutSupportOverlay').hidden) { closeAboutSupport(); return; }
      if (!$('callLinkOverlay').hidden) { callCloseLinkDialog(); return; }
      if ($('callChatPanel') && !$('callChatPanel').hidden) { callToggleCallChat(false); return; }
      if ($('callReactionPicker') && !$('callReactionPicker').hidden) { callToggleReactionPicker(false); return; }
      if (!$('callLogOverlay').hidden) { closeCallLog(); return; }
      if (!$('callIncomingOverlay').hidden) { callEnd('declined', 'decline'); return; }
      if (!$('aiSettingsOverlay').hidden) { closeAiSettings(); return; }
      if (!$('aiOverlay').hidden) { closeAiChat(); return; }
      if (document.querySelector('.view-once-overlay')) return;
      if (document.querySelector('.avatar-history-overlay')) {
        document.querySelectorAll('.avatar-history-overlay').forEach((node) => node.remove());
        return;
      }
      if (!$('scheduleMessageOverlay').hidden) { closeScheduleMessageOverlay(); return; }
      if (!$('circleRecorderOverlay').hidden) { cancelCircleRecording(false); return; }
      if (!$('storyExcludeOverlay').hidden) { closeStoryExcludeOverlay(); return; }
      if (!$('spaceCommentsOverlay').hidden) { closeSpaceComments(); return; }
      if (state.spaceMention.open) { closeSpaceMentionMenu(); return; }
      if (document.querySelector('.dossier-lightbox')) {
        document.querySelectorAll('.dossier-lightbox').forEach((node) => node.remove());
        return;
      }
      if (state.dossier.open) { closeDossierPanel(); return; }
      if (!$('qrOverlay').hidden) { closeQrOverlay(); return; }
      if (!$('spaceManageOverlay').hidden) { closeSpaceManage(); return; }
      if (!$('spaceScheduleOverlay').hidden) { closeSpaceScheduleOverlay(); return; }
      if (!$('globalSearchOverlay').hidden) { closeGlobalSearch(); return; }
      if (state.selectionMode) { cancelSelectionMode(); return; }
      if (document.querySelector('.conv-menu')) { closeConversationMenu(); return; }
      if (!$('pollOverlay').hidden) { closePollCreate(); return; }
      if (state.emojiPanelOpen) { closeEmojiPanel(); return; }
      if (!$('storyViewer').hidden) { closeStoryViewer(); return; }
      if (!$('storyCompose').hidden) { closeStoryCompose(); return; }
      if (!$('folderOverlay').hidden) { closeFolderManager(); return; }
      if (!$('spaceCreateOverlay').hidden) { closeSpaceCreate(); return; }
      if (!$('forwardOverlay').hidden) { closeForwardPicker(); return; }
      if (!$('settingsOverlay').hidden) { closeSettings(); return; }
    } else if (!$('storyViewer').hidden && state.storyViewer) {
      const tag = (event.target && event.target.tagName) || '';
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
      if (event.key === 'ArrowLeft') { event.preventDefault(); prevStory(); }
      else if (event.key === 'ArrowRight') { event.preventDefault(); nextStory(); }
    }
  });
  document.addEventListener('click', () => {
    closeConversationMenu();
    document.querySelectorAll('.reaction-picker').forEach((node) => node.remove());
    if (state.spaceMention.open) closeSpaceMentionMenu();
  });
  document.addEventListener('pointerdown', () => {
    if (state.audioCtx && state.audioCtx.state === 'suspended') state.audioCtx.resume().catch(() => {});
  });
  for (const eventName of ['pointerdown', 'keydown', 'input', 'wheel', 'touchstart']) {
    document.addEventListener(eventName, markUserActivity, { passive: true, capture: true });
  }
  window.addEventListener('blur', applyPrivacyBlur);
  window.addEventListener('focus', applyPrivacyBlur);
  document.addEventListener('visibilitychange', applyPrivacyBlur);
  $('composer').addEventListener('submit', (event) => {
    event.preventDefault();
    sendActiveMessage();
  });
  $('attachBtn').addEventListener('click', () => {
    if ((!state.activeKey && !state.activeSpaceId) || state.busy) return;
    $('fileInput').click();
  });
  $('voiceBtn').addEventListener('click', () => {
    if ((!state.activeKey && !state.activeSpaceId) || state.busy || state.recorder) return;
    startVoiceRecording();
  });
  $('recordCancel').addEventListener('click', cancelVoiceRecording);
  $('recordSend').addEventListener('click', () => finishVoiceRecording(true));
  $('replyCancel').addEventListener('click', cancelReply);
  $('editCancel').addEventListener('click', () => cancelEdit(true));
  $('fileInput').addEventListener('change', async (event) => {
    const input = event.target;
    const files = input.files ? Array.from(input.files) : [];
    input.value = '';
    if (files.length === 1) await sendFile(files[0]);
    else if (files.length > 1) await sendFiles(files);
  });
  const chatViewEl = $('chatView');
  chatViewEl.addEventListener('dragover', (event) => {
    if (event.dataTransfer && Array.from(event.dataTransfer.types || []).includes('Files')) {
      event.preventDefault();
      event.dataTransfer.dropEffect = 'copy';
      chatViewEl.classList.add('drag-over');
    }
  });
  chatViewEl.addEventListener('dragleave', (event) => {
    if (event.target === chatViewEl) chatViewEl.classList.remove('drag-over');
  });
  chatViewEl.addEventListener('drop', (event) => {
    event.preventDefault();
    chatViewEl.classList.remove('drag-over');
    const files = event.dataTransfer && event.dataTransfer.files;
    if (files && files.length) sendFiles(files).catch(() => {});
  });
  $('messageInput').addEventListener('paste', (event) => {
    const files = event.clipboardData && event.clipboardData.files;
    if (files && files.length) {
      event.preventDefault();
      sendFiles(files).catch(() => {});
    }
  });
  $('messageInput').addEventListener('input', () => {
    autoResizeInput();
    if (state.activeSpaceId) updateSpaceMentionSuggestions();
    const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
    if (conv) {
      if (!state.editing) {
        const value = $('messageInput').value;
        if (value.trim()) state.drafts[conv.key] = value.slice(0, 4096);
        else delete state.drafts[conv.key];
        saveCacheSoon();
        const item = $('conversationList').querySelector('.conv-item.active .conv-preview');
        if (item) {
          if (state.settings.draftsInList !== false && value.trim()) {
            item.textContent = 'Черновик: ' + value.replace(/\s+/g, ' ');
            item.classList.add('draft-preview');
          } else {
            let last = null;
            for (let i = conv.messages.length - 1; i >= 0; i -= 1) {
              if (conv.messages[i].kind !== 'pollvote') { last = conv.messages[i]; break; }
            }
            item.textContent = last ? conversationPreviewText(last) : 'Нет сообщений';
            item.classList.remove('draft-preview');
          }
        }
      }
      if (state.settings.sendTyping !== false && state.hub && state.hub.state === signalR.HubConnectionState.Connected) {
        const now = Date.now();
        if (!state.typingTimer || now - state.typingTimer > 3000) {
          state.typingTimer = now;
          state.hub.invoke('Typing', conv.profile.id, 'typing').catch(() => {});
        }
      }
    }
  });
  $('messageInput').addEventListener('keydown', (event) => {
    if (state.activeSpaceId && handleSpaceMentionKeydown(event)) return;
    if (event.key !== 'Enter') return;
    const wantsSend = state.settings.enterToSend
      ? !event.shiftKey
      : (event.ctrlKey || event.metaKey);
    if (wantsSend) {
      event.preventDefault();
      sendActiveMessage();
    }
  });
  $('backBtn').addEventListener('click', closeConversationOnMobile);
  $('modalBackdrop').addEventListener('click', (event) => {
    if (event.target === $('modalBackdrop') && event.isTrusted) {
      // Модальное окно резервного кода нельзя закрыть случайно.
    }
  });
}

async function registerServiceWorker() {
  if (!('serviceWorker' in navigator)) return;
  if (location.protocol !== 'https:' && location.hostname !== 'localhost' && location.hostname !== '127.0.0.1') return;
  try {
    await navigator.serviceWorker.register('/app/sw.js', { scope: '/app/', updateViaCache: 'none' });
  } catch {
    // PWA-офлайн не критичен для работы мессенджера.
  }
}

async function init() {
  applySettings();
  captureInviteFromUrl();
  try {
    const savedFilter = localStorage.getItem('scweb.folder.filter');
    if (savedFilter) state.folderFilter = savedFilter;
  } catch { /* ignore */ }
  try {
    window.matchMedia('(prefers-color-scheme: light)').addEventListener('change', () => {
      if (state.settings.theme === 'system') {
        applySettings();
        syncAuthThemeToggle();
      }
    });
  } catch { /* ignore */ }
  bindUi();
  if ($('loginServer')) $('loginServer').value = location.origin;
  restoreRememberedUsername(false);
  syncAuthThemeToggle();
  initDetachedPlayerBridge();
  initMiniPlayer();
  initVideoPlayer();
  if (!window.crypto || !window.crypto.subtle) {
    showAuthError('Для работы нужен HTTPS (или localhost): браузер не предоставляет WebCrypto.');
    $('loginSubmit').disabled = true;
    $('registerSubmit').disabled = true;
    return;
  }
  registerServiceWorker();
  setAuthBusy(false);
}

init();
