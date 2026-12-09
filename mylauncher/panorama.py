"""Фон «як у меню Minecraft» і попередження про вимогливі версії.

Фон береться з клієнта вибраної версії, що вже встановлений у вас на диску (ми лише читаємо ту саму панораму,
яку гра показує в головному меню; нічого не копіюємо у лаунчер і не завантажуємо). Для збірок із Fabric/Forge
беремо клієнт базової версії. Якщо версії немає на диску або в ній немає панорами, повертаємо None."""
from __future__ import annotations

import io
import json
import re
import zipfile
from pathlib import Path

from PIL import Image, ImageFilter

# Версії, на яких старі комп'ютери можуть не потягнути гру (включно): від 1.21.11 до 26.4.x.
HEAVY_FROM = (1, 21, 11)
HEAVY_UNTIL = (26, 4)

FACE = "assets/minecraft/textures/gui/title/background/panorama_%d.png"
_VERSION_RE = re.compile(r"\d+\.\d+(?:\.\d+)?")
_SAFE_ID = re.compile(r"^[\w.+\-]{1,100}$")
MAX_FACE_BYTES = 16 << 20


def mc_version(version_id: str) -> tuple | None:
    """Базова версія Minecraft з назви збірки: '1.21.11', '26.1-pre1', 'fabric-loader-0.17.2-26.1' -> (major, minor, patch)."""
    text = (version_id or "").strip()
    m = re.match(r"^(\d{2})w\d{2}[a-z]$", text)  # тижневі знімки нової нумерації: 26w14a
    if m:
        return int(m.group(1)), 0, 0
    for token in _VERSION_RE.findall(text):
        parts = [int(p) for p in token.split(".")]
        if parts[0] == 1 or parts[0] >= 26:  # 0.17.2 (завантажувач) і 21.11 (NeoForge) не рахуємо
            return tuple((parts + [0, 0])[:3])
    return None


def is_heavy(version_id: str) -> bool:
    v = mc_version(version_id)
    return bool(v) and HEAVY_FROM <= v and v[:2] <= HEAVY_UNTIL


def client_jar(game_dir, version_id: str, _depth: int = 0) -> Path | None:
    if not _SAFE_ID.match(version_id or ""):
        return None
    vdir = Path(game_dir) / "versions" / version_id
    jar = vdir / f"{version_id}.jar"
    if jar.is_file():
        return jar
    if _depth >= 3:
        return None
    try:
        parent = json.loads((vdir / f"{version_id}.json").read_text(encoding="utf-8")).get("inheritsFrom")
    except (OSError, ValueError, AttributeError):
        return None
    return client_jar(game_dir, parent, _depth + 1) if isinstance(parent, str) and parent != version_id else None


def load_strip(game_dir, version_id: str) -> Image.Image | None:
    """Три сусідні грані панорами (ліва, передня, права) в одну широку стрічку. None, якщо клієнта чи панорами нема."""
    jar = client_jar(game_dir, version_id)
    if not jar:
        return None
    faces = []
    try:
        with zipfile.ZipFile(jar) as z:
            for n in (3, 0, 1):
                info = z.getinfo(FACE % n)
                if info.file_size > MAX_FACE_BYTES:
                    return None
                faces.append(Image.open(io.BytesIO(z.read(info))).convert("RGB"))
    except (OSError, KeyError, ValueError, zipfile.BadZipFile, Image.DecompressionBombError):
        return None
    side = min(1024, max(64, faces[1].width))
    strip = Image.new("RGB", (side * 3, side))
    for i, face in enumerate(faces):
        strip.paste(face.resize((side, side), Image.LANCZOS) if face.size != (side, side) else face, (i * side, 0))
    return strip


def fit(strip: Image.Image, w: int, h: int, blur: float = 1.4) -> Image.Image:
    """Вікно потрібних пропорцій по центру стрічки (як статичний кадр меню), трохи розмите."""
    side = strip.height
    cw = max(side, min(strip.width, round(side * w / h)))
    left = (strip.width - cw) // 2
    crop = strip.crop((left, 0, left + cw, side))
    k = max(w / crop.width, h / crop.height)
    img = crop.resize((max(w, round(crop.width * k)), max(h, round(crop.height * k))), Image.LANCZOS)
    x, y = (img.width - w) // 2, (img.height - h) // 2
    img = img.crop((x, y, x + w, y + h))
    return img.filter(ImageFilter.GaussianBlur(blur)) if blur else img
