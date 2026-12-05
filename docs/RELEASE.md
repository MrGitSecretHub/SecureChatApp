# Подготовка релиза SecureChat

Этот файл — чек-лист и список артефактов для публикации релизов.
Текст для GitHub Release лежит в [RELEASE_NOTES_2.1.md](RELEASE_NOTES_2.1.md).

## Опубликованные релизы

- 2.1.9: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v2.1.9 —
  ассеты `SecureChat-v2.1.9-arm64.apk`, `SecureChat-v2.1.9-universal.apk`.
- 2.1.8: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v2.1.8
- 2.0: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v2.0 —
  ассеты `SecureChat-v2.0.apk`, `SecureChat-2.0-win-x64.zip`, `SecureChat.App.exe`.
- 1.9.3: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v1.9.3 —
  ассеты `SecureChat-v1.9.3.apk`, `SecureChat-1.9.3-win-x64.zip`, `SecureChat.App.exe`.
- 1.6: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v1.6 —
  ассеты `SecureChat-v1.6.apk`, `SecureChat-1.6-win-x64.zip`, `SecureChat.App.exe`.
- 1.3.1: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v1.3.1 —
  ассеты `SecureChat-v1.3.1.apk`, `SecureChat-1.3.1-win.zip`, `SecureChat.App.exe`.
- 1.3: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v1.3
- 1.2: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v1.2
- 1.1: https://github.com/MrGitSecretHub/SecureChatApp/releases/tag/v1.1

Полная папка `publish\win` поставляется ZIP-архивом — `exe` один не запустится
без DLL.

## Версия

- `ApplicationDisplayVersion` — `2.3.0` (`src/SecureChat.App/SecureChat.App.csproj`).
- `ApplicationVersion` (Android versionCode) — `31`. При повторной публикации
  увеличивать на 1, иначе Android не примет обновление.
- Префикс тега: `v2.1.9`. Workflow `.github/workflows/release.yml` собирает
  подписанный APK (arm64 + universal) и Windows ZIP по любому тегу `v*`.
  Ручной запуск (`workflow_dispatch`) требует указать существующий тег.

## Артефакты

| Платформа | Файл | Назначение |
|---|---|---|
| Android (телефон) | `SecureChat-<версия>-arm64.apk` | Подписанный APK для телефона (~47,7 МБ) |
| Android (универсальный) | `SecureChat-<версия>-universal.apk` | Телефон + LDPlayer (~89,5 МБ) |
| Windows | `SecureChat-<версия>-win-x64.zip` | exe + DLL, запуск без Visual Studio |
| Server | `src\SecureChat.Server` (исходники + `dotnet run`) | Сервер запускается из каталога проекта, чтобы найти `App_Data` и LAN-сертификат |

APK подписывается release-ключом из `keys/securechat-release.keystore`
(файл не хранится в git). В CI key создаётся из секретов.

## Проверки перед публикацией

```powershell
dotnet test
dotnet build src/SecureChat.Server/SecureChat.Server.csproj -c Release
dotnet publish src/SecureChat.App/SecureChat.App.csproj -f net9.0-windows10.0.19041.0 -c Release -o publish/win
dotnet publish src/SecureChat.App/SecureChat.App.csproj -f net9.0-android -c Release -r android-arm64 -p:AndroidAbi=arm64-v8a -o publish/android/arm64
dotnet publish src/SecureChat.App/SecureChat.App.csproj -f net9.0-android -c Release -p:AndroidAbi=arm64-v8a%3Bx86_64 -o publish/android/universal
```

Ожидаемый результат: Core **119/119**, Server **5/5**. Затем поднять сервер
из `src\SecureChat.Server` и проверить `https://localhost:5443/api/health`
→ `{"status":"ok"}`.

## Локальная папка Release

