#!/usr/bin/env python3
"""Проверка языковых ресурсов SecureChat.

Запуск: python tools/check_localization.py
"""
import json
import pathlib
import re
import sys

BASE = pathlib.Path(__file__).resolve().parents[1]
LOCALES = BASE / "src" / "SecureChat.App" / "Resources" / "Localization"
RELEASES = BASE / "docs" / "releases"
LANGS = ["ru", "en", "es", "de", "fr", "tr", "ar", "zh", "hi", "pt", "it"]
TOKEN = re.compile(r"\{[^{}]*\}")
QUESTION_RUN = re.compile(r"\?{2,}")
REPLACEMENT = "\ufffd"
FENCED_CODE = re.compile(r"```.*?```", re.S)
INLINE_CODE = re.compile(r"`[^`\n]*`")

errors = []


def load(lang):
    path = LOCALES / f"{lang}.json"
    try:
        with path.open(encoding="utf-8") as f:
            return json.load(f)
    except Exception as exc:  # noqa: BLE001
        errors.append(f"{lang}.json: не удалось прочитать: {exc}")
        return {}


data = {lang: load(lang) for lang in LANGS}
reference = data["en"]

# Устаревшие ключи с выражениями вроде {ex.Message} нигде не передаются в
# string.Format; проверяем только реально используемые форматные строки.
CSHARP_EXPRESSION = re.compile(r"\{[A-Za-z_][A-Za-z0-9_.]*")
legacy = {key for key, value in reference.items() if CSHARP_EXPRESSION.search(value)}

for lang in LANGS:
    if not data[lang]:
        continue
    for key in reference:
        if key not in data[lang]:
            errors.append(f"{lang}.json: отсутствует ключ {key}")
            continue
        if key in legacy:
            continue
        source_tokens = TOKEN.findall(reference[key])
        target_tokens = TOKEN.findall(data[lang][key])
        if source_tokens != target_tokens:
            errors.append(
                f"{lang}.json/{key}: плейсхолдеры {target_tokens} не совпадают с {source_tokens}"
            )
    for key in data[lang]:
        if key not in reference:
            errors.append(f"{lang}.json: лишний ключ {key}")

# В активных строках недопустимы C#-выражения внутри плейсхолдеров,
# а также признаки повреждённой кодировки (серии ????? или U+FFFD).
for lang in LANGS:
    for key, value in data[lang].items():
        if not isinstance(value, str):
            continue
        if REPLACEMENT in value or QUESTION_RUN.search(value):
            errors.append(f"{lang}.json/{key}: повреждённая кодировка (??/U+FFFD)")
        if key in legacy:
            continue
        if CSHARP_EXPRESSION.search(value) or "{DateTime." in value:
            errors.append(f"{lang}.json/{key}: C#-выражение вместо форматного плейсхолдера")

# Заметки релизов не должны попадать в репозиторий с кириллицей, превращённой
# в вопросительные знаки (например, при неудачной перекодировке скриптом).
if RELEASES.is_dir():
    for path in sorted(RELEASES.glob("*.md")):
        try:
            text = path.read_text(encoding="utf-8")
        except Exception as exc:  # noqa: BLE001
            errors.append(f"docs/releases/{path.name}: не удалось прочитать: {exc}")
            continue
        if REPLACEMENT in text:
            errors.append(f"docs/releases/{path.name}: повреждённая кодировка (U+FFFD)")
            continue
        cleaned = INLINE_CODE.sub("", FENCED_CODE.sub("", text))
        if QUESTION_RUN.search(cleaned):
            errors.append(f"docs/releases/{path.name}: повреждённая кодировка (??)")

if errors:
    print(f"Найдено {len(errors)} проблем(ы):", file=sys.stderr)
    for line in errors[:100]:
        print(f"  {line}", file=sys.stderr)
    sys.exit(1)

print(f"Локализация в порядке: {len(LANGS)} языков, {len(reference)} ключей")
