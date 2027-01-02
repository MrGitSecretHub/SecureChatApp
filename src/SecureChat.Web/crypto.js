// Криптография веб-клиента SecureChat (WebCrypto).
// Форматы полностью совместимы с SecureChat.Core:
//  - AuthSecret: PBKDF2-SHA256 210000 итераций, 32 байта
//  - MessageCrypto: ECDH P-256 + HKDF-SHA256 + AES-256-GCM + ECDSA P-256
//  - KeyBackupCrypto: SCKEY1: PBKDF2-SHA256 + AES-256-GCM
//  - Fingerprint: SHA-256(SPKI signing key), первые 16 байт, 8 групп по 4 hex

const encoder = new TextEncoder();
const decoder = new TextDecoder();

export function utf8(value) {
  return encoder.encode(value);
}

export function fromUtf8(bytes) {
  return decoder.decode(bytes);
}

export function b64(bytes) {
  const view = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  let binary = '';
  const chunk = 0x8000;
  for (let i = 0; i < view.length; i += chunk) {
    binary += String.fromCharCode(...view.subarray(i, i + chunk));
  }
  return btoa(binary);
}

export function unb64(text) {
  const binary = atob(String(text || '').trim());
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    out[i] = binary.charCodeAt(i);
  }
  return out;
}

export function concat(...parts) {
  let total = 0;
  for (const part of parts) total += part.length;
  const out = new Uint8Array(total);
  let offset = 0;
  for (const part of parts) {
    out.set(part, offset);
    offset += part.length;
  }
  return out;
}

export function randomBytes(length) {
  return crypto.getRandomValues(new Uint8Array(length));
}

export function newId() {
  if (typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID().replace(/-/g, '');
  }
  return Array.from(randomBytes(16), (b) => b.toString(16).padStart(2, '0')).join('');
}

export function newGuid() {
  if (typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID().replace(/-/g, '');
  }
  return Array.from(randomBytes(16), (b) => b.toString(16).padStart(2, '0')).join('');
}

export async function sha256Hex(bytes) {
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
  let out = '';
  for (let i = 0; i < digest.length; i++) out += digest[i].toString(16).padStart(2, '0');
  return out.toUpperCase();
}

export async function deriveAuthSecret(password, username) {
  const material = await crypto.subtle.importKey(
    'raw', utf8(password), 'PBKDF2', false, ['deriveBits']);
  const salt = utf8('SecureChat.Auth.v1|' + String(username || '').trim().toLowerCase());
  const bits = await crypto.subtle.deriveBits(
    { name: 'PBKDF2', salt, iterations: 210000, hash: 'SHA-256' },
    material,
    256);
  return b64(bits);
}

export async function fingerprintFromPublicKey(signingPublicKeyBase64) {
  const keyBytes = unb64(signingPublicKeyBase64);
  const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', keyBytes));
  const groups = [];
  for (let i = 0; i < 8; i++) {
    const a = hash[i * 2].toString(16).toUpperCase().padStart(2, '0');
    const b = hash[i * 2 + 1].toString(16).toUpperCase().padStart(2, '0');
    groups.push(a + b);
  }
  return groups.join(' ');
}

