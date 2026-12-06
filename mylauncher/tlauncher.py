"""Імпорт нікнеймів із TLauncher. Читаються лише імена: паролі та токени TLauncher не чіпаються.

Формат файлів TLauncher не документований, тому розбір «терпимий»: шукаються поля username / displayName
у JSON і рядки *username=... у .properties. Знайдене проходить перевірку нікнейму Minecraft.
"""
from __future__ import annotations

import json
import os
import re
import sys
from pathlib import Path

NICK_RE = re.compile(r"^[A-Za-z0-9_]{3,16}$")
NAME_KEYS = ("username", "displayName", "nickname")


def _roots() -> list[Path]:
    base = Path(os.environ.get("APPDATA") or Path.home()) if sys.platform.startswith("win") else Path.home()
    return [base / ".minecraft", base / ".tlauncher", base / "TLauncher", base / ".tlauncher" / "legacy"]


def find_files() -> list[Path]:
    """Файли TLauncher, які існують на цьому комп'ютері."""
    out: list[Path] = []
    for root in _roots():
        if not root.is_dir():
            continue
        try:
            for p in root.iterdir():
                low = p.name.lower()
                if p.is_file() and "tlauncher" in low and low.endswith((".json", ".properties")):
                    out.append(p)
        except OSError:
            continue
    return out


def _walk(node, found: list[str]) -> None:
    if isinstance(node, dict):
        for k, v in node.items():
            if k in NAME_KEYS and isinstance(v, str):
                found.append(v)
            else:
                _walk(v, found)
    elif isinstance(node, list):
        for v in node:
            _walk(v, found)


def parse_file(path: Path) -> list[str]:
    """Нікнейми з одного файла (унікальні, у порядку знаходження)."""
    try:
        text = path.read_text(encoding="utf-8-sig", errors="replace")
    except OSError:
        return []
    raw: list[str] = []
    if path.suffix.lower() == ".json":
        try:
            _walk(json.loads(text), raw)
        except ValueError:
            return []
    else:
        for line in text.splitlines():
            key, sep, value = line.partition("=")
            if sep and key.strip().lower().endswith(tuple(k.lower() for k in NAME_KEYS)):
                raw.append(value.strip())
    seen, names = set(), []
    for n in raw:
        n = n.strip()
        if NICK_RE.match(n) and n.lower() not in seen:
            seen.add(n.lower())
            names.append(n)
    return names


def find_nicknames() -> list[str]:
    names: list[str] = []
    seen: set[str] = set()
    for f in find_files():
        for n in parse_file(f):
            if n.lower() not in seen:
                seen.add(n.lower())
                names.append(n)
    return names