CI собирает артефакты на сервере GitHub и не может записать их на ваш ПК.
Чтобы скачать готовый релиз в `publish\release\<версия>`, выполните:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\sync-release.ps1 -Tag v2.15.0
```

Без `-Tag` будет использован последний релиз. Windows ZIP автоматически
распаковывается в `publish\release\<версия>\win`.

## Проверка артефакта из GitHub Release

Скачайте APK из Release и сверьте его с локальной сборкой:

```powershell
$apk = "C:\Users\Administrator\Desktop\SecureChat-APK\SecureChat-1.1.apk"
Get-FileHash $apk -Algorithm SHA256
```

Ожидаемый хеш APK 2.3.0 (arm64, CI):
`F45ECCDCD495FCAAC08CBF9AB3923AFF14C8AFFE6F3AD8795834C9431AD2560B`.
Для сравнения, APK 2.0:
`0240E336704C4A86B899747F579FBE18C40E98811139182B751E17F4109DAD60`.
APK 1.9.3:
`E2F279703F7A994BDC0CBAD537C93A1405827F51C931DFFF22023ED3E0ED4072`.
Для сравнения, APK 1.6:
`C13640A8C4EF062D1E8893F3841CA684612F84F268C427A736B95DD1ABC775FD`.
Для сравнения, APK 1.3.1:
`CEE880266D8A5C8100919A9FA524CB28E60C9F3CC0622A455E66F0B7A0ECC7F8`.
Для сравнения, APK 1.3:
`46576D3ED74C2EE163DE4C5325355C6A2834962776FFC0FBA2FE76415898791C`.
Для сравнения, APK 1.2:
`B9A5E3873340AEAB97BFDAC0B61049A7B42FB378CD0C383F4F65059BB547E5C2`.
Для сравнения, APK 1.1:
`6CB00B1D2DAA72CA399581C8DE1BFB4F1B310098CF62392A8A72A1105D4B4B31`.

Подпись должна совпадать с сертификатом из `keys/securechat-release.keystore`:

```powershell
& "C:\Program Files (x86)\Android\android-sdk\build-tools\35.0.0\apksigner.bat" `
  verify --verbose --print-certs $apk
```

Ожидаемый `Signer #1 certificate SHA-256 digest`:
`dee444519e73b76bf940cb63d4bbf13783198308447d2eac1ed28030002c4664`.
Версия пакета: `versionCode=29`, `versionName=2.1.9`, подпись v2 и v3.
Если сертификат отличается, APK собран отладочным ключом — он не встанет
поверх уже установленного приложения.

Хеш Windows `publish\win\SecureChat.App.exe`:
`904CA121A60FB653C9B1A08D4AC2388B78E678AFAD37A684DD02E024D74BDD92`.

## Что осталось заблокированным

1. **Секреты CI для подписи APK** — `ANDROID_KEYSTORE_BASE64`,
   `ANDROID_KEYSTORE_PASS`, `ANDROID_KEY_ALIAS`. Без них workflow падает сразу
   с понятной ошибкой. После добавления секретов запустите workflow вручную
   (`workflow_dispatch`, указав тег) или отправьте новый тег `v*`.
2. **Windows-автообновление** — пока обновление Windows скачивается вручную.
3. **Email-коды** — нужен полный end-to-end прогон на боевом SMTP.

### Настройка секретов подписи в GitHub Actions

В репозитории: **Settings → Secrets and variables → Actions → New repository secret**.
Добавьте три секрета:

| Имя | Значение |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | base64 файла `keys/securechat-release.keystore` |
| `ANDROID_KEYSTORE_PASS` | содержимое `keys/keystore.password.txt` (без перевода строки) |
| `ANDROID_KEY_ALIAS` | `securechat` |

Получить base64 keystore на Windows:

```powershell
$bytes = [IO.File]::ReadAllBytes("keys\securechat-release.keystore")
[Convert]::ToBase64String($bytes) | Set-Clipboard
```

Проверить алиас:

```powershell
$env:SC_PASS = (Get-Content "keys\keystore.password.txt" -Raw).Trim()
& "C:\Program Files\Microsoft\jdk-17.0.20.101-hotspot\bin\keytool.exe" `
  -list -keystore "keys\securechat-release.keystore" -storepass:env SC_PASS
```

Workflow `release.yml` теперь падает с понятной ошибкой, если секретов нет,
и подставляет версию из тега в имена артефактов.