export async function generateIdentityKeys() {
  const ecdh = await crypto.subtle.generateKey(
    { name: 'ECDH', namedCurve: 'P-256' }, true, ['deriveBits']);
  const ecdsa = await crypto.subtle.generateKey(
    { name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']);
  return {
    encryptionPublicKey: b64(await crypto.subtle.exportKey('spki', ecdh.publicKey)),
    encryptionPrivateKey: b64(await crypto.subtle.exportKey('pkcs8', ecdh.privateKey)),
    signingPublicKey: b64(await crypto.subtle.exportKey('spki', ecdsa.publicKey)),
    signingPrivateKey: b64(await crypto.subtle.exportKey('pkcs8', ecdsa.privateKey)),
  };
}

async function importEcdhPrivate(pkcs8Base64) {
  return crypto.subtle.importKey(
    'pkcs8', unb64(pkcs8Base64),
    { name: 'ECDH', namedCurve: 'P-256' }, false, ['deriveBits']);
}

async function importEcdhPublic(spkiBase64) {
  return crypto.subtle.importKey(
    'spki', unb64(spkiBase64),
    { name: 'ECDH', namedCurve: 'P-256' }, false, []);
}

async function importEcdsaPrivate(pkcs8Base64) {
  return crypto.subtle.importKey(
    'pkcs8', unb64(pkcs8Base64),
    { name: 'ECDSA', namedCurve: 'P-256' }, false, ['sign']);
}

async function importEcdsaPublic(spkiBase64) {
  return crypto.subtle.importKey(
    'spki', unb64(spkiBase64),
    { name: 'ECDSA', namedCurve: 'P-256' }, false, ['verify']);
}

async function deriveMessageKey(sharedSecret, ephemeralPublicKeyBytes, recipientPublicKeyBytes, senderId, recipientId) {
  const salt = new Uint8Array(await crypto.subtle.digest(
    'SHA-256', concat(ephemeralPublicKeyBytes, recipientPublicKeyBytes)));
  const baseKey = await crypto.subtle.importKey('raw', sharedSecret, 'HKDF', false, ['deriveKey']);
  return crypto.subtle.deriveKey({
    name: 'HKDF',
    hash: 'SHA-256',
    salt,
    info: utf8(`SecureChat/v1/message|${senderId}|${recipientId}`),
  }, baseKey, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
}

function buildHeader(id, senderId, senderUsername, recipientId, recipientUsername, sentAtUnixMs, ephemeralPublicKeyBase64, expireAtUnixMs) {
  const parts = [
    id,
    senderId,
    senderUsername,
    recipientId,
    recipientUsername,
    String(sentAtUnixMs),
    ephemeralPublicKeyBase64,
  ];
  if (expireAtUnixMs !== null && expireAtUnixMs !== undefined) {
    parts.push(String(expireAtUnixMs));
  }
  return parts.join('\n');
}

function buildSignatureInput(header, nonce, ciphertext, tag) {
  return concat(utf8(header), new Uint8Array([0]), nonce, new Uint8Array([0]),
    ciphertext, new Uint8Array([0]), tag, new Uint8Array([0]));
}

export async function encryptMessage(identity, sender, recipient, options) {
  const id = options.id || newId();
  const sentAtUnixMs = options.sentAtUnixMs || Date.now();
  const expireAtUnixMs = options.expireAtUnixMs ?? null;
  const payload = Object.assign({}, options.payload || { text: options.text || '' });
  payload.sentAtUnixMs = sentAtUnixMs;
  if (!payload.text) payload.text = options.text || '';
  if (!payload.kind) payload.kind = 'text';

  const ephemeral = await crypto.subtle.generateKey(
    { name: 'ECDH', namedCurve: 'P-256' }, true, ['deriveBits']);
  const ephemeralPublicKeyBytes = new Uint8Array(
    await crypto.subtle.exportKey('spki', ephemeral.publicKey));
  const recipientPublicKey = await importEcdhPublic(recipient.encryptionPublicKey);
  const recipientPublicKeyBytes = unb64(recipient.encryptionPublicKey);
  const sharedSecret = new Uint8Array(await crypto.subtle.deriveBits(
    { name: 'ECDH', public: recipientPublicKey }, ephemeral.privateKey, 256));

  const aesKey = await deriveMessageKey(
    sharedSecret, ephemeralPublicKeyBytes, recipientPublicKeyBytes, sender.id, recipient.id);

  const ephemeralPublicKeyBase64 = b64(ephemeralPublicKeyBytes);
  const header = buildHeader(
    id, sender.id, sender.username, recipient.id, recipient.username,
    sentAtUnixMs, ephemeralPublicKeyBase64, expireAtUnixMs);
  const headerBytes = utf8(header);
  const nonce = randomBytes(12);
  const encrypted = new Uint8Array(await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv: nonce, additionalData: headerBytes, tagLength: 128 },
    aesKey,
    utf8(JSON.stringify(payload))));
  const ciphertext = encrypted.slice(0, encrypted.length - 16);
  const tag = encrypted.slice(encrypted.length - 16);

  const signingKey = await importEcdsaPrivate(identity.signingPrivateKey);
  const signature = new Uint8Array(await crypto.subtle.sign(
    { name: 'ECDSA', hash: 'SHA-256' },
    signingKey,
    buildSignatureInput(header, nonce, ciphertext, tag)));

  const envelope = {
    id,
    senderId: sender.id,
    senderUsername: sender.username,
    recipientId: recipient.id,
    recipientUsername: recipient.username,
    sentAtUnixMs,
    senderEphemeralPublicKey: ephemeralPublicKeyBase64,
    nonce: b64(nonce),
    ciphertext: b64(ciphertext),
    tag: b64(tag),
    signature: b64(signature),
  };
  if (expireAtUnixMs !== null && expireAtUnixMs !== undefined) {
    envelope.expireAtUnixMs = expireAtUnixMs;
  }
  return envelope;
}

export async function decryptEnvelope(envelope, identity, senderSigningPublicKeyBase64) {
  const expire = envelope.expireAtUnixMs === undefined ? null : envelope.expireAtUnixMs;
  const header = buildHeader(
    envelope.id,
    envelope.senderId,
    envelope.senderUsername,
    envelope.recipientId,
    envelope.recipientUsername,
    envelope.sentAtUnixMs,
    envelope.senderEphemeralPublicKey,
    expire);
  const headerBytes = utf8(header);
  const nonce = unb64(envelope.nonce);
  const ciphertext = unb64(envelope.ciphertext);
  const tag = unb64(envelope.tag);
  const signature = unb64(envelope.signature);
  if (nonce.length !== 12 || tag.length !== 16) {
    throw new Error('Некорректные параметры шифрования.');
  }

  const signingKey = await importEcdsaPublic(senderSigningPublicKeyBase64);
  const valid = await crypto.subtle.verify(
    { name: 'ECDSA', hash: 'SHA-256' },
    signingKey,
    signature,
    buildSignatureInput(header, nonce, ciphertext, tag));
  if (!valid) {
    throw new Error('Подпись сообщения недействительна.');
  }

  const ephemeralPublicKeyBytes = unb64(envelope.senderEphemeralPublicKey);
  const ephemeralPublicKey = await importEcdhPublic(envelope.senderEphemeralPublicKey);
  const recipientPrivateKey = await importEcdhPrivate(identity.encryptionPrivateKey);
  const sharedSecret = new Uint8Array(await crypto.subtle.deriveBits(
    { name: 'ECDH', public: ephemeralPublicKey }, recipientPrivateKey, 256));
  const aesKey = await deriveMessageKey(
    sharedSecret,
    ephemeralPublicKeyBytes,
    unb64(identity.encryptionPublicKey),
    envelope.senderId,
    envelope.recipientId);

  let plaintext;
  try {
    plaintext = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: nonce, additionalData: headerBytes, tagLength: 128 },
      aesKey,
      concat(ciphertext, tag));
  } catch {
    throw new Error('Не удалось расшифровать сообщение.');
  }
  return JSON.parse(fromUtf8(new Uint8Array(plaintext)));
}

