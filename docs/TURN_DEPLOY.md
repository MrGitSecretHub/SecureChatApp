# STUN/TURN сервер SecureChat

На VPS `150.251.152.99` (Ubuntu 24.04) установлен и запущен **coturn 4.6.1**.

## Порты

| Порт | Протокол | Назначение |
|---|---|---|
| 3478 | UDP + TCP | STUN/TURN |
| 49160–49200 | UDP | relay-порты TURN |
| 5349 | TCP | зарезервировано под TURN over TLS (сейчас отключено) |

Порты должны быть открыты и в панели хостинга (security group), не только в ОС VPS. UFW/iptables на VPS не блокируют трафик.

## Конфигурация coturn

Файл `/etc/turnserver.conf` (права `640 root:turnserver`):

- `listening-port=3478`, `listening-ip=150.251.152.99`, `relay-ip=150.251.152.99`, `external-ip=150.251.152.99`;
- `min-port=49160`, `max-port=49200`;
- `realm=securechat.local`, `fingerprint`;
- авторизация через `use-auth-secret` + `static-auth-secret` (REST API, TTL-credentials);
- `no-tls`, `no-dtls`, `no-cli`, `no-multicast-peers`;
- запрещены peer-адреса из private/loopback/link-local/100.64.0.0/10 диапазонов;
- лимиты `user-quota=12`, `total-quota=100`.

Секрет **не хранится в git**: он записан в `/etc/turnserver.conf` и продублирован в `/opt/securechat/server/appsettings.Local.json` (`Turn:SharedSecret`, права `600 securechat:securechat`). В репозитории в `src/SecureChat.Server/appsettings.json` лежит только шаблон без секрета.

Сервис: `systemctl status coturn`, включён в автозапуск.

## Выдача credentials

Сервер SecureChat (3.5.1) отдаёт авторизованным клиентам:

```
GET /api/turn/credentials
Authorization: Bearer <JWT>
```

Ответ (`TurnCredentialsDto`):

```json
{
  "urls": ["turn:150.251.152.99:3478?transport=udp", "turn:150.251.152.99:3478?transport=tcp"],
  "stunUrls": ["stun:150.251.152.99:3478"],
  "username": "<unixExpiry>:<userId>",
  "credential": "<base64(HMAC-SHA1(sharedSecret, username))>",
  "ttlSeconds": 3600,
  "expiresAtUnixMs": 0
}
```

Клиентский метод: `ApiClient.GetTurnCredentialsAsync(serverUrl, token)`. TURN-сервер не видит содержимое звонков: он пересылает уже зашифрованный DTLS-SRTP трафик.

## Проверка

- STUN Binding с внешнего IP: UDP и TCP 3478 — ответ получен, `XOR-MAPPED-ADDRESS` возвращается.
- TURN Allocate с внешнего IP по временным REST-credentials — успешно, выделен relay-порт из 49160–49200.
- UDP-порт 49170 из relay-диапазона доступен с внешнего IP.
- `GET /api/turn/credentials` с JWT — HTTP 200, HMAC credential совпадает с секретом coturn.
- Юнит-тесты сервера: `TurnCredentialServiceTests` (HMAC, TTL, конфигурация).

## Ротация секрета

1. Сгенерировать новый секрет: `openssl rand -hex 32`.
2. Заменить `static-auth-secret` в `/etc/turnserver.conf`.
3. Обновить `Turn:SharedSecret` в `/opt/securechat/server/appsettings.Local.json`.
4. `systemctl restart coturn && systemctl restart securechat`.

Выданные ранее credentials перестанут работать после истечения TTL (1 час).

## Звонки

В 3.6.0 добавлены 1:1 аудио- и видеозвонки (WebRTC в WebView): сигналинг идёт через `ChatHub.SendCallSignal` (SignalR/TCP), ICE использует `GET /api/turn/credentials`. Медиапоток защищён DTLS-SRTP; TURN при необходимости ретранслирует уже зашифрованный трафик. Звонки работают, пока приложение открыто на переднем плане; фоновый приём вызовов и групповые звонки пока не реализованы.
