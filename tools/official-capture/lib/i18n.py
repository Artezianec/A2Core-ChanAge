"""Lightweight en/ru strings (no external i18n deps)."""
from __future__ import annotations

import json
import os
from pathlib import Path

_LOCALES = Path(__file__).resolve().parent / "locales"
_LANG = "en"
_TABLES: dict[str, dict[str, str]] = {}


def _load_table(lang: str) -> dict[str, str]:
    if lang in _TABLES:
        return _TABLES[lang]
    path = _LOCALES / f"{lang}.json"
    if not path.is_file():
        path = _LOCALES / "en.json"
    data = json.loads(path.read_text(encoding="utf-8"))
    _TABLES[lang] = data
    return data


def set_language(lang: str) -> str:
    global _LANG
    _LANG = lang if lang in ("en", "ru") else "en"
    _load_table(_LANG)
    return _LANG


def get_language() -> str:
    return _LANG


def resolve_language(cfg: dict | None = None, cli_lang: str | None = None) -> str:
    if cli_lang in ("en", "ru"):
        return cli_lang
    env = os.environ.get("OFFICIAL_CAPTURE_LANG", "").strip().lower()
    if env in ("en", "ru"):
        return env
    if cfg:
        lang = str(cfg.get("language", "en")).strip().lower()
        if lang in ("en", "ru"):
            return lang
    return "en"


def init_language(cfg: dict | None = None, cli_lang: str | None = None) -> str:
    return set_language(resolve_language(cfg, cli_lang))


def t(key: str, **kwargs: object) -> str:
    table = _load_table(_LANG)
    template = table.get(key) or _load_table("en").get(key) or key
    if kwargs:
        try:
            return template.format(**kwargs)
        except (KeyError, ValueError):
            return template
    return template


def wizard_hint(step_id: str) -> str:
    return t(f"wizard.hint.{step_id}")