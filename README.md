# SecureChat

Защищённый мессенджер для **Windows**, **Android** и **веб-браузера** (PWA `/app/`)
на .NET MAUI со своим сервером ASP.NET Core + SignalR и сквозным шифрованием (E2E).
Сервер пересылает только зашифрованные конверты и публичные ключи — текст сообщений
читают лишь устройства участников.

## Возможности

- личные чаты и группы со сквозным шифрованием;
- пространства: группы, каналы, форумы и сообщества;
- истории на 24 часа, реакции, опросы, вложения, голосовые сообщения;
- каталог людей и пространств, поиск по сообщениям;
- перевод сообщений и ИИ-ассистент (BYOK, локальная Ollama или внешние API);
- синхронизация истории между устройствами через зашифрованную копию на сервере;
- автообновление Android и Windows через GitHub Releases;
- 11 языков интерфейса: RU, EN, ES, DE, FR, TR, AR, ZH, HI, PT, IT.

## Безопасность

- E2E: ключи создаются на устройстве, сервер их не знает;
- отпечаток ключа собеседника можно сверить вручную;
- TLS-пиннинг сертификата сервера;
- история на сервере хранится только в зашифрованном виде: пароль аккаунта
  не покидает устройство;
- секреты (ключи подписи, почтовые ключи) не хранятся в репозитории.

## Скачать

Готовые сборки: [Releases](https://github.com/MrGitSecretHub/SecureChatApp/releases).

- `SecureChat-<версия>-arm64.apk` — телефоны на ARM64;
- `SecureChat-<версия>-universal.apk` — эмуляторы (LDPlayer и др.);
- `SecureChat-<версия>-win-x64.zip` — Windows (распаковать и запустить exe);
- веб-клиент / PWA — `https://<сервер>:5443/app/` (без установки, работает в браузере на Windows, macOS, Linux, Android и iOS).

## Поддержать проект

Если проект полезен, поставьте звезду на GitHub:
[MrGitSecretHub/SecureChatApp](https://github.com/MrGitSecretHub/SecureChatApp).
В приложении число звёзд и ссылки для поддержки открываются в
`Настройки → О проекте и поддержка`; счётчик берётся из публичного GitHub API
без сбора персональных данных.

## Веб-клиент / PWA

Сервер версии 3.18.3+ отдаёт веб-клиент `/app/`: вход и регистрация с той же
E2EE-криптографией (резервная копия ключей `SCKEY1`, личные сообщения и вложения),
SignalR в реальном времени, установка как PWA и зашифрованный локальный кэш истории.
Подробности и этапы развития — в [docs/CROSS_PLATFORM_PLAN.md](docs/CROSS_PLATFORM_PLAN.md).

## Сборка

```powershell
# Android arm64
dotnet publish src/SecureChat.App/SecureChat.App.csproj -f net9.0-android -c Release `
  -r android-arm64 -p:AndroidAbi=arm64-v8a -o artifacts/android-arm64

# Windows
dotnet publish src/SecureChat.App/SecureChat.App.csproj -f net9.0-windows10.0.19041.0 -c Release -o artifacts/win

# Сервер
dotnet publish src/SecureChat.Server/SecureChat.Server.csproj -c Release -o artifacts/server
```

Локальная синхронизация релиза: `powershell -ExecutionPolicy Bypass -File scripts/sync-release.ps1 -Tag v2.23.2`.

## Тесты

```powershell
dotnet test tests/SecureChat.Core.Tests/SecureChat.Core.Tests.csproj -c Release
dotnet test tests/SecureChat.Server.Tests/SecureChat.Server.Tests.csproj -c Release
```

## Сервер

- HTTPS `5443`, TCP-транспорт `5444`;
- запускать из каталога `src/SecureChat.Server`, чтобы нашлись `App_Data` и сертификат;
- почтовые и прочие секреты — только в gitignored `appsettings.Local.json`;
- для синхронизации истории нужен обновлённый сервер с `/api/users/me/history`.

## Документация

- [docs/INSTALL_APK.md](docs/INSTALL_APK.md) — установка на телефон и эмулятор;
- [docs/RELEASE.md](docs/RELEASE.md) — выпуск версий;
- [docs/AI_ASSISTANT.md](docs/AI_ASSISTANT.md) — настройка ИИ-ассистента;
- [docs/CROSS_PLATFORM_PLAN.md](docs/CROSS_PLATFORM_PLAN.md) — веб/PWA, Linux, iOS/macOS и этапы кроссплатформенности;
- [docs/QR_CONTACTS.md](docs/QR_CONTACTS.md) — добавление контактов по QR.
