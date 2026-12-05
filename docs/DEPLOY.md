# Развёртывание SecureChat.Server

Сервер ASP.NET Core хранит SQLite в `App_Data` и использует сертификат
`App_Data/lan-tls.pfx`. Запускать его нужно **из каталога `src/SecureChat.Server`**
(или монтировать этот каталог как рабочий в контейнере) — иначе не найдутся
`App_Data`, ключи и конфиг.

## Требования

- .NET 9 Runtime (или self-contained publish).
- Открытые порты: `5443` (HTTPS API), `5444` (TCP-транспорт), при reverse proxy — `80/443`.
- Постоянный каталог для `App_Data` и `appsettings.Local.json` (SMTP/Brevo).
- Статичный TCP-выход в интернет для SignalR/TCP и SMTP.

## Важно: TLS-пин клиента

Клиент проверяет отпечаток сертификата `D51699FADDAE05F1C013BB489BC87529545DADE2`
(`src/SecureChat.App/Services/ServerCertificatePin.cs`). Если поставить другой
сертификат (например Let's Encrypt через reverse proxy с termination), клиенты
откажутся подключаться. Поэтому:

- либо используйте текущий самоподписанный сертификат и **TCP-туннель без
  TLS-termination**;
- либо после смены сертификата обновите константу `Thumbprint` и пересоберите клиент.

Самоподписанный сертификат клиент принимает даже при несовпадении имени хоста —
можно использовать любой домен.

## Вариант A: зарубежный VPS (Hetzner / OVH / Contabo)

Рекомендуемая конфигурация: Ubuntu 22.04/24.04, 1–2 vCPU, 2 ГБ RAM, 20 ГБ disk.

1. Установить .NET 9:
   ```bash
   wget https://dot.net/v1/dotnet-install.sh
   bash dotnet-install.sh --channel 9.0 --runtime aspnetcore --install-dir /usr/share/dotnet
   ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet
   ```
2. Скопировать `src/SecureChat.Server` в `/opt/securechat/server`
   (включая `App_Data` и gitignored `appsettings.Local.json`).
3. Создать systemd-юнит `/etc/systemd/system/securechat.service`:
   ```ini
   [Unit]
   Description=SecureChat Server
   After=network.target

   [Service]
   WorkingDirectory=/opt/securechat/server
   ExecStart=/usr/bin/dotnet /opt/securechat/server/bin/Release/net9.0/SecureChat.Server.dll
   Restart=always
   RestartSec=5
   User=securechat

   [Install]
   WantedBy=multi-user.target
   ```
4. `sudo ufw allow 5443/tcp && sudo ufw allow 5444/tcp`
5. `systemctl enable --now securechat`
6. Адрес в клиенте: `https://<IP-or-domain>:5443`.

Не используйте reverse proxy с TLS-termination, если не меняете пин.
Caddy/Nginx допустимы только для проксирования **HTTP health** или TCP-passthrough.

## Вариант B: домашний ПК + туннель

1. Запустите сервер локально из `src\SecureChat.Server`.
2. Поднимите **TCP-туннель** (например Playit) на `127.0.0.1:5443` или `5444`.
   Именно TCP, а не HTTPS-tunnel: HTTPS-tunnel terminates TLS и сломает пин.
3. В клиенте укажите выданный адрес туннеля с портом:
   `https://<host>:<port>`.
4. ПК должен быть постоянно включён; настройте автозапуск сервера и туннеля.

Если нужен веб-интерфейс/health-check через домен, можно дополнительно поднять HTTPS-tunnel,
но basic-клиенты должны ходить через TCP-tunnel с оригинальным сертификатом.

## Проверка

```bash
curl -k https://<host>:<port>/api/health
# {"status":"ok"}
```

## Резервное копирование

Копируйте каталог `App_Data` (SQLite + сертификат) и `appsettings.Local.json`.
Без них сервер потеряет историю, ключи и SMTP-настройки.