async function deriveBackupKey(password, salt) {
  const material = await crypto.subtle.importKey(
    'raw', utf8(password), 'PBKDF2', false, ['deriveKey']);
  return crypto.subtle.deriveKey(
    { name: 'PBKDF2', salt, iterations: 210000, hash: 'SHA-256' },
    material,
    { name: 'AES-GCM', length: 256 },
    false,
    ['encrypt', 'decrypt']);
}

export async function encryptIdentityBackup(identity, username, password) {
  const wrapper = {
    username,
    createdAtUnixMs: Date.now(),
    identity,
  };
  const salt = randomBytes(16);
  const nonce = randomBytes(12);
  const key = await deriveBackupKey(password, salt);
  const encrypted = new Uint8Array(await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv: nonce, tagLength: 128 },
    key,
    utf8(JSON.stringify(wrapper))));
  const tag = encrypted.slice(encrypted.length - 16);
  const ciphertext = encrypted.slice(0, encrypted.length - 16);
  return 'SCKEY1:' + b64(concat(salt, nonce, tag, ciphertext));
}

export async function decryptIdentityBackup(payload, password) {
  if (typeof payload !== 'string' || !payload.startsWith('SCKEY1:')) {
    throw new Error('Неизвестный формат бэкапа ключей.');
  }
  const data = unb64(payload.slice('SCKEY1:'.length));
  if (data.length < 16 + 12 + 16) {
    throw new Error('Бэкап ключей повреждён.');
  }
  const salt = data.slice(0, 16);
  const nonce = data.slice(16, 28);
  const tag = data.slice(28, 44);
  const ciphertext = data.slice(44);
  const key = await deriveBackupKey(password, salt);
  let plaintext;
  try {
    plaintext = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: nonce, tagLength: 128 },
      key,
      concat(ciphertext, tag));
  } catch {
    throw new Error('Не удалось расшифровать ключи. Проверьте пароль аккаунта.');
  }
  const wrapper = JSON.parse(fromUtf8(new Uint8Array(plaintext)));
  if (!wrapper || !wrapper.identity ||
      !wrapper.identity.encryptionPublicKey ||
      !wrapper.identity.encryptionPrivateKey ||
      !wrapper.identity.signingPublicKey ||
      !wrapper.identity.signingPrivateKey) {
    throw new Error('Бэкап ключей неполный.');
  }
  return wrapper;
}

