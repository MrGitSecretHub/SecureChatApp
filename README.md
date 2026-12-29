# РТЧ — Российский текстовый чат

Защищённый мессенджер для Windows, Android и веб-браузера (PWA `/app/`) со сквозным шифрованием (E2E).
Форк проекта SecureChat, адаптированный под российский сегмент.

> Репозиторий приватный. Все права сохраняются за автором; публикация кода
> без разрешения не допускается.

## Возможности

- личные чаты и группы со сквозным шифрованием;
- пространства: группы, каналы, форумы, сообщества;
- истории, реакции, опросы, вложения, голосовые сообщения;
- каталог людей и пространств;
- ИИ-ассистент: Ollama / LM Studio / свой OpenAI-совместимый сервер / YandexGPT и GigaChat (OAuth);
- поиск Яндекс (браузер, Яндекс Поиск API по ключу) с резервом Википедия;
- русский интерфейс по умолчанию; поддерживаются русский и английский языки;
- автообновление Android и Windows через GitHub Releases.

## Архитектура

- **Основной сервер — в РФ.** В нём хранятся данные и метаданные.
- **Зарубежное зеркало — ретранслятор.** Без базы данных, только трафик.
- Сообщения остаются E2E: сервер видит только шифртекст.
- Точка подключения переключается в `Настройки → Сервер`.

## Скачать

Готовые сборки: [Releases](https://github.com/MrGitSecretHub/RTCH/releases).

- `RTCH-<версия>-arm64.apk` — телефоны на ARM64;
- `RTCH-<версия>-universal.apk` — эмуляторы (LDPlayer и др.);
- `RTCH-<версия>-win-x64.zip` — Windows (распаковать и запустить `RTCH.exe`);
- веб-клиент / PWA — `https://<сервер>:5443/app/` (без установки, работает в браузере на Windows, macOS, Linux, Android и iOS).

## Поддержать проект

Если проект полезен, поставьте звезду на GitHub:
[MrGitSecretHub/RTCH](https://github.com/MrGitSecretHub/RTCH).
В приложении число звёзд и ссылки для поддержки открываются в
`Настройки → О проекте и поддержка`; счётчик берётся из публичного GitHub API
без сбора персональных данных.

## Веб-клиент / PWA

Сервер версии 3.18.3+ отдаёт веб-клиент `/app/`: вход и регистрация с той же
E2EE-криптографией (личные сообщения и вложения), SignalR в реальном времени,
установка как PWA и зашифрованный локальный кэш истории. Этапы развития —
в [docs/CROSS_PLATFORM_PLAN.md](docs/CROSS_PLATFORM_PLAN.md).

## Сборка

```powershell
# Android arm64
dotnet publish src/SecureChat.App/SecureChat.App.csproj -f net9.0-android -c Release `
  -r android-arm64 -p:AndroidAbi=arm64-v8a -o artifacts/android-arm64

# Windows
dotnet publish src/SecureChat.App/SecureChat.App.csproj -f net9.0-windows10.0.19041.0 -c Release -o artifacts/win
```

Локальная упаковка релиза: `powershell -ExecutionPolicy Bypass -File scripts/pack-rtch.ps1`.

## Тесты

```powershell
dotnet test tests/SecureChat.Core.Tests/SecureChat.Core.Tests.csproj -c Release
dotnet test tests/SecureChat.Server.Tests/SecureChat.Server.Tests.csproj -c Release
```

## Безопасность

- E2E: ключи создаются на устройстве, сервер их не знает;
- отпечаток ключа собеседника можно сверить вручную;
- TLS-пиннинг сертификатов сервера;
- ключи подписи и почтовые секреты не хранятся в репозитории.

## Документация

- [docs/RTCH.md](docs/RTCH.md) — отличия форка и что заполнить перед релизом;
- [docs/RELEASE.md](docs/RELEASE.md) — как выпускать версии;
- [docs/INSTALL_APK.md](docs/INSTALL_APK.md) — установка APK.
