# Участие в разработке РТЧ

Спасибо за интерес к проекту!

## Как помочь

- Сообщайте об ошибках через шаблон Issue; прикладывайте версию приложения и ОС, шаги воспроизведения и ожидаемое поведение.
- Предлагайте улучшения через шаблон Feature request.
- Отправляйте Pull Requests с небольшими, сфокусированными изменениями.

## Локальная сборка и проверка

Требования: .NET 9 SDK, MAUI workload (Android/Windows).

```powershell
dotnet test tests/SecureChat.Core.Tests/SecureChat.Core.Tests.csproj -c Release
dotnet test tests/SecureChat.Server.Tests/SecureChat.Server.Tests.csproj -c Release
dotnet build src/SecureChat.App/SecureChat.App.csproj -c Release -f net9.0-windows10.0.19041.0
dotnet build src/SecureChat.App/SecureChat.App.csproj -c Release -f net9.0-android -p:EnableWindowsTargeting=true
python tools/check_localization.py
```

## Правила

- Не коммитьте секреты, ключи, пароли, серверные пути и конфиденциальные данные развёртывания.
- Не публикуйте в Issues/Pull Requests персональные данные и содержимое переписок.
- Временные файлы создавайте только внутри `.tmp` и удаляйте после использования.
- Соблюдайте локализацию: поддерживайте русский и английский в Resources/Localization; не добавляйте иностранные AI/push-провайдеры.
- Для изменений интерфейса приложите краткое описание или скриншот.
- Убедитесь, что существующие тесты проходят, а новые изменения покрыты проверками, где это возможно.

## Pull Request

Опишите проблему и решение, укажите затронутые платформы и приложите результаты сборки/тестов. Pull Request должен пройти проверки CI.