// Вложения: AES-256-GCM, AAD = "SecureChat/v1/media|<mediaId>".
export async function encryptMedia(bytes, mediaId) {
  const data = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  const key = randomBytes(32);
  const nonce = randomBytes(12);
  const aesKey = await crypto.subtle.importKey('raw', key, 'AES-GCM', false, ['encrypt', 'decrypt']);
  const encrypted = new Uint8Array(await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv: nonce, additionalData: utf8(`SecureChat/v1/media|${mediaId}`), tagLength: 128 },
    aesKey,
    data));
  return {
    ciphertext: encrypted.subarray(0, encrypted.length - 16),
    key: b64(key),
    nonce: b64(nonce),
    tag: b64(encrypted.slice(encrypted.length - 16)),
  };
}

export async function decryptMedia(ciphertext, mediaId, keyBase64, nonceBase64, tagBase64) {
  const data = ciphertext instanceof Uint8Array ? ciphertext : new Uint8Array(ciphertext);
  const key = unb64(keyBase64);
  const nonce = unb64(nonceBase64);
  const tag = unb64(tagBase64);
  if (key.length !== 32 || nonce.length !== 12 || tag.length !== 16) {
    throw new Error('Некорректные параметры шифрования вложения.');
  }
  const aesKey = await crypto.subtle.importKey('raw', key, 'AES-GCM', false, ['encrypt', 'decrypt']);
  try {
    const plaintext = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: nonce, additionalData: utf8(`SecureChat/v1/media|${mediaId}`), tagLength: 128 },
      aesKey,
      concat(data, tag));
    return new Uint8Array(plaintext);
  } catch {
    throw new Error('Не удалось расшифровать вложение.');
  }
}

// Ключ синхронизации устройств (совместим с SecureChat.Core.DeviceSyncCrypto).
async function deriveSyncKey(identity, username) {
  const ikm = utf8(identity.encryptionPrivateKey);
  const salt = new Uint8Array(await crypto.subtle.digest(
    'SHA-256', utf8('SecureChat/device-sync-salt/v1')));
  const info = utf8(`SecureChat/device-sync/v1|${String(username || '').trim().toLowerCase()}`);
  const baseKey = await crypto.subtle.importKey('raw', ikm, 'HKDF', false, ['deriveKey']);
  return {
    info,
    key: await crypto.subtle.deriveKey(
      { name: 'HKDF', hash: 'SHA-256', salt, info },
      baseKey,
      { name: 'AES-GCM', length: 256 },
      false,
      ['encrypt', 'decrypt']),
  };
}

export async function encryptSyncText(identity, username, plaintext) {
  const { info, key } = await deriveSyncKey(identity, username);
  const nonce = randomBytes(12);
  const encrypted = new Uint8Array(await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv: nonce, additionalData: info, tagLength: 128 },
    key,
    utf8(plaintext)));
  const tag = encrypted.slice(encrypted.length - 16);
  const ciphertext = encrypted.slice(0, encrypted.length - 16);
  return 'SCSYNC1:' + b64(concat(nonce, tag, ciphertext));
}

export async function decryptSyncText(identity, username, payload) {
  if (typeof payload !== 'string' || !payload.startsWith('SCSYNC1:')) {
    throw new Error('Неизвестный формат данных синхронизации.');
  }
  const data = unb64(payload.slice('SCSYNC1:'.length));
  if (data.length < 12 + 16) throw new Error('Данные синхронизации повреждены.');
  const nonce = data.slice(0, 12);
  const tag = data.slice(12, 28);
  const ciphertext = data.slice(28);
  const { info, key } = await deriveSyncKey(identity, username);
  let plaintext;
  try {
    plaintext = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: nonce, additionalData: info, tagLength: 128 },
      key,
      concat(ciphertext, tag));
  } catch {
    throw new Error('Не удалось расшифровать данные синхронизации.');
  }
  return fromUtf8(new Uint8Array(plaintext));
}

