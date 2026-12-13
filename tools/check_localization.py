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
LANGS = ["ru", "en", "es", "de", "fr", "tr", "ar", "zh", "hi", "pt", "it"]
TOKEN = re.compile(r"\{[^{}]*\}")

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

# В активных строках недопустимы C#-выражения внутри плейсхолдеров.
for lang in LANGS:
    for key, value in data[lang].items():
        if key in legacy:
            continue
        if CSHARP_EXPRESSION.search(value) or "{DateTime." in value:
            errors.append(f"{lang}.json/{key}: C#-выражение вместо форматного плейсхолдера")

if errors:
    print(f"Найдено {len(errors)} проблем(ы):", file=sys.stderr)
    for line in errors[:100]:
        print(f"  {line}", file=sys.stderr)
    sys.exit(1)

print(f"Локализация в порядке: {len(LANGS)} языков, {len(reference)} ключей")
