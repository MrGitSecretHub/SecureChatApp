import * as SC from './crypto.js';

const $ = (id) => document.getElementById(id);
const SERVER_ORIGIN = window.location.origin;
const APP_VERSION = 'web-3.20.66';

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

  connection.on('SyncAvailable', () => scheduleHistorySync(900));
  connection.on('MessagesRead', (ids) => updateMessageStatus(ids, 'прочитано'));
  connection.on('MessagesDelivered', (ids) => updateMessageStatus(ids, 'доставлено'));

  connection.onreconnecting(() => setConnectionBadge('Переподключение…', 'reconnecting'));
  connection.onreconnected(async () => {
    setConnectionBadge('Онлайн', 'online');
    try { await loadContacts(); renderConversations(); } catch { /* ignore */ }
    scheduleHistorySync(300);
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
    if (!username || keyOf(username) === keyOf(state.user.username) || username === 'Избранное') continue;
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
      if (!raw || !raw.id || raw.isDraft || existingIds.has(raw.id)) continue;
      const sentAt = Number(raw.sentAtUnixMs) || 0;
      if (!sentAt) continue;
      const outgoing = !!raw.isMine;
      const message = {
        id: raw.id,
        text: formatStoredMessageText(raw),
        kind: raw.kind || 'text',
        sentAt,
        outgoing,
        status: outgoing ? archiveStatusCode(raw) : '',
      };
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
  if (conv.messages.some((m) => m.id === envelope.id)) {
    ackMessages([envelope.id]);
    return;
  }

  const sentAt = Number(envelope.sentAtUnixMs) || Number(payload.sentAtUnixMs) || Date.now();
  const msg = {
    id: envelope.id,
    text: formatPayloadText(payload),
    kind: payload.kind || 'text',
    sentAt,
    outgoing: false,
  };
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
    const text = document.createElement('div');
    text.className = 'msg-text';
    text.textContent = msg.text;
    const time = document.createElement('div');
    time.className = 'msg-time';
    time.textContent = formatMsgTime(msg.sentAt) + (msg.outgoing ? ' · ' + (msg.status || 'доставлено') : '');
    bubble.appendChild(text);
    bubble.appendChild(time);
    container.appendChild(bubble);
  }
  requestAnimationFrame(() => { container.scrollTop = container.scrollHeight; });
}

function openConversation(key) {
  const conv = state.conversations.get(key);
  if (!conv) return;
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
  if (!state.hub || state.hub.state !== signalR.HubConnectionState.Connected) {
    showToast('Нет подключения к серверу сообщений.', 'error');
    return;
  }
  state.busy = true;
  $('sendBtn').disabled = true;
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
    const envelope = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: profile.id, username: profile.username, encryptionPublicKey: profile.encryptionPublicKey },
      { id, sentAtUnixMs, text, payload: { text, kind: 'text', sentAtUnixMs } });
    const selfCopy = await SC.encryptMessage(
      state.identity,
      { id: state.user.id, username: state.user.username },
      { id: state.user.id, username: state.user.username, encryptionPublicKey: state.identity.encryptionPublicKey },
      {
        id,
        sentAtUnixMs,
        payload: {
          text,
          kind: 'text',
          sentAtUnixMs,
          syncPeerUsername: profile.username,
          syncPeerUserId: profile.id,
        },
      });
    const result = await state.hub.invoke('SendEnvelopeWithSync', envelope, selfCopy);
    if (!result || !result.accepted) {
      throw new Error((result && result.error) || 'Сервер отклонил сообщение.');
    }
    conv.messages.push({
      id,
      text,
      kind: 'text',
      sentAt: sentAtUnixMs,
      outgoing: true,
      status: 'доставлено',
    });
    conv.lastAt = Math.max(conv.lastAt || 0, sentAtUnixMs);
    input.value = '';
    autoResizeInput();
    saveCacheSoon();
    renderConversations();
    renderMessages();
  } catch (err) {
    showToast(err && err.message ? err.message : 'Не удалось отправить сообщение.', 'error');
  } finally {
    state.busy = false;
    $('sendBtn').disabled = false;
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
  state.syncingHistory = false;
  state.syncAgain = false;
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
    await navigator.serviceWorker.register('/app/sw.js', { scope: '/app/' });
  } catch {
    // PWA-офлайн не критичен для работы мессенджера.
  }
}

async function init() {
  bindUi();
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