// Локальный кэш сообщений: шифруется ключом, производным от пароля.
export async function deriveCacheKey(password, saltBytes) {
  const material = await crypto.subtle.importKey(
    'raw', utf8(password), 'PBKDF2', false, ['deriveKey']);
  return crypto.subtle.deriveKey(
    { name: 'PBKDF2', salt: saltBytes, iterations: 210000, hash: 'SHA-256' },
    material,
    { name: 'AES-GCM', length: 256 },
    false,
    ['encrypt', 'decrypt']);
}

export async function encryptCacheObject(key, obj) {
  const nonce = randomBytes(12);
  const encrypted = new Uint8Array(await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv: nonce, tagLength: 128 },
    key,
    utf8(JSON.stringify(obj))));
  return b64(concat(nonce, encrypted));
}

export async function decryptCacheObject(key, payload) {
  const data = unb64(payload);
  if (data.length < 12 + 16) throw new Error('Кэш повреждён.');
  const nonce = data.slice(0, 12);
  const plaintext = await crypto.subtle.decrypt(
    { name: 'AES-GCM', iv: nonce, tagLength: 128 },
    key,
    data.slice(12));
  return JSON.parse(fromUtf8(new Uint8Array(plaintext)));
}

// ===== Пространства (совместимо с SecureChat.Core.SpaceCrypto) =====
function spaceInfo(spaceId, recipientId) {
  return utf8(`SecureChat/space-key/v1|${spaceId}|${recipientId}`);
}

async function deriveSpaceWrapKey(sharedSecret, ephemeralPublicBytes, recipientPublicBytes, spaceId, recipientId) {
  const salt = new Uint8Array(await crypto.subtle.digest(
    'SHA-256', concat(ephemeralPublicBytes, recipientPublicBytes)));
  const baseKey = await crypto.subtle.importKey('raw', sharedSecret, 'HKDF', false, ['deriveKey']);
  return crypto.subtle.deriveKey({
    name: 'HKDF',
    hash: 'SHA-256',
    salt,
    info: spaceInfo(spaceId, recipientId),
  }, baseKey, { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
}

export function createSpaceKey() {
  return randomBytes(32);
}

export async function encryptSpaceKeyEnvelope(spaceKeyBytes, spaceId, recipientUserId, recipientEncryptionPublicKey) {
  const keyBytes = spaceKeyBytes instanceof Uint8Array ? spaceKeyBytes : new Uint8Array(spaceKeyBytes);
  const ephemeral = await crypto.subtle.generateKey(
    { name: 'ECDH', namedCurve: 'P-256' }, true, ['deriveBits']);
  const ephemeralPublicBytes = new Uint8Array(await crypto.subtle.exportKey('spki', ephemeral.publicKey));
  const recipientPublicKey = await importEcdhPublic(recipientEncryptionPublicKey);
  const recipientPublicBytes = unb64(recipientEncryptionPublicKey);
  const sharedSecret = new Uint8Array(await crypto.subtle.deriveBits(
    { name: 'ECDH', public: recipientPublicKey }, ephemeral.privateKey, 256));
  const aesKey = await deriveSpaceWrapKey(
    sharedSecret, ephemeralPublicBytes, recipientPublicBytes, spaceId, recipientUserId);
  const nonce = randomBytes(12);
  const encrypted = new Uint8Array(await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv: nonce, additionalData: utf8(`${spaceId}|${recipientUserId}`), tagLength: 128 },
    aesKey, keyBytes));
  return {
    ephemeralPublicKey: b64(ephemeralPublicBytes),
    nonce: b64(nonce),
    tag: b64(encrypted.slice(encrypted.length - 16)),
    ciphertext: b64(encrypted.slice(0, encrypted.length - 16)),
  };
}

