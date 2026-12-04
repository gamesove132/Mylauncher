"""Переклади. Ключем є український рядок, тому код читається як і раніше."""
import json
import sys
from pathlib import Path

LANGUAGES = {"uk": "Українська", "en": "English", "ru": "Русский", "it": "Italiano"}
_table: dict = {}


def resource(*parts) -> Path:
    """Файл поруч із програмою (працює і в зібраному PyInstaller EXE)."""
    base = Path(getattr(sys, "_MEIPASS", Path(__file__).resolve().parent.parent))
    return base.joinpath(*parts)


def set_language(code: str) -> None:
    _table.clear()
    if code != "uk":
        try:
            _table.update(json.loads(resource("locales", f"{code}.json").read_text(encoding="utf-8")))
        except (OSError, json.JSONDecodeError):
            pass


def t(text: str, **kw) -> str:
    out = _table.get(text, text)
    return out.format(**kw) if kw else out
