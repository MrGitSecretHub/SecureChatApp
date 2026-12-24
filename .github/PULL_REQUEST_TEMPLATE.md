## Описание

Кратко опишите, что изменено и зачем.

## Тип изменения

- [ ] Исправление ошибки
- [ ] Новая функция
- [ ] Улучшение интерфейса / локализации
- [ ] Документация / инфраструктура

## Проверка

- [ ] `dotnet test tests/SecureChat.Core.Tests/SecureChat.Core.Tests.csproj -c Release`
- [ ] `dotnet test tests/SecureChat.Server.Tests/SecureChat.Server.Tests.csproj -c Release` (если затронут сервер)
- [ ] Windows Release build
- [ ] Android Release build
- [ ] `python tools/check_localization.py`
- [ ] В изменениях нет секретов, ключей, паролей и приватных данных развёртывания
- [ ] Проверено на затронутых платформах (укажите, на каких)

## Скриншоты / примечания

Если изменение визуальное — приложите скриншот. Для изменений звонков/медиа укажите устройство и сценарий проверки.