export async function decryptSpaceKeyEnvelope(envelope, spaceId, userId, identity) {
  const nonce = unb64(envelope.nonce);
  const tag = unb64(envelope.tag);
  const ciphertext = unb64(envelope.ciphertext);
  if (nonce.length !== 12 || tag.length !== 16) {
    throw new Error('Некорректный конверт ключа пространства.');
  }
  const ephemeralPublicBytes = unb64(envelope.ephemeralPublicKey);
  const ephemeralPublicKey = await importEcdhPublic(envelope.ephemeralPublicKey);
  const ownPrivateKey = await importEcdhPrivate(identity.encryptionPrivateKey);
  const ownPublicBytes = unb64(identity.encryptionPublicKey);
  const sharedSecret = new Uint8Array(await crypto.subtle.deriveBits(
    { name: 'ECDH', public: ephemeralPublicKey }, ownPrivateKey, 256));
  const aesKey = await deriveSpaceWrapKey(
    sharedSecret, ephemeralPublicBytes, ownPublicBytes, spaceId, userId);
  let plaintext;
  try {
    plaintext = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: nonce, additionalData: utf8(`${spaceId}|${userId}`), tagLength: 128 },
      aesKey, concat(ciphertext, tag));
  } catch {
    throw new Error('Не удалось расшифровать ключ пространства.');
  }
  const key = new Uint8Array(plaintext);
  if (key.length !== 32) throw new Error('Некорректная длина ключа пространства.');
  return key;
}

export async function encryptSpaceMessage(spaceKeyBytes, spaceId, messageId, senderId, plaintext, identity) {
  const key = await crypto.subtle.importKey(
    'raw', spaceKeyBytes, 'AES-GCM', false, ['encrypt', 'decrypt']);
  const nonce = randomBytes(12);
  const encrypted = new Uint8Array(await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv: nonce, additionalData: utf8(`${spaceId}|${messageId}|${senderId}`), tagLength: 128 },
    key, utf8(plaintext)));
  const ciphertext = encrypted.slice(0, encrypted.length - 16);
  const tag = encrypted.slice(encrypted.length - 16);
  const signingKey = await importEcdsaPrivate(identity.signingPrivateKey);
  const signatureData = concat(utf8(`${spaceId}|${messageId}|${senderId}|`), nonce, ciphertext, tag);
  const signature = new Uint8Array(await crypto.subtle.sign(
    { name: 'ECDSA', hash: 'SHA-256' }, signingKey, signatureData));
  return {
    messageId,
    nonce: b64(nonce),
    tag: b64(tag),
    ciphertext: b64(ciphertext),
    signature: b64(signature),
  };
}

export async function verifySpaceMessage(spaceId, messageId, senderId, cipher, senderSigningPublicKey) {
  try {
    const signingKey = await importEcdsaPublic(senderSigningPublicKey);
    const data = concat(
      utf8(`${spaceId}|${messageId}|${senderId}|`),
      unb64(cipher.nonce), unb64(cipher.ciphertext), unb64(cipher.tag));
    return await crypto.subtle.verify(
      { name: 'ECDSA', hash: 'SHA-256' }, signingKey, unb64(cipher.signature), data);
  } catch {
    return false;
  }
}

export async function decryptSpaceMessage(spaceKeyBytes, spaceId, messageId, senderId, cipher) {
  const key = await crypto.subtle.importKey(
    'raw', spaceKeyBytes, 'AES-GCM', false, ['encrypt', 'decrypt']);
  const nonce = unb64(cipher.nonce);
  const tag = unb64(cipher.tag);
  const ciphertext = unb64(cipher.ciphertext);
  if (nonce.length !== 12 || tag.length !== 16) {
    throw new Error('Некорректные параметры сообщения пространства.');
  }
  let plaintext;
  try {
    plaintext = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: nonce, additionalData: utf8(`${spaceId}|${messageId}|${senderId}`), tagLength: 128 },
      key, concat(ciphertext, tag));
  } catch {
    throw new Error('Не удалось расшифровать сообщение пространства.');
  }
  return fromUtf8(new Uint8Array(plaintext));
}


// ===== QR-???????? ?????? ?????????? (?????????? ? SecureChat.Core.DevicePairingCrypto) =====
export async function createPairingEphemeralKey() {
  const keyPair = await crypto.subtle.generateKey(
    { name: 'ECDH', namedCurve: 'P-256' }, true, ['deriveBits']);
  const publicKey = b64(new Uint8Array(await crypto.subtle.exportKey('spki', keyPair.publicKey)));
  return { keyPair, publicKey };
}

export async function sha256Base64(bytes) {
  const data = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  const digest = await crypto.subtle.digest('SHA-256', data);
  return b64(new Uint8Array(digest));
}

