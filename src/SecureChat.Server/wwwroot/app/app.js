import * as SC from './crypto.js';

const $ = (id) => document.getElementById(id);
const SERVER_ORIGIN = window.location.origin;
const APP_VERSION = 'web-3.20.68';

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
  recorder: null,
  recordStream: null,
  recordChunks: [],
  recordStartedAt: 0,
  recordTimer: null,
  recordMime: '',
  recordSendAfterStop: false,
  busy: false,
};

function keyOf(username) {
  return String(username || '').trim().toLowerCase();
}

function displayName(profile) {
  if (!profile) return '';
  return (profile.nickname || '').trim() || profile.username || '';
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

function showAuthError(message) {
  const box = $('authError');
  box.textContent = message || '';
  box.hidden = !message;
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

function setAuthBusy(busy) {
  state.busy = busy;
  for (const id of ['loginSubmit', 'registerSubmit']) {
    const button = $(id);
    if (button) button.disabled = busy;
  }
}

function showRecoveryModal(code) {
  return new Promise((resolve) => {
    $('modalTitle').textContent = 'Сохраните резервный код';
    const body = $('modalBody');
    body.textContent = '';
    const note = document.createElement('p');
    note.textContent = 'Этот код показывается один раз. Без него нельзя восстановить доступ к аккаунту.';
    note.className = 'hint';
    const codeBox = document.createElement('div');
    codeBox.className = 'recovery-code';
    codeBox.textContent = code;
    const actions = document.createElement('div');
    actions.className = 'modal-actions';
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
      });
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
    if ((msg.caption || '') !== caption) { msg.caption = caption; changed = true; }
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
      })),
    });
  }
  return { v: 2, conversations };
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
  });
  connection.on('MessagesRead', (ids) => updateMessageStatus(ids, 'прочитано'));
  connection.on('MessagesDelivered', (ids) => updateMessageStatus(ids, 'доставлено'));

  connection.onreconnecting(() => setConnectionBadge('Переподключение…', 'reconnecting'));
  connection.onreconnected(async () => {
    setConnectionBadge('Онлайн', 'online');
    try { await loadContacts(); renderConversations(); } catch { /* ignore */ }
    scheduleHistorySync(300);
    scheduleSyncEvents(200);
  });
  connection.onclose(() => setConnectionBadge('Нет связи', 'offline'));

  try {
    await connection.start();
    setConnectionBadge('Онлайн', 'online');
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
  if (kind === 'text' || kind === 'sticker' || kind === 'poll' || kind === 'pollvote') {
    return String(payload.text || '');
  }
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
  if (kind === 'image') return '📷 Фото' + (caption ? '\n' + caption : '');
  if (kind === 'voice') return '🎤 Голосовое сообщение';
  if (kind === 'video' || kind === 'videocircle') return '🎬 Видео' + (caption ? '\n' + caption : '');
  if (kind === 'file') return '📎 ' + (fileName || 'Файл') + (caption ? '\n' + caption : '');
  if (kind === 'poll') return '📊 Опрос';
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

function mergeArchive(archive) {
  if (!archive || !Array.isArray(archive.conversations) || !state.user) return false;
  if (archive.username && keyOf(archive.username) !== keyOf(state.user.username)) return false;
  let changed = false;
  for (const item of archive.conversations) {
    if (!item || !item.username) continue;
    const username = String(item.username).trim();
    if (!username || keyOf(username) === keyOf(state.user.username)) continue;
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
    const existingIds = new Set(conv.messages.map((m) => m.id));
    const incoming = [];
    for (const raw of (item.messages || [])) {
      if (!raw || !raw.id || raw.isDraft) continue;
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
  try {
    const bytes = await api('/api/users/me/history/sync', { bytes: true });
    if (!bytes || bytes.length === 0 || bytes.length > 32 * 1024 * 1024) return;
    const payload = new TextDecoder().decode(bytes);
    const json = await SC.decryptSyncText(state.identity, state.user.username, payload);
    const archive = JSON.parse(json);
    mergeArchive(archive);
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
  const conv = ensureConversation(profile, true);
  const existing = conv.messages.find((item) => item.id === selfCopy.id);
  if (existing) {
    if (applyPayloadUpdate(existing, payload)) {
      saveCacheSoon();
      renderConversations();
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

  let payload;
  try {
    payload = await SC.decryptEnvelope(envelope, state.identity, profile.signingPublicKey);
  } catch {
    showToast('Не удалось проверить или расшифровать входящее сообщение.', 'error');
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
  };
  if (payload.replyToText) msg.replyToText = String(payload.replyToText);
  if (payload.replyToSender) msg.replyToSender = String(payload.replyToSender);
  conv.messages.push(msg);
  conv.lastAt = Math.max(conv.lastAt || 0, sentAt);
  if (state.activeKey === conv.key) {
    conv.unread = 0;
  } else {
    conv.unread = (conv.unread || 0) + 1;
  }
  if (state.hub && state.hub.state === signalR.HubConnectionState.Connected) {
    ackMessages([envelope.id]);
  }
  saveCacheSoon();
  renderConversations();
  if (state.activeKey === conv.key) renderMessages();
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
  $('selfName').textContent = `@${state.user.username}`;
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
  const letter = (name || '?').trim().slice(0, 1).toUpperCase() || '?';
  element.textContent = letter;
  element.style.background = avatarColor(profile && profile.username ? profile.username : (name || '?'));
  const url = profile ? avatarDataUrl(profile.avatarBase64) : null;
  if (url) {
    const img = document.createElement('img');
    img.alt = '';
    img.src = url;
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

function renderConversations() {
  const list = $('conversationList');
  const empty = $('sidebarEmpty');
  list.textContent = '';
  const items = Array.from(state.conversations.values())
    .filter((conv) => conv.messages.length > 0 || conv.unread > 0 || conv.key === state.activeKey)
    .sort((a, b) => (b.lastAt || 0) - (a.lastAt || 0) || a.profile.username.localeCompare(b.profile.username));
  empty.hidden = items.length > 0;
  for (const conv of items) {
    const item = document.createElement('button');
    item.type = 'button';
    item.className = 'conv-item' + (conv.key === state.activeKey ? ' active' : '');
    const name = displayName(conv.profile);
    item.appendChild(makeAvatar(name, conv.profile));
    const main = document.createElement('div');
    main.className = 'conv-main';
    const nameEl = document.createElement('div');
    nameEl.className = 'conv-name';
    nameEl.textContent = name;
    const preview = document.createElement('div');
    preview.className = 'conv-preview';
    const last = conv.messages.length ? conv.messages[conv.messages.length - 1] : null;
    preview.textContent = last ? (last.outgoing ? 'Вы: ' + last.text : last.text).replace(/\s+/g, ' ') : 'Нет сообщений';
    main.appendChild(nameEl);
    main.appendChild(preview);
    item.appendChild(main);
    const meta = document.createElement('div');
    meta.className = 'conv-meta';
    const time = document.createElement('span');
    time.className = 'conv-time';
    time.textContent = formatConvTime(conv.lastAt);
    meta.appendChild(time);
    if (conv.unread > 0) {
      const unread = document.createElement('span');
      unread.className = 'unread';
      unread.textContent = String(Math.min(conv.unread, 99));
      meta.appendChild(unread);
    }
    item.appendChild(meta);
    item.addEventListener('click', () => openConversation(conv.key));
    list.appendChild(item);
  }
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

async function uploadMediaChunks(mediaId, recipientId, ciphertext, hash, onProgress) {
  const chunkSize = 1024 * 1024;
  const totalChunks = Math.ceil(ciphertext.length / chunkSize);
  const init = await api(`/api/media/${mediaId}/upload-init`, {
    method: 'POST',
    body: { size: ciphertext.length, totalChunks, hash, recipientId },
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

async function downloadMediaAndDecrypt(media) {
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
    anchor.href = url;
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
  const isVideo = contentType.startsWith('video/') || kind === 'videocircle';

  if (isImage && (url || mediaThumbUrl(media))) {
    const img = document.createElement('img');
    img.className = 'media-thumb';
    img.alt = media.fileName || 'Фото';
    img.loading = 'lazy';
    img.src = url || mediaThumbUrl(media);
    if (url) {
      const link = document.createElement('a');
      link.href = url;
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
  state.autoLoadTimer = setTimeout(() => {
    const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
    if (!conv) return;
    if (state.mediaLoading.size >= 2) {
      scheduleAutoLoadImages();
      return;
    }
    for (const msg of conv.messages) {
      const media = msg.media;
      if (!media || !media.id) continue;
      const isImage = msg.kind === 'image' || String(media.contentType || '').startsWith('image/');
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
  let preview = msg.text || '';
  if (msg.media) preview = msg.caption || msg.media.fileName || preview || 'Вложение';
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
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  if (!window.confirm('Удалить сообщение для всех участников чата?')) return;
  try {
    const ok = await state.hub.invoke('DeletePrivateMessage', msg.id);
    if (!ok) throw new Error('Сервер не разрешил удалить сообщение.');
    const index = conv.messages.findIndex((item) => item.id === msg.id);
    if (index >= 0) conv.messages.splice(index, 1);
    conv.lastAt = conv.messages.reduce((max, item) => Math.max(max, item.sentAt || 0), 0);
    if (state.replyTo && state.replyTo.messageId === msg.id) cancelReply();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    showToast('Сообщение удалено', 'ok', 1600);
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
  if (msg.replyToText) {
    payload.replyToMessageId = msg.replyToMessageId || '';
    payload.replyToText = msg.replyToText;
    payload.replyToSender = msg.replyToSender || '';
  }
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
  if (!conv || !msg || !msg.outgoing || msg.kind !== 'text' || msg.media) return;
  cancelReply();
  const original = msg.rawText || msg.text || '';
  state.editing = { messageId: msg.id, conversationKey: conv.key, original };
  $('editPreview').textContent = original.slice(0, 240);
  $('editBar').hidden = false;
  $('messageInput').value = original;
  autoResizeInput();
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ }
}

function cancelEdit(clearInput = true) {
  state.editing = null;
  $('editBar').hidden = true;
  $('editPreview').textContent = '';
  $('attachBtn').disabled = false;
  $('voiceBtn').disabled = false;
  if (clearInput) {
    $('messageInput').value = '';
    autoResizeInput();
  }
}

async function submitEdit(conv, newText) {
  const editing = state.editing;
  const message = editing ? conv.messages.find((item) => item.id === editing.messageId) : null;
  if (!editing || !message) { cancelEdit(true); return; }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  const oldText = message.text;
  const oldRaw = message.rawText;
  const oldEdited = message.edited;
  const oldAt = message.sentAt;
  try {
    message.text = newText;
    message.rawText = newText;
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
    showToast('Сообщение изменено', 'ok', 1600);
  } catch (err) {
    message.text = oldText;
    message.rawText = oldRaw;
    message.edited = oldEdited;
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
  if (msg.outgoing && msg.kind === 'text' && !msg.media) {
    addTool('✎', 'Редактировать', () => startEdit(conv, msg));
  }
  if (!msg.media && msg.text) addTool('⧉', 'Копировать', () => copyMessageText(msg));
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
  if (!conv || state.busy || state.recorder) return;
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
  element.src = url;
  $('miniPlayer').hidden = false;
  element.load();
  $('miniSeek').value = '0';
  updateMiniUi();
  renderMessages();
  try { await element.play(); } catch { /* автозапуск может требовать повторного клика */ }
  updateMiniUi();
}

async function openVideoPlayer(conv, msg) {
  const media = msg && msg.media;
  if (!media || !media.id) return;
  let url = state.mediaUrls.get(media.id);
  if (!url) url = await ensureMediaLoaded(msg);
  if (!url) return;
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
  video.src = url;
  $('videoOverlay').hidden = false;
  video.load();
  updateVideoUi();
  renderMessages();
  try { await video.play(); } catch { /* ignore */ }
  updateVideoUi();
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

async function sendFile(file, options = {}) {
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv) return;
  if (state.busy) {
    showToast('Дождитесь завершения текущей отправки.', 'error');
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
  const maxBytes = 150 * 1024 * 1024;
  if (file.size > maxBytes) {
    showToast('Максимальный размер файла — 150 МБ (как в приложениях для ПК и Android).', 'error', 5500);
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
  $('attachBtn').disabled = true;
  $('voiceBtn').disabled = true;
  const isVoice = options.kind === 'voice';
  const caption = isVoice ? '' : $('messageInput').value.trim().slice(0, 1024);
  const contentType = file.type || 'application/octet-stream';
  const fileName = String(file.name || (contentType.startsWith('image/') ? 'image' : isVoice ? 'voice.webm' : 'file')).slice(0, 200);
  const replySnapshot = state.replyTo ? {
    replyToText: state.replyTo.text,
    replyToSender: state.replyTo.sender,
  } : null;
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
    const thumb = isImage ? await makeImageThumbnail(file) : {};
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
      replyPayloadFields());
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
      media: mapPayloadMedia(mediaPayload),
    };
    if (replySnapshot) {
      localMessage.replyToText = replySnapshot.replyToText;
      localMessage.replyToSender = replySnapshot.replyToSender;
    }
    conv.messages.push(localMessage);
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    $('messageInput').value = '';
    autoResizeInput();
    cancelReply();
    saveCacheSoon();
    renderConversations();
    renderMessages();
    showToast(isVoice ? 'Голосовое отправлено' : 'Вложение отправлено', 'ok', 1800);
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

function renderMessages() {
  const container = $('messages');
  container.textContent = '';
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv) return;
  if (conv.messages.length === 0) {
    const empty = document.createElement('div');
    empty.className = 'messages-empty';
    empty.textContent = 'Сообщений пока нет. Напишите первым — сообщение будет зашифровано в браузере.';
    container.appendChild(empty);
    return;
  }
  let currentDay = null;
  for (const msg of conv.messages) {
    const day = formatDay(msg.sentAt);
    if (day !== currentDay) {
      currentDay = day;
      const sep = document.createElement('div');
      sep.className = 'day-sep';
      sep.textContent = day;
      container.appendChild(sep);
    }
    const bubble = document.createElement('div');
    bubble.className = 'msg ' + (msg.outgoing ? 'out' : 'in');
    if (msg.replyToText) {
      const quote = document.createElement('div');
      quote.className = 'msg-reply';
      const who = msg.replyToSender ? msg.replyToSender + ': ' : '';
      quote.textContent = who + msg.replyToText;
      bubble.appendChild(quote);
    }
    if (msg.media && msg.media.id) {
      renderMediaInto(bubble, msg, conv);
    } else {
      const text = document.createElement('div');
      text.className = 'msg-text';
      text.textContent = msg.text;
      bubble.appendChild(text);
    }
    if (msg.caption) {
      const caption = document.createElement('div');
      caption.className = 'msg-caption';
      caption.textContent = msg.caption;
      bubble.appendChild(caption);
    }
    renderReactionsInto(bubble, conv, msg);
    const foot = document.createElement('div');
    foot.className = 'msg-foot';
    const time = document.createElement('div');
    time.className = 'msg-time';
    time.textContent = formatMsgTime(msg.sentAt) +
      (msg.edited ? ' · изм.' : '') +
      (msg.outgoing ? ' · ' + (msg.status || 'доставлено') : '');
    foot.appendChild(time);
    foot.appendChild(renderMessageTools(conv, msg, bubble));
    bubble.appendChild(foot);
    container.appendChild(bubble);
  }
  requestAnimationFrame(() => { container.scrollTop = container.scrollHeight; });
  scheduleAutoLoadImages();
}

function openConversation(key) {
  const conv = state.conversations.get(key);
  if (!conv) return;
  if (state.recorder) cancelVoiceRecording();
  cancelReply();
  cancelEdit(true);
  state.activeKey = key;
  conv.unread = 0;
  $('emptyState').hidden = true;
  $('chatView').hidden = false;
  $('typingIndicator').hidden = true;
  fillAvatar($('chatAvatar'), displayName(conv.profile), conv.profile);
  $('chatName').textContent = displayName(conv.profile);
  const publicTag = conv.profile.tag ? '@' + conv.profile.tag : '@' + conv.profile.username;
  $('chatSub').textContent = `${publicTag} · ключ ${conv.profile.fingerprint || '—'}`;
  $('messageInput').value = '';
  $('messageInput').disabled = false;
  $('sendBtn').disabled = false;
  autoResizeInput();
  document.body.classList.add('chat-open');
  renderConversations();
  renderMessages();
  saveCacheSoon();
  const readIds = conv.messages.filter((m) => !m.outgoing).map((m) => m.id);
  if (readIds.length) {
    if (state.hub && state.hub.state === signalR.HubConnectionState.Connected) {
      state.hub.invoke('ReadMessages', readIds).catch(() => {});
    }
  }
  setTimeout(() => { try { $('messageInput').focus({ preventScroll: true }); } catch { /* ignore */ } }, 50);
}

function closeConversationOnMobile() {
  state.activeKey = null;
  document.body.classList.remove('chat-open');
  $('chatView').hidden = true;
  $('emptyState').hidden = false;
  renderConversations();
}

function autoResizeInput() {
  const input = $('messageInput');
  input.style.height = '0px';
  input.style.height = Math.min(Math.max(input.scrollHeight, 42), 132) + 'px';
}

async function sendActiveMessage() {
  const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
  if (!conv || state.busy) return;
  const input = $('messageInput');
  const text = input.value.trim();
  if (!text) return;
  if (state.editing) {
    await submitEdit(conv, text);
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
    const replyFields = replyPayloadFields();
    const replySnapshot = state.replyTo ? {
      replyToText: state.replyTo.text,
      replyToSender: state.replyTo.sender,
    } : null;
    const messagePayload = Object.assign({ text, kind: 'text', sentAtUnixMs }, replyFields);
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
    if (replySnapshot) {
      localMessage.replyToText = replySnapshot.replyToText;
      localMessage.replyToSender = replySnapshot.replyToSender;
    }
    conv.messages.push(localMessage);
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    input.value = '';
    autoResizeInput();
    cancelReply();
    saveCacheSoon();
    renderConversations();
    renderMessages();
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
  closeMiniPlayer();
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
  document.body.classList.remove('chat-open');
  $('conversationList').textContent = '';
  $('messages').textContent = '';
  $('chatView').hidden = true;
  $('emptyState').hidden = false;
  $('appView').hidden = true;
  $('authView').hidden = false;
  $('loginPassword').value = '';
  $('regPassword').value = '';
  $('regPassword2').value = '';
}

async function startSession(auth, identity, password) {
  state.token = auth.token;
  state.user = auth.user;
  state.identity = identity;
  state.password = password;

  await initCache(password);
  try {
    await loadContacts();
  } catch { /* ignore; чаты можно добавить вручную */ }

  $('authView').hidden = true;
  $('appView').hidden = false;
  showAuthError('');
  $('modalBackdrop').hidden = true;
  renderSelf();
  renderConversations();
  await syncHistoryFromServer();
  setConnectionBadge('Подключение…', 'reconnecting');
  try {
    await connectHub();
  } catch (err) {
    showToast(err.message || 'Нет связи с сервером сообщений.', 'error', 6000);
  }
  await syncEventsFromServer();
  clearInterval(state.syncPollTimer);
  state.syncPollTimer = setInterval(() => {
    if (state.token) syncEventsFromServer().catch(() => {});
  }, 20000);
  requestAnimationFrame(() => { $('messageInput').focus({ preventScroll: true }); });
}

async function handleLogin(event) {
  event.preventDefault();
  if (state.busy) return;
  showAuthError('');
  setAuthBusy(true);
  try {
    const username = $('loginUsername').value.trim();
    const password = $('loginPassword').value;
    if (!username || !password) throw new Error('Введите имя пользователя и пароль.');
    const authSecret = await SC.deriveAuthSecret(password, username);
    const auth = await api('/api/auth/login', {
      method: 'POST',
      auth: false,
      body: { username, authSecret, device: deviceInfo() },
    });
    const backupBytes = await api('/api/users/me/identity', { token: auth.token, bytes: true });
    if (!backupBytes || backupBytes.length === 0) {
      throw new Error('На сервере нет зашифрованной копии ключей. Войдите с устройства, где ключи уже есть, чтобы создать копию.');
    }
    const backupText = new TextDecoder().decode(backupBytes);
    const wrapper = await SC.decryptIdentityBackup(backupText, password);
    if (keyOf(wrapper.username) !== keyOf(auth.user.username)) {
      throw new Error('Резервная копия ключей относится к другому аккаунту.');
    }
    const identity = wrapper.identity;
    if (identity.signingPublicKey !== auth.user.signingPublicKey ||
        identity.encryptionPublicKey !== auth.user.encryptionPublicKey) {
      throw new Error('Ключи в резервной копии не совпадают с ключами аккаунта.');
    }
    await startSession(auth, identity, password);
  } catch (err) {
    showAuthError(err && err.message ? err.message : 'Не удалось войти.');
  } finally {
    setAuthBusy(false);
  }
}

async function handleRegister(event) {
  event.preventDefault();
  if (state.busy) return;
  showAuthError('');
  setAuthBusy(true);
  try {
    const username = $('regUsername').value.trim();
    const password = $('regPassword').value;
    const password2 = $('regPassword2').value;
    if (!/^[A-Za-z0-9_]{3,32}$/.test(username)) {
      throw new Error('Имя пользователя: 3–32 символа, латиница, цифры и «_».');
    }
    if (password.length < 8) throw new Error('Пароль должен быть не короче 8 символов.');
    if (password !== password2) throw new Error('Пароли не совпадают.');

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
      await showRecoveryModal(auth.recoveryCode);
    }
    await startSession(auth, identity, password);
  } catch (err) {
    showAuthError(err && err.message ? err.message : 'Не удалось зарегистрироваться.');
  } finally {
    setAuthBusy(false);
  }
}

async function handleLogout() {
  try { await saveCacheNow(); } catch { /* ignore */ }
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

function bindUi() {
  $('tabLogin').addEventListener('click', () => {
    $('tabLogin').classList.add('active');
    $('tabRegister').classList.remove('active');
    $('loginForm').hidden = false;
    $('registerForm').hidden = true;
    showAuthError('');
  });
  $('tabRegister').addEventListener('click', () => {
    $('tabRegister').classList.add('active');
    $('tabLogin').classList.remove('active');
    $('registerForm').hidden = false;
    $('loginForm').hidden = true;
    showAuthError('');
  });
  $('loginForm').addEventListener('submit', handleLogin);
  $('registerForm').addEventListener('submit', handleRegister);
  $('logoutBtn').addEventListener('click', handleLogout);
  $('newChatForm').addEventListener('submit', handleNewChat);
  $('composer').addEventListener('submit', (event) => {
    event.preventDefault();
    sendActiveMessage();
  });
  $('attachBtn').addEventListener('click', () => {
    if (!state.activeKey || state.busy) return;
    $('fileInput').click();
  });
  $('voiceBtn').addEventListener('click', () => {
    if (!state.activeKey || state.busy || state.recorder) return;
    startVoiceRecording();
  });
  $('recordCancel').addEventListener('click', cancelVoiceRecording);
  $('recordSend').addEventListener('click', () => finishVoiceRecording(true));
  $('replyCancel').addEventListener('click', cancelReply);
  $('editCancel').addEventListener('click', () => cancelEdit(true));
  $('fileInput').addEventListener('change', async (event) => {
    const input = event.target;
    const file = input.files && input.files[0];
    input.value = '';
    if (file) await sendFile(file);
  });
  $('messageInput').addEventListener('input', () => {
    autoResizeInput();
    const conv = state.activeKey ? state.conversations.get(state.activeKey) : null;
    if (conv && state.hub && state.hub.state === signalR.HubConnectionState.Connected) {
      const now = Date.now();
      if (!state.typingTimer || now - state.typingTimer > 3000) {
        state.typingTimer = now;
        state.hub.invoke('Typing', conv.profile.id, 'typing').catch(() => {});
      }
    }
  });
  $('messageInput').addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && !event.shiftKey) {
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
  bindUi();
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