export function buildPairingQrText(serverUrl, pairingId, ephemeralPublicKey) {
  const payload = {
    Version: 1,
    ServerUrl: String(serverUrl || ''),
    PairingId: String(pairingId || ''),
    EphemeralPublicKey: String(ephemeralPublicKey || ''),
  };
  let binary = '';
  const bytes = encoder.encode(JSON.stringify(payload));
  for (let i = 0; i < bytes.length; i += 1) binary += String.fromCharCode(bytes[i]);
  const base64Url = btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/g, '');
  return 'securechat:pair:' + base64Url;
}

async function devicePairingKey(privateKey, peerPublicKeyBase64, ownPublicBytes, peerPublicBytes, pairingId) {
  const peerPublic = await importEcdhPublic(peerPublicKeyBase64);
  const shared = new Uint8Array(await crypto.subtle.deriveBits(
    { name: 'ECDH', public: peerPublic }, privateKey, 256));
  // ownPublicBytes ? ???? ?????????? (?????? ??????????), peerPublicBytes ? ???? ??????????? (???????????).
  const saltBytes = new Uint8Array(await crypto.subtle.digest(
    'SHA-256', concat(peerPublicBytes, ownPublicBytes)));
  const baseKey = await crypto.subtle.importKey('raw', shared, 'HKDF', false, ['deriveKey']);
  const key = await crypto.subtle.deriveKey({
    name: 'HKDF',
    hash: 'SHA-256',
    salt: saltBytes,
    info: utf8(`SecureChat/device-pair/v1|${pairingId}`),
  }, baseKey, { name: 'AES-GCM', length: 256 }, false, ['decrypt']);
  return {
    key,
    senderPublicB64: b64(peerPublicBytes),
    recipientPublicB64: b64(ownPublicBytes),
  };
}

export async function decryptPairingBundle(privateKey, ownPublicKeyBase64, bundle, pairingId) {
  const senderBytes = unb64(bundle.ephemeralPublicKey);
  const ownBytes = unb64(ownPublicKeyBase64);
  const { key, senderPublicB64, recipientPublicB64 } = await devicePairingKey(
    privateKey, bundle.ephemeralPublicKey, ownBytes, senderBytes, pairingId);
  const nonce = unb64(bundle.nonce);
  const tag = unb64(bundle.tag);
  const ciphertext = unb64(bundle.ciphertext);
  if (nonce.length !== 12 || tag.length !== 16) {
    throw new Error('???????????? ?????? ?????? ????????.');
  }
  const aad = utf8(`SecureChat/device-pair/v1|${pairingId}|${senderPublicB64}|${recipientPublicB64}`);
  let plaintext;
  try {
    plaintext = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: nonce, additionalData: aad, tagLength: 128 },
      key, concat(ciphertext, tag));
  } catch {
    throw new Error('?? ??????? ???????????? ?????? ????????. ?????? ????? ???? ?????????.');
  }
  return fromUtf8(new Uint8Array(plaintext));
}

function compareBytesUnsigned(left, right) {
  const length = Math.min(left.length, right.length);
  for (let i = 0; i < length; i += 1) {
    if (left[i] !== right[i]) return left[i] < right[i] ? -1 : 1;
  }
  return left.length === right.length ? 0 : (left.length < right.length ? -1 : 1);
}

export async function derivePairingSas(privateKey, ownPublicKeyBase64, peerPublicKeyBase64, pairingId) {
  const ownBytes = unb64(ownPublicKeyBase64);
  const peerBytes = unb64(peerPublicKeyBase64);
  const peerPublic = await importEcdhPublic(peerPublicKeyBase64);
  const shared = new Uint8Array(await crypto.subtle.deriveBits(
    { name: 'ECDH', public: peerPublic }, privateKey, 256));
  const ownFirst = compareBytesUnsigned(ownBytes, peerBytes) <= 0;
  const first = ownFirst ? ownBytes : peerBytes;
  const second = ownFirst ? peerBytes : ownBytes;
  const saltBytes = new Uint8Array(await crypto.subtle.digest('SHA-256', concat(first, second)));
  const baseKey = await crypto.subtle.importKey('raw', shared, 'HKDF', false, ['deriveBits']);
  const derived = new Uint8Array(await crypto.subtle.deriveBits({
    name: 'HKDF',
    hash: 'SHA-256',
    salt: saltBytes,
    info: utf8(`SecureChat/device-pair-sas/v1|${pairingId}`),
  }, baseKey, 32));
  const value = ((derived[0] << 24) >>> 0) + (derived[1] << 16) + (derived[2] << 8) + derived[3];
  return String(value % 1000000).padStart(6, '0');
}
