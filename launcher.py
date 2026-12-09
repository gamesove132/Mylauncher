"""
MyLauncher 2.1: Minecraft Java Edition та Bedrock Edition.
Додаткові модулі лежать у пакеті mylauncher/.

Запуск:
    pip install -r requirements.txt
    python launcher.py
"""

import csv
import hashlib
import json
import os
import queue
import re
import struct
import subprocess
import sys
import threading
import time
import uuid
import zipfile
from pathlib import Path

import minecraft_launcher_lib as mll

from mylauncher import accounts, friends, java_ext, panorama, servers, storage
from mylauncher.i18n import LANGUAGES, resource, set_language, t
from mylauncher.java_ext import LOADERS

APP_NAME = "MyLauncher"
APP_VERSION = "2.3.0"
VERSION_TYPES: dict = {}


# --------------------------------------------------------------------------
#  Логіка (без GUI)
# --------------------------------------------------------------------------

def default_game_dir() -> Path:
    """Папка з грою з налаштувань (див. mylauncher/storage.py). За замовчуванням %APPDATA%\\.mylauncher."""
    return storage.game_dir()


def ram_status() -> tuple[float, float]:
    """(усього, вільно) оперативної пам'яті в ГБ. (0, 0), якщо не вдалося дізнатись."""
    try:
        if sys.platform.startswith("win"):
            import ctypes

            class MemStatus(ctypes.Structure):
                _fields_ = [
                    ("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong),
                    ("ullTotalPhys", ctypes.c_ulonglong), ("ullAvailPhys", ctypes.c_ulonglong),
                    ("ullTotalPageFile", ctypes.c_ulonglong), ("ullAvailPageFile", ctypes.c_ulonglong),
                    ("ullTotalVirtual", ctypes.c_ulonglong), ("ullAvailVirtual", ctypes.c_ulonglong),
                    ("sullAvailExtendedVirtual", ctypes.c_ulonglong),
                ]

            st = MemStatus()
            st.dwLength = ctypes.sizeof(MemStatus)
            ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(st))  # type: ignore[attr-defined]
            return st.ullTotalPhys / (1024 ** 3), st.ullAvailPhys / (1024 ** 3)
        if sys.platform == "darwin":
            out = subprocess.check_output(["sysctl", "-n", "hw.memsize"], text=True)
            return int(out.strip()) / (1024 ** 3), 0.0
        total = free = 0.0
        with open("/proc/meminfo", "r", encoding="utf-8") as f:
            for line in f:
                if line.startswith("MemTotal:"):
                    total = int(line.split()[1]) / (1024 ** 2)
                elif line.startswith("MemAvailable:"):
                    free = int(line.split()[1]) / (1024 ** 2)
        return total, free
    except Exception:
        return 0.0, 0.0


def total_ram_gb() -> float:
    """Скільки всього оперативної пам'яті в ПК (ГБ). 0, якщо не вдалося дізнатись."""
    return ram_status()[0]


def max_allowed_ram_gb() -> int:
    """
    Скільки ГБ можна віддати грі. Системі лишаємо ~1.5 ГБ.
    На 4 ГБ це дає 2 ГБ, на 8 ГБ - 6 ГБ. Якщо пам'ять невідома - 4.
    """
    total = total_ram_gb()
    if total <= 0:
        return 4
    return max(1, min(16, int(total - 1.5)))


CONFIG_PATH = storage.config_path()  # налаштування лежать окремо від папки гри

DEFAULT_CONFIG = {
    "username": "Player",
    "version": "",
    "ram_gb": min(2, max_allowed_ram_gb()),
    "show_snapshots": False,
    "java_path": "",
    "low_end": True,           # легкі налаштування Java для слабкого ПК
    "close_on_launch": True,   # закрити лаунчер після старту гри (економить RAM)
    "skin_path": "",           # шлях до PNG-скіна (порожньо = без скіна)
    "theme": "winter",         # winter / glass / classic
    "animations": True,        # анімації (сніг, плавний перехід тем). Можна вимкнути в налаштуваннях
    "custom_bg": "",           # власний фон для теми «Рідке скло» (шлях до зображення)
    "ui_v2": True,             # позначка нового інтерфейсу (для міграції старих налаштувань)
    "jvm_profile": "low",      # standard / low / max
    "high_priority": False,    # високий пріоритет процесу гри (Windows)
    "account_type": "offline", # offline (Microsoft та Ely.by - у частині 3)
    "opt_level": "",           # застосована оптимізація: "", balanced, max
    "auto_opt_done": False,    # чи вже робили автооптимізацію першого запуску
    "language": "uk",          # uk / en / ru / it
    "edition": "java",         # java / bedrock
    "skin_model": "classic",
    "ms_client_id": "",
    "bedrock_edition": "release",
    "bedrock_close": False,
}

# Профілі Java: (назва, додаткові аргументи). Тільки прапори, що однаково працюють у Java 8-21.
JVM_PROFILES = {
    "standard": ("Стандартний", []),
    "low": ("Слабкий ПК", ["-XX:+UseSerialGC", "-XX:-UsePerfData"]),
    "max": ("Максимум FPS", ["-XX:+UseParallelGC", "-XX:-UsePerfData", "-XX:+DisableExplicitGC"]),
}

# Версії, які добре йдуть на слабкому залізі
LIGHT_VERSIONS = ["1.12.2", "1.8.9", "1.16.5", "1.7.10"]


def load_config() -> dict:
    cfg = dict(DEFAULT_CONFIG)
    try:
        with open(CONFIG_PATH, "r", encoding="utf-8") as f:
            saved = json.load(f)
        if "jvm_profile" not in saved:  # старий конфіг мав лише галочку low_end
            saved["jvm_profile"] = "low" if saved.get("low_end", True) else "standard"
        if not saved.get("ui_v2"):  # перехід на новий інтерфейс із трьома темами
            saved["theme"] = {"aero": "glass", "summer": "classic"}.get(saved.get("theme"), saved.get("theme", "winter"))
            saved["animations"] = True
            saved["ui_v2"] = True
        cfg.update(saved)
    except FileNotFoundError:
        pass
    except (OSError, ValueError):
        try:  # пошкоджений файл не губимо
            CONFIG_PATH.replace(CONFIG_PATH.with_suffix(".broken.json"))
        except OSError:
            pass
    if cfg.get("language") not in LANGUAGES:
        cfg["language"] = "uk"
    if cfg.get("jvm_profile") not in JVM_PROFILES:
        cfg["jvm_profile"] = "low"
    return cfg


def save_config(cfg: dict) -> None:
    CONFIG_PATH.parent.mkdir(parents=True, exist_ok=True)
    tmp = CONFIG_PATH.with_suffix(".tmp")
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(cfg, f, ensure_ascii=False, indent=2)
    tmp.replace(CONFIG_PATH)


def valid_username(name: str) -> bool:
    """Нік у Minecraft: 3-16 символів, латиниця, цифри, підкреслення."""
    return accounts.valid_nick(name)


def offline_uuid(name: str) -> str:
    """Той самий UUID, який ванільний клієнт/сервер у offline-режимі рахує для нікнейму."""
    return accounts.offline_uuid(name)


def fetch_versions(show_snapshots: bool) -> list[str]:
    """Список версій з серверів Mojang + вже встановлені локально."""
    game_dir = str(default_game_dir())
    ids: list[str] = []
    seen = set()

    try:
        for v in mll.utils.get_version_list():
            VERSION_TYPES[v["id"]] = v["type"]
            if v["type"] != "snapshot" or show_snapshots:
                if v["id"] not in seen:
                    seen.add(v["id"])
                    ids.append(v["id"])
    except Exception:
        pass  # немає інтернету - покажемо лише встановлені

    try:
        installed = mll.utils.get_installed_versions(game_dir)
    except Exception:
        installed = []  # пошкоджена папка версії - ігноруємо
    for v in installed:
        if v["id"] not in seen:
            seen.add(v["id"])
            ids.insert(0, v["id"])
    return ids


def is_installed(version: str) -> bool:
    """Версія встановлена, якщо є її json і jar (або json з inheritsFrom)."""
    vdir = default_game_dir() / "versions" / version
    return (vdir / f"{version}.json").is_file()


def build_command(cfg: dict, identity: dict | None = None, server: tuple | None = None) -> list[str]:
    ram = max(1, min(int(cfg["ram_gb"]), max_allowed_ram_gb()))
    profile = cfg.get("jvm_profile", "low")
    if profile not in JVM_PROFILES:
        profile = "low"
    xms = f"{min(ram, 1)}G" if profile == "max" else "512M"
    jvm = [f"-Xmx{ram}G", f"-Xms{xms}"] + list(JVM_PROFILES[profile][1])
    options = {
        "username": cfg["username"],
        "uuid": offline_uuid(cfg["username"]),
        "token": "0",
        "jvmArguments": jvm,
        "launcherName": APP_NAME,
        "launcherVersion": APP_VERSION,
    }
    if identity:  # вхід через Microsoft або Ely.by
        options.update(username=identity["username"], uuid=identity["uuid"], token=identity["token"],
                       jvmArguments=jvm + identity["jvm"])
    if cfg.get("java_path"):
        options["executablePath"] = cfg["java_path"]
    cmd = mll.command.get_minecraft_command(cfg["version"], str(default_game_dir()), options)
    if server:
        cmd += servers.java_join_args(server[0], server[1], base_mc_version(cfg["version"]))
    return cmd


# --------------------------------------------------------------------------
#  Версії модів, скіни, завантажувачі (логіка)
# --------------------------------------------------------------------------

def base_mc_version(version_id: str) -> str:
    """'1.12.2-forge-14.23.5.2860' -> '1.12.2'; також Fabric, Quilt і NeoForge."""
    return java_ext.base_version(version_id, default_game_dir())


def _mc_parts(version_id: str) -> tuple[int, int]:
    m = re.match(r"1\.(\d+)(?:\.(\d+))?", base_mc_version(version_id))
    if not m:
        return 99, 0  # снапшоти й нові схеми версій вважаємо найновішими
    return int(m.group(1)), int(m.group(2) or 0)


def pack_format_for(version_id: str) -> int:
    """Номер формату ресурспака для версії гри (для 1.21+ - приблизно)."""
    minor, patch = _mc_parts(version_id)
    if minor <= 8:
        return 1
    if minor <= 10:
        return 2
    if minor <= 12:
        return 3
    if minor <= 14:
        return 4
    if minor == 15:
        return 5
    if minor == 16:
        return 6 if patch >= 2 else 5
    if minor == 17:
        return 7
    if minor == 18:
        return 8
    if minor == 19:
        return 13 if patch >= 4 else (12 if patch == 3 else 9)
    if minor == 20:
        if patch <= 1:
            return 15
        if patch == 2:
            return 18
        return 22 if patch <= 4 else 32
    return 34


def minor_version(version_id: str) -> int:
    return _mc_parts(version_id)[0]


def validate_skin(path: str) -> str | None:
    """Повертає текст помилки або None, якщо файл схожий на скін (PNG 64x64 або 64x32)."""
    try:
        with open(path, "rb") as f:
            head = f.read(24)
    except OSError:
        return t("Не вдалося відкрити файл.")
    if head[:8] != b"\x89PNG\r\n\x1a\n":
        return t("Це не PNG-файл.")
    width, height = struct.unpack(">II", head[16:24])
    if (width, height) not in ((64, 64), (64, 32)):
        return t("Скін має бути 64x64 (або 64x32), а тут {width}x{height}.", width=width, height=height)
    return None


def skin_model_for_nick(name: str) -> str:
    """
    Яку модель рук (classic = Steve, slim = Alex) гра показує за замовчуванням
    для офлайн-ніку (правило версій до 1.19). Підбирайте скін під цей тип.
    """
    u = uuid.UUID(offline_uuid(name)).int
    msb, lsb = u >> 64, u & ((1 << 64) - 1)
    hilo = msb ^ lsb
    java_hash = ((hilo >> 32) & 0xFFFFFFFF) ^ (hilo & 0xFFFFFFFF)
    return "slim" if java_hash & 1 else "classic"


SKIN_PACK_NAME = "launcher_skin.zip"
_DEFAULT_SKIN_NAMES = ["alex", "ari", "efe", "kai", "makena", "noor", "steve", "sunny", "zuri"]


def build_skin_pack(skin_png: str, version_id: str) -> Path:
    """
    Робить ресурспак, який підміняє стандартні скіни (Steve/Alex) вашим PNG.
    В офлайн-режимі гравець завжди має стандартний скін, тож підміна працює.
    Скін бачите лише ви - інші гравці побачать стандартний.
    """
    data = Path(skin_png).read_bytes()
    packs_dir = default_game_dir() / "resourcepacks"
    packs_dir.mkdir(parents=True, exist_ok=True)
    out = packs_dir / SKIN_PACK_NAME
    fmt = java_ext.resource_pack_version(version_id, default_game_dir()) or pack_format_for(version_id)
    meta = {"pack": {"pack_format": fmt, "description": "Launcher skin"}}
    if fmt >= 65:  # з 1.21.9 гра очікує діапазон форматів
        meta["pack"].update(min_format=fmt, max_format=fmt)
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("pack.mcmeta", json.dumps(meta))
        for name in ("steve", "alex"):  # версії до 1.19.2
            z.writestr(f"assets/minecraft/textures/entity/{name}.png", data)
        for name in _DEFAULT_SKIN_NAMES:  # 1.19.3 і новіші
            for kind in ("wide", "slim"):
                z.writestr(f"assets/minecraft/textures/entity/player/{kind}/{name}.png", data)
    return out


def set_skin_pack_enabled(version_id: str, enable: bool) -> None:
    """Вмикає/вимикає ресурспак зі скіном у options.txt."""
    options = default_game_dir() / "options.txt"
    lines: list[str] = []
    if options.is_file():
        lines = options.read_text(encoding="utf-8", errors="replace").splitlines()
    elif not enable:
        return

    new_style = minor_version(version_id) >= 13
    entry = f"file/{SKIN_PACK_NAME}" if new_style else SKIN_PACK_NAME

    found = False
    for i, line in enumerate(lines):
        if line.startswith("resourcePacks:"):
            try:
                packs = json.loads(line[len("resourcePacks:"):])
            except json.JSONDecodeError:
                packs = []
            # прибираємо і новий, і старий запис, щоб не дублювати
            packs = [p for p in packs if p not in (SKIN_PACK_NAME, f"file/{SKIN_PACK_NAME}")]
            if enable:
                packs.append(entry)
            lines[i] = "resourcePacks:" + json.dumps(packs, separators=(",", ":"))
            found = True
    if not found and enable:
        packs = (["vanilla"] if new_style else []) + [entry]
        lines.append("resourcePacks:" + json.dumps(packs, separators=(",", ":")))

    options.parent.mkdir(parents=True, exist_ok=True)
    options.write_text("\n".join(lines) + "\n", encoding="utf-8")


def apply_skin(cfg: dict) -> None:
    """Перед запуском: збирає ресурспак зі скіном і вмикає його (або вимикає, якщо скіна нема)."""
    skin = cfg.get("skin_path", "")
    if skin and Path(skin).is_file():
        build_skin_pack(skin, cfg["version"])
        set_skin_pack_enabled(cfg["version"], True)
    else:
        set_skin_pack_enabled(cfg["version"], False)


# ---------------- оптимізація з відкатом ----------------

OPT_LEVELS = {"max": "Слабкий ПК", "balanced": "Збалансований", "high": "Потужний ПК"}
def opt_backup() -> Path:
    return default_game_dir() / "optimizer_backup.json"



_BACKUP_CFG_KEYS = ("jvm_profile", "high_priority", "close_on_launch", "opt_level")


def perf_options(version_id: str, level: str = "max") -> dict:
    """Значення для options.txt, що додають FPS. Ключі підібрані під покоління версій."""
    minor = minor_version(version_id)
    if level == "high":
        opts = {"renderDistance": "16", "particles": "0", "enableVsync": "true",
                "entityShadows": "true", "mipmapLevels": "4"}
        if minor <= 12:
            opts["ao"] = "2"
        if minor <= 15:
            opts["fancyGraphics"] = "true"
        else:
            opts["graphicsMode"] = "1"
        if minor >= 18:
            opts["simulationDistance"] = "12"
        return opts
    mx = level == "max"
    opts = {
        "renderDistance": "4" if mx else "6",
        "particles": "2" if mx else "1",
        "enableVsync": "false",
        "entityShadows": "false",
        "mipmapLevels": "0" if mx else "1",
        "snooperEnabled": "false",
    }
    if minor <= 12:
        opts["ao"] = "0"
    if minor <= 15:
        opts["fancyGraphics"] = "false"
        opts["useVbo"] = "true"
    else:
        opts["graphicsMode"] = "0"
        opts["biomeBlendRadius"] = "0"
    if minor <= 8:
        opts["clouds"] = "false"
    if minor >= 16 and mx:
        opts["entityDistanceScaling"] = "0.5"
    if minor >= 18:
        opts["simulationDistance"] = "5" if mx else "8"
    return opts


def write_options(opts: dict) -> None:
    """Оновлює (або додає) ключі в options.txt, решту налаштувань не чіпає."""
    path = default_game_dir() / "options.txt"
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines() if path.is_file() else []
    done = set()
    for i, line in enumerate(lines):
        key = line.split(":", 1)[0]
        if key in opts:
            lines[i] = f"{key}:{opts[key]}"
            done.add(key)
    lines += [f"{k}:{v}" for k, v in opts.items() if k not in done]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def optimization_backup_exists() -> bool:
    return opt_backup().is_file()


def apply_optimization(cfg: dict, version_id: str, level: str) -> dict:
    """
    Застосовує оптимізацію. Перед першою зміною робить резервну копію options.txt і
    налаштувань лаунчера (повторне застосування копію не перезаписує - відкат завжди
    повертає до стану ДО оптимізації). Повертає зміни для налаштувань лаунчера.
    """
    options = default_game_dir() / "options.txt"
    if not opt_backup().is_file():
        data = {
            "options_txt": options.read_text(encoding="utf-8", errors="replace") if options.is_file() else None,
            "cfg": {k: cfg.get(k) for k in _BACKUP_CFG_KEYS},
        }
        opt_backup().parent.mkdir(parents=True, exist_ok=True)
        opt_backup().write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
    write_options(perf_options(version_id, level))
    return {
        "jvm_profile": {"max": "max", "balanced": "low", "high": "standard"}[level],
        "high_priority": level == "max",
        "close_on_launch": True,
        "opt_level": level,
    }


def restore_optimization() -> dict | None:
    """Повертає options.txt і налаштування лаунчера до стану до оптимізації. None - копії нема."""
    if not opt_backup().is_file():
        return None
    data = json.loads(opt_backup().read_text(encoding="utf-8"))
    options = default_game_dir() / "options.txt"
    if data.get("options_txt") is None:
        if options.is_file():
            options.unlink()
    else:
        options.write_text(data["options_txt"], encoding="utf-8")
    opt_backup().unlink()
    saved = data.get("cfg", {})
    return {k: v for k, v in saved.items() if v is not None} | {"opt_level": ""}


def top_memory_processes(n: int = 8) -> list[tuple[str, float]]:
    """Програми, що найбільше їдять пам'ять (назва, МБ). Лише перегляд - нічого не закриває."""
    totals: dict[str, float] = {}
    try:
        if sys.platform.startswith("win"):
            out = subprocess.check_output(
                ["tasklist", "/fo", "csv", "/nh"], text=True, errors="replace", creationflags=0x08000000,
            )
            for row in csv.reader(out.splitlines()):
                if len(row) >= 5:
                    digits = re.sub(r"\D", "", row[4])  # "123 456 K" -> 123456
                    if digits:
                        totals[row[0]] = totals.get(row[0], 0.0) + int(digits) / 1024
        else:
            out = subprocess.check_output(["ps", "-eo", "comm=,rss="], text=True, errors="replace")
            for line in out.splitlines():
                parts = line.rsplit(None, 1)
                if len(parts) == 2 and parts[1].isdigit():
                    totals[parts[0]] = totals.get(parts[0], 0.0) + int(parts[1]) / 1024
    except Exception:
        return []
    return sorted(totals.items(), key=lambda kv: -kv[1])[:n]


def find_java(mc_version: str, cfg: dict) -> str | None:
    """Java для інсталятора модів: ваша, або та, що лаунчер завантажив разом із грою."""
    if cfg.get("java_path"):
        return cfg["java_path"]
    game_dir = str(default_game_dir())
    try:
        info = mll.runtime.get_version_runtime_information(mc_version, game_dir)
        if info:
            return mll.runtime.get_executable_path(info["name"], game_dir)
    except Exception:
        pass
    return None  # бібліотека візьме java з PATH


def install_loader(loader_id: str, mc_version: str, cfg: dict, callback: dict) -> str:
    """Встановлює Forge (або інший завантажувач) для версії гри. Повертає id встановленої версії."""
    game_dir = str(default_game_dir())
    loader = mll.mod_loader.get_mod_loader(loader_id)
    if not loader.is_minecraft_version_supported(mc_version):
        raise ValueError(t("{name} не підтримує версію {version}.", name=loader.get_name(), version=mc_version))
    # Спершу ваніль (разом із Java), щоб інсталятор мав чим працювати
    mll.install.install_minecraft_version(mc_version, game_dir, callback=callback)
    return loader.install(mc_version, game_dir, callback=callback, java=find_java(mc_version, cfg))


# --------------------------------------------------------------------------
#  Оформлення: палітри, фони, іконки, малювання (потрібен Pillow)
# --------------------------------------------------------------------------

import itertools
import random

try:
    from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageTk
    PIL_OK = True
    _RES = getattr(Image, "Resampling", Image)
except ImportError:  # повідомимо користувача при запуску вікна
    PIL_OK = False

UI_FONT = "Segoe UI" if sys.platform.startswith("win") else "TkDefaultFont"


def hex_rgb(color: str) -> tuple[int, int, int]:
    return int(color[1:3], 16), int(color[3:5], 16), int(color[5:7], 16)


def lerp_color(c1: str, c2: str, t: float) -> str:
    a, b = hex_rgb(c1), hex_rgb(c2)
    return "#%02x%02x%02x" % tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))


def lerp_rgba(a: tuple, b: tuple, t: float) -> tuple:
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(4))


def lighten(c: tuple, k: int = 34) -> tuple:
    return tuple(min(255, v + k) for v in c[:3]) + (c[3],)


def gradient_colors(stops: list, steps: int) -> list:
    """Плавний перехід між кількома кольорами (hex): steps відтінків."""
    out, segs = [], len(stops) - 1
    for i in range(steps):
        pos = i / max(1, steps - 1) * segs
        k = min(int(pos), segs - 1)
        out.append(lerp_color(stops[k], stops[k + 1], pos - k))
    return out


# ---------------- палітри трьох тем ----------------

def _styles(fg, muted, accent, accent2, accent_fg, glow, glow_a, glow_h, sec, sec_b, bevel=False, acc_border=None):
    """Стилі кнопок: основна (primary), вторинна, прозора (ghost), вимкнена."""
    sec_h = lighten(sec, 40) if sec[3] > 120 else (255, 255, 255, min(255, sec[3] + 34))
    return {
        "primary": dict(fill=accent, fill2=accent2, hfill=lighten(accent), hfill2=lighten(accent2),
                        border=acc_border, hborder=acc_border, text=accent_fg,
                        glow=glow, glow_a=glow_a, glow_h=glow_h, bevel=bevel),
        "secondary": dict(fill=sec, fill2=None, hfill=sec_h, hfill2=None, border=sec_b, hborder=lighten(sec_b, 70),
                          text=fg, glow=glow, glow_a=0.0, glow_h=glow_h * 0.45, bevel=bevel),
        "ghost": dict(fill=(255, 255, 255, 0), fill2=None, hfill=(255, 255, 255, 30), hfill2=None,
                      border=None, hborder=None, text=fg, glow=None, glow_a=0.0, glow_h=0.0, bevel=False),
        "disabled": dict(fill=(255, 255, 255, 20), fill2=None, hfill=(255, 255, 255, 20), hfill2=None,
                         border=None, hborder=None, text=muted, glow=None, glow_a=0.0, glow_h=0.0, bevel=False),
    }


THEMES = {
    "winter": dict(
        name="Зима", sub="Сніг і крижаний блиск", icon="snow", scene="winter",
        fg="#eaf6ff", muted="#9dc2e0", accent="#62c8ff", accent_fg="#04203a", field="#15305a",
        ok="#6ee7b7", warn="#fcd34d", err="#fca5a5",
        card=(255, 255, 255, 20), card_border=(170, 215, 255, 60), track=(255, 255, 255, 40),
        nav_active=(98, 200, 255, 58), nav_border=(140, 210, 255, 160), logo=("#62c8ff", "#3484f0"),
        panel=dict(blur=8, tint=(6, 18, 40), tint_a=0.60, border=(160, 214, 255, 150), gloss=0.08, shadow=0.50),
        btn=_styles("#eaf6ff", "#7f9fbd", (98, 200, 255, 255), (52, 132, 240, 255), "#04203a",
                    (98, 200, 255), 0.30, 0.80, (255, 255, 255, 30), (170, 215, 255, 95), acc_border=(200, 236, 255, 200)),
    ),
    "glass": dict(
        name="Рідке скло", sub="Прозорі панелі, розмиття", icon="gem", scene="glass",
        fg="#ffffff", muted="#e2d9ff", accent="#ffffff", accent_fg="#2b1d70", field="#5a4bb0",
        ok="#86efac", warn="#fde68a", err="#fecaca",
        card=(255, 255, 255, 26), card_border=(255, 255, 255, 80), track=(255, 255, 255, 55),
        nav_active=(255, 255, 255, 55), nav_border=(255, 255, 255, 150), logo=("#c4b5fd", "#8b5cf6"),
        panel=dict(blur=26, tint=(110, 90, 210), tint_a=0.30, border=(255, 255, 255, 160), gloss=0.20, shadow=0.40),
        btn=_styles("#ffffff", "#cfc4f5", (255, 255, 255, 245), (214, 200, 255, 245), "#2b1d70",
                    (190, 170, 255), 0.30, 0.65, (255, 255, 255, 38), (255, 255, 255, 120), acc_border=(255, 255, 255, 255)),
    ),
    "classic": dict(
        name="Класичний", sub="Зелений, коричневий, простий", icon="block", scene="classic",
        fg="#f1ecde", muted="#b3a98f", accent="#5fb83a", accent_fg="#0d1a06", field="#1c1812",
        ok="#86d65a", warn="#f2c14e", err="#f08a7a",
        card=(0, 0, 0, 70), card_border=(0, 0, 0, 100), track=(0, 0, 0, 110),
        nav_active=(95, 184, 58, 70), nav_border=(95, 184, 58, 190), logo=("#5fb83a", "#3e8a28"),
        panel=dict(blur=0, tint=(26, 21, 14), tint_a=0.88, border=(78, 60, 38, 255), gloss=0.0, shadow=0.25),
        btn=_styles("#f1ecde", "#8d856f", (95, 184, 58, 255), (62, 138, 40, 255), "#0d1a06",
                    None, 0.0, 0.0, (92, 70, 46, 255), (36, 28, 18, 255), bevel=True, acc_border=(24, 56, 12, 255)),
    ),
    "aero": dict(
        name="Аеро", sub="Скляні панелі, як у Windows 7", icon="window", scene="aero",
        fg="#ffffff", muted="#cfe6fa", accent="#56b8ff", accent_fg="#ffffff", field="#1b5390",
        ok="#9af0b8", warn="#ffe08a", err="#ffb4b4",
        card=(255, 255, 255, 30), card_border=(255, 255, 255, 95), track=(255, 255, 255, 60),
        nav_active=(120, 200, 255, 72), nav_border=(200, 235, 255, 210), logo=("#7fd0ff", "#2a8be0"),
        panel=dict(blur=22, tint=(24, 86, 150), tint_a=0.40, border=(255, 255, 255, 200), gloss=0.34, shadow=0.45),
        btn=_styles("#ffffff", "#b8d6f0", (86, 184, 255, 255), (28, 120, 210, 255), "#ffffff",
                    (110, 200, 255), 0.35, 0.80, (255, 255, 255, 44), (255, 255, 255, 135), acc_border=(214, 240, 255, 255)),
    ),
    "autumn": dict(
        name="Осінь", sub="Теплий вечір і падаюче листя", icon="leaf", scene="autumn",
        fg="#fff4e6", muted="#e0c3a3", accent="#ff9a3c", accent_fg="#2a1204", field="#3a2212",
        ok="#b4e68a", warn="#ffd166", err="#ffb0a8",
        card=(255, 220, 180, 24), card_border=(255, 190, 120, 75), track=(255, 220, 180, 48),
        nav_active=(255, 150, 60, 62), nav_border=(255, 175, 100, 175), logo=("#ff9a3c", "#d9531e"),
        panel=dict(blur=10, tint=(44, 22, 10), tint_a=0.62, border=(255, 170, 90, 150), gloss=0.06, shadow=0.50),
        btn=_styles("#fff4e6", "#c2a283", (255, 154, 60, 255), (217, 83, 30, 255), "#2a1204",
                    (255, 140, 60), 0.30, 0.80, (255, 220, 180, 32), (255, 190, 120, 105), acc_border=(255, 218, 176, 215)),
    ),
    "minecraft": dict(
        name="Майнкрафт", sub="Фон із меню вибраної версії гри", icon="image", scene="classic",
        fg="#ffffff", muted="#c4c4c4", accent="#7ccf4b", accent_fg="#10200a", field="#2b2b2b",
        ok="#86d65a", warn="#ffd54a", err="#ff8a80",
        card=(0, 0, 0, 100), card_border=(255, 255, 255, 50), track=(0, 0, 0, 125),
        nav_active=(124, 207, 75, 72), nav_border=(124, 207, 75, 195), logo=("#7ccf4b", "#4a9a2e"),
        panel=dict(blur=12, tint=(14, 14, 18), tint_a=0.62, border=(255, 255, 255, 80), gloss=0.0, shadow=0.50),
        btn=_styles("#ffffff", "#a6a6a6", (124, 207, 75, 255), (74, 154, 46, 255), "#10200a",
                    None, 0.0, 0.0, (112, 112, 112, 255), (34, 34, 34, 255), bevel=True, acc_border=(24, 56, 12, 255)),
    ),
}
DEFAULT_THEME = "winter"


# ---------------- процедурні фони ----------------

def sky_gradient(w: int, h: int, stops: list):
    strip = Image.new("RGB", (1, h))
    strip.putdata([hex_rgb(c) for c in gradient_colors(stops, h)])
    return strip.resize((w, h))


def _tile(d, rng, x, y, t, color, shade=True):
    """Один «блок» з легким шумом кольору та тінню по краях."""
    j = rng.randint(-7, 7)
    col = tuple(max(0, min(255, v + j)) for v in color)
    d.rectangle([x, y, x + t - 1, y + t - 1], fill=col)
    if shade:
        d.line([x, y + t - 1, x + t - 1, y + t - 1], fill=tuple(max(0, v - 26) for v in col))
        d.line([x + t - 1, y, x + t - 1, y + t - 1], fill=tuple(max(0, v - 14) for v in col))


def _hills(d, rng, w, h, t, base_y, amp, top, body, deep):
    """Шар блокових пагорбів. Повертає висоти стовпців (для дерев)."""
    cols, k, ys = w // t + 2, 0, []
    for i in range(cols):
        k = max(-amp, min(amp, k + rng.choice((-1, 0, 0, 0, 1))))
        y = int(base_y + k * t)
        ys.append(y)
        x = i * t
        _tile(d, rng, x, y, t, top)
        for r in (1, 2):
            _tile(d, rng, x, y + r * t, t, body)
        if y + 3 * t < h:
            d.rectangle([x, y + 3 * t, x + t - 1, h], fill=deep)
    return ys


def _tree(d, rng, x, ground, t, winter):
    """Блокове дерево: ялина зі снігом (зима) або дуб (клас.)."""
    if winter:
        trunk, leaf, snow = (96, 72, 48), (28, 78, 58), (240, 247, 252)
        for r in (1, 2):
            _tile(d, rng, x, ground - r * t, t, trunk)
        rows = [(5, 3), (3, 4), (1, 5)]  # (ширина в блоках, рівень знизу)
        for width, lvl in rows:
            for c in range(width):
                bx = x + (c - width // 2) * t
                by = ground - (lvl) * t
                _tile(d, rng, bx, by, t, snow if (lvl == 5 or c in (0, width - 1) and rng.random() < .5) else leaf)
    else:
        trunk, leaf = (110, 78, 44), (58, 138, 46)
        for r in range(1, 4):
            _tile(d, rng, x, ground - r * t, t, trunk)
        for rr_, width in ((4, 5), (5, 5), (6, 3)):
            for c in range(width):
                _tile(d, rng, x + (c - width // 2) * t, ground - rr_ * t, t, leaf)


def voxel_scene(kind: str, w: int, h: int):
    """
    Оригінальний блоковий пейзаж (малюється кодом, без чужих текстур):
    зимовий нічний або класичний денний. Однакова сцена при тих самих розмірах.
    """
    winter = kind == "winter"
    rng = random.Random(42 if winter else 7)
    t = max(12, h // 32)
    img = sky_gradient(w, h, ["#0a1430", "#1b3a68", "#5b8fbd", "#b6d9ee"] if winter
                       else ["#4f9fe8", "#8fcbf5", "#d6eeff"])
    d = ImageDraw.Draw(img)

    if winter:  # зорі
        for _ in range(int(w * h / 9000)):
            x, y = rng.randint(0, w), rng.randint(0, int(h * 0.45))
            c = rng.choice(((255, 255, 255), (200, 225, 255), (160, 195, 240)))
            d.rectangle([x, y, x + 1, y + 1], fill=c)

    # місяць / сонце з м'яким сяйвом
    cx, cy, s = int(w * 0.78), int(h * 0.15), int(t * 2.6)
    halo = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    ImageDraw.Draw(halo).ellipse([cx - s * 2, cy - s * 2, cx + s * 3, cy + s * 3],
                                 fill=(190, 215, 255, 90) if winter else (255, 240, 170, 120))
    halo = halo.filter(ImageFilter.GaussianBlur(t * 1.8))
    img.paste(halo.convert("RGB"), (0, 0), halo.getchannel("A"))
    d = ImageDraw.Draw(img)
    d.rectangle([cx, cy, cx + s, cy + s], fill=(232, 240, 255) if winter else (255, 232, 110))
    if winter:
        d.rectangle([cx + s // 4, cy + s // 4, cx + s // 2, cy + s // 2], fill=(205, 218, 240))

    # хмари
    cl = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    cd = ImageDraw.Draw(cl)
    for _ in range(4 if not winter else 3):
        x, y = rng.randint(0, w), rng.randint(int(h * 0.08), int(h * 0.30))
        for row in range(2):
            for c in range(rng.randint(3, 6)):
                cd.rectangle([x + c * t + row * t // 2, y + row * t, x + (c + 1) * t + row * t // 2 - 1, y + (row + 1) * t - 1],
                             fill=(255, 255, 255, 190) if not winter else (150, 180, 220, 80))
    img.paste(cl.convert("RGB"), (0, 0), cl.getchannel("A"))
    d = ImageDraw.Draw(img)

    if winter:
        layers = [(0.58, 4, (132, 165, 200), (108, 140, 178), (88, 118, 152)),
                  (0.69, 3, (222, 237, 248), (176, 205, 228), (130, 160, 190)),
                  (0.81, 2, (255, 255, 255), (118, 96, 72), (78, 62, 46))]
    else:
        layers = [(0.58, 4, (112, 168, 120), (92, 148, 104), (74, 124, 88)),
                  (0.69, 3, (84, 160, 64), (122, 90, 58), (92, 66, 42)),
                  (0.81, 2, (96, 188, 58), (138, 96, 58), (108, 108, 108))]
    ys = []
    for ratio, amp, top, body, deep in layers:
        ys = _hills(d, rng, w, h, t, int(h * ratio), amp, top, body, deep)
    for i in range(3, len(ys) - 3, 1):  # дерева на ближньому шарі
        if rng.random() < 0.13:
            _tree(d, rng, i * t, ys[i], t, winter)
    return img


_AUTUMN_LEAVES = ((218, 98, 34), (236, 146, 42), (190, 62, 38), (238, 190, 60))


def _autumn_tree(d, rng, x, ground, t):
    for r in range(1, 4):
        _tile(d, rng, x, ground - r * t, t, (104, 74, 46))
    for rr_, width in ((4, 5), (5, 5), (6, 3)):
        for c in range(width):
            _tile(d, rng, x + (c - width // 2) * t, ground - rr_ * t, t, rng.choice(_AUTUMN_LEAVES))


def autumn_scene(w: int, h: int):
    """Фон теми «Осінь»: вечірнє небо, низьке сонце, блокові пагорби з помаранчевим листям. Малюється кодом."""
    rng = random.Random(11)
    u = max(12, h // 32)
    img = sky_gradient(w, h, ["#2c1d46", "#9b4566", "#ee8a4c", "#ffd08e"])
    d = ImageDraw.Draw(img)
    for _ in range(int(w * h / 14000)):
        x, y = rng.randint(0, w), rng.randint(0, int(h * 0.22))
        d.rectangle([x, y, x + 1, y + 1], fill=(255, 235, 220))
    cx, cy, s = int(w * 0.30), int(h * 0.36), int(u * 3)
    halo = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    ImageDraw.Draw(halo).ellipse([cx - s * 2, cy - s * 2, cx + s * 3, cy + s * 3], fill=(255, 190, 110, 130))
    halo = halo.filter(ImageFilter.GaussianBlur(u * 2.2))
    img.paste(halo.convert("RGB"), (0, 0), halo.getchannel("A"))
    d = ImageDraw.Draw(img)
    d.rectangle([cx, cy, cx + s, cy + s], fill=(255, 226, 150))
    cl = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    cd = ImageDraw.Draw(cl)
    for _ in range(4):
        x, y = rng.randint(0, w), rng.randint(int(h * 0.10), int(h * 0.30))
        for row in range(2):
            for c in range(rng.randint(3, 6)):
                cd.rectangle([x + c * u + row * u // 2, y + row * u, x + (c + 1) * u + row * u // 2 - 1, y + (row + 1) * u - 1],
                             fill=(255, 196, 160, 120))
    img.paste(cl.convert("RGB"), (0, 0), cl.getchannel("A"))
    d = ImageDraw.Draw(img)
    layers = [(0.58, 4, (150, 86, 64), (120, 66, 52), (92, 54, 44)),
              (0.69, 3, (214, 120, 40), (130, 84, 50), (96, 66, 44)),
              (0.81, 2, (200, 92, 32), (126, 86, 52), (104, 104, 104))]
    ys = []
    for ratio, amp, top, body, deep in layers:
        ys = _hills(d, rng, w, h, u, int(h * ratio), amp, top, body, deep)
    for i in range(3, len(ys) - 3):
        if rng.random() < 0.14:
            _autumn_tree(d, rng, i * u, ys[i], u)
    return img


def aero_scene(w: int, h: int):
    """Фон теми «Аеро»: синьо-блакитний градієнт, м'які світлі плями та діагональні промені, як у Windows 7."""
    base = sky_gradient(w, h, ["#06316b", "#1769c4", "#3fa6e8", "#9fdcf6"])
    sw, sh = max(8, w // 4), max(8, h // 4)
    layer = Image.new("RGBA", (sw, sh), (0, 0, 0, 0))
    ld = ImageDraw.Draw(layer)
    for fx, fy, fr, col in ((0.18, 0.25, 0.30, (120, 225, 255, 190)), (0.82, 0.18, 0.34, (255, 255, 255, 120)),
                            (0.60, 0.85, 0.40, (60, 200, 190, 170)), (0.35, 0.70, 0.22, (140, 170, 255, 150))):
        r = fr * min(sw, sh) * 1.3
        ld.ellipse([fx * sw - r, fy * sh - r, fx * sw + r, fy * sh + r], fill=col)
    layer = layer.filter(ImageFilter.GaussianBlur(max(4, sw // 9))).resize((w, h), _RES.BILINEAR)
    base.paste(layer.convert("RGB"), (0, 0), layer.getchannel("A"))
    rays = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rays)
    for x0, wd, a in ((0.05, 0.10, 34), (0.30, 0.05, 24), (0.52, 0.14, 30), (0.78, 0.07, 26)):
        xa, xb, run = int(w * x0), int(w * (x0 + wd)), int(w * 0.45)
        rd.polygon([(xa, 0), (xb, 0), (xb - run, h), (xa - run, h)], fill=(255, 255, 255, a))
    rays = rays.filter(ImageFilter.GaussianBlur(max(3, w // 90)))
    base.paste(rays.convert("RGB"), (0, 0), rays.getchannel("A"))
    return base


def glass_scene(w: int, h: int):
    """Фон теми «Рідке скло»: глибокий градієнт з м'якими кольоровими плямами."""
    base = sky_gradient(w, h, ["#1a0f3d", "#4b2fb8", "#b455d6", "#ff8bb8"])
    sw, sh = max(8, w // 4), max(8, h // 4)
    layer = Image.new("RGBA", (sw, sh), (0, 0, 0, 0))
    ld = ImageDraw.Draw(layer)
    for fx, fy, fr, col in ((0.12, 0.18, 0.34, (255, 120, 200, 215)), (0.88, 0.30, 0.38, (80, 205, 255, 200)),
                            (0.55, 0.92, 0.42, (255, 185, 110, 200)), (0.40, 0.35, 0.20, (130, 100, 255, 170))):
        r = fr * min(sw, sh) * 1.3
        ld.ellipse([fx * sw - r, fy * sh - r, fx * sw + r, fy * sh + r], fill=col)
    layer = layer.filter(ImageFilter.GaussianBlur(max(4, sw // 9))).resize((w, h), _RES.BILINEAR)
    base.paste(layer.convert("RGB"), (0, 0), layer.getchannel("A"))
    return base


def cover_image(path: str, w: int, h: int):
    """Власний фон: масштабуємо так, щоб покрити вікно, обрізаємо по центру."""
    im = Image.open(path).convert("RGB")
    k = max(w / im.width, h / im.height)
    im = im.resize((max(w, round(im.width * k)), max(h, round(im.height * k))), _RES.LANCZOS)
    x, y = (im.width - w) // 2, (im.height - h) // 2
    return im.crop((x, y, x + w, y + h))


# ---------------- заокруглені форми, панелі ----------------

def _rr_mask(w: int, h: int, r: int, s: int = 3):
    m = Image.new("L", (w * s, h * s), 0)
    ImageDraw.Draw(m).rounded_rectangle([0, 0, w * s - 1, h * s - 1], radius=r * s, fill=255)
    return m.resize((w, h), _RES.LANCZOS)


def rr_image(w, h, r, fill, fill2=None, border=None, bw=1, glow=None, glow_a=0.0, glow_r=10, bevel=False, pad=0):
    """Згладжений заокруглений прямокутник: заливка/градієнт, рамка, світіння, фаска."""
    W, H = w + 2 * pad, h + 2 * pad
    out = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    if glow and glow_a > 0.01:
        g = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        ImageDraw.Draw(g).rounded_rectangle([pad, pad, pad + w - 1, pad + h - 1], radius=r,
                                            fill=tuple(glow) + (int(255 * glow_a),))
        out = Image.alpha_composite(out, g.filter(ImageFilter.GaussianBlur(glow_r)))
    mask = _rr_mask(w, h, r)
    if fill2:
        strip = Image.new("RGBA", (1, h))
        strip.putdata([lerp_rgba(fill, fill2, y / max(1, h - 1)) for y in range(h)])
        layer = strip.resize((w, h))
    else:
        layer = Image.new("RGBA", (w, h), fill)
    layer.putalpha(ImageChops.multiply(layer.getchannel("A"), mask))
    shape = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    shape.paste(layer, (pad, pad))
    out = Image.alpha_composite(out, shape)
    if bevel:
        hl = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        hd = ImageDraw.Draw(hl)
        hd.rectangle([0, 0, w - 1, 1], fill=(255, 255, 255, 80))
        hd.rectangle([0, 0, 1, h - 1], fill=(255, 255, 255, 45))
        hd.rectangle([0, h - 2, w - 1, h - 1], fill=(0, 0, 0, 100))
        hd.rectangle([w - 2, 0, w - 1, h - 1], fill=(0, 0, 0, 70))
        hl.putalpha(ImageChops.multiply(hl.getchannel("A"), mask))
        out.alpha_composite(hl, (pad, pad))
    if border:
        s = 3
        big = Image.new("RGBA", (w * s, h * s), (0, 0, 0, 0))
        ImageDraw.Draw(big).rounded_rectangle([0, 0, w * s - 1, h * s - 1], radius=r * s, outline=tuple(border), width=bw * s)
        out.alpha_composite(big.resize((w, h), _RES.LANCZOS), (pad, pad))
    return out


def bake_panels(base, rects: list, spec: dict, r: int = 20):
    """
    Вмонтовує великі панелі у фон: тінь, розмиття фону під панеллю (ефект скла),
    тонування, відблиск зверху й тонка світла рамка.
    """
    img = base.copy()
    for (x1, y1, x2, y2) in rects:
        w, h = x2 - x1, y2 - y1
        if w < 40 or h < 40:
            continue
        if spec["shadow"]:
            pad = 32
            sh = Image.new("RGBA", (w + 2 * pad, h + 2 * pad), (0, 0, 0, 0))
            ImageDraw.Draw(sh).rounded_rectangle([pad, pad + 8, pad + w, pad + h + 8], radius=r,
                                                 fill=(0, 0, 0, int(255 * spec["shadow"])))
            sh = sh.filter(ImageFilter.GaussianBlur(14))
            img.paste(sh.convert("RGB"), (x1 - pad, y1 - pad), sh.getchannel("A"))
        region = img.crop((x1, y1, x2, y2))
        if spec["blur"]:  # швидке розмиття: зменшити, розмити, збільшити
            small = region.resize((max(2, w // 4), max(2, h // 4)), _RES.BILINEAR)
            small = small.filter(ImageFilter.GaussianBlur(spec["blur"] / 4))
            region = small.resize((w, h), _RES.BILINEAR)
        region = Image.blend(region, Image.new("RGB", (w, h), spec["tint"]), spec["tint_a"])
        if spec["gloss"]:
            gl = Image.linear_gradient("L").transpose(Image.FLIP_TOP_BOTTOM).resize((w, max(2, int(h * 0.5))))
            gl = gl.point(lambda p: int(p * spec["gloss"]))
            region.paste((255, 255, 255), (0, 0), gl)
        s = 3
        big = Image.new("RGBA", (w * s, h * s), (0, 0, 0, 0))
        ImageDraw.Draw(big).rounded_rectangle([0, 0, w * s - 1, h * s - 1], radius=r * s,
                                              outline=tuple(spec["border"]), width=2 * s)
        bl = big.resize((w, h), _RES.LANCZOS)
        region.paste(bl.convert("RGB"), (0, 0), bl.getchannel("A"))
        img.paste(region, (x1, y1), _rr_mask(w, h, r))
    return img


def snow_caps(img, rects: list) -> None:
    """Зимовий декор: сніг і бурульки на верхньому краї панелей."""
    d = ImageDraw.Draw(img)
    rng = random.Random(3)
    for x1, y1, x2, _y2 in rects:
        for x in range(x1 + 16, x2 - 22, 8):
            d.rectangle([x, y1 - 4 - rng.choice((0, 0, 2, 4)), x + 7, y1 + 1], fill=(240, 248, 255))
            if rng.random() < 0.16:
                n = rng.randint(6, 13)
                d.polygon([(x, y1 + 2), (x + 6, y1 + 2), (x + 3, y1 + 2 + n)], fill=(190, 225, 255))


# ---------------- вектор-іконки (малюються кодом, без емодзі) ----------------

def icon_image(name: str, size: int, color: str):
    """Іконка у векторній сітці 24x24, згладжена; не залежить від шрифтів і емодзі."""
    s = 8
    n = size * s
    u = n / 24.0
    col = hex_rgb(color) + (255,)
    im = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    lw = max(1, round(1.9 * u))

    def P(*pts):
        return [v * u for v in pts]

    if name == "home":
        d.line(P(3, 11.5, 12, 4, 21, 11.5), fill=col, width=lw, joint="curve")
        d.line(P(5.5, 10.5, 5.5, 20, 18.5, 20, 18.5, 10.5), fill=col, width=lw, joint="curve")
        d.line(P(10, 20, 10, 14, 14, 14, 14, 20), fill=col, width=lw, joint="curve")
    elif name == "settings":
        import math
        for k in range(8):
            a = math.radians(k * 45)
            d.line(P(12 + 7.2 * math.cos(a), 12 + 7.2 * math.sin(a), 12 + 10 * math.cos(a), 12 + 10 * math.sin(a)),
                   fill=col, width=round(3.2 * u))
        d.ellipse(P(5.2, 5.2, 18.8, 18.8), outline=col, width=lw)
        d.ellipse(P(9.2, 9.2, 14.8, 14.8), outline=col, width=lw)
    elif name == "mods":  # куб
        d.line(P(12, 2.5, 20.5, 7.2, 20.5, 16.8, 12, 21.5, 3.5, 16.8, 3.5, 7.2, 12, 2.5), fill=col, width=lw, joint="curve")
        d.line(P(3.5, 7.2, 12, 12, 20.5, 7.2), fill=col, width=lw, joint="curve")
        d.line(P(12, 12, 12, 21.5), fill=col, width=lw)
    elif name == "block":  # куб із залитою верхньою гранню
        d.polygon(P(12, 2.5, 20.5, 7.2, 12, 12, 3.5, 7.2), fill=col)
        d.line(P(20.5, 7.2, 20.5, 16.8, 12, 21.5, 3.5, 16.8, 3.5, 7.2), fill=col, width=lw, joint="curve")
        d.line(P(12, 12, 12, 21.5), fill=col, width=lw)
    elif name == "packs":
        d.rounded_rectangle(P(3.5, 4.5, 20.5, 19.5), radius=round(2.5 * u), outline=col, width=lw)
        d.ellipse(P(7, 8, 10.4, 11.4), fill=col)
        d.line(P(4.5, 17.5, 10, 12.5, 14, 16, 16.5, 13.5, 19.5, 16.5), fill=col, width=lw, joint="curve")
    elif name == "info":
        d.ellipse(P(3, 3, 21, 21), outline=col, width=lw)
        d.ellipse(P(10.8, 6.6, 13.2, 9), fill=col)
        d.line(P(12, 11, 12, 17), fill=col, width=lw)
    elif name == "play":
        d.polygon(P(8, 5, 19, 12, 8, 19), fill=col)
    elif name == "folder":
        d.line(P(3, 7.5, 9, 7.5, 11, 9.5, 21, 9.5, 21, 19, 3, 19, 3, 7.5), fill=col, width=lw, joint="curve")
    elif name == "snow":
        import math
        for k in range(3):
            a = math.radians(k * 60 + 90)
            dx, dy = math.cos(a), math.sin(a)
            d.line(P(12 - 9.5 * dx, 12 - 9.5 * dy, 12 + 9.5 * dx, 12 + 9.5 * dy), fill=col, width=lw)
            for sgn in (-1, 1):
                bx, by = 12 + sgn * 6 * dx, 12 + sgn * 6 * dy
                for side in (-1, 1):
                    a2 = a + side * math.radians(55)
                    d.line(P(bx, by, bx + sgn * 2.8 * math.cos(a2), by + sgn * 2.8 * math.sin(a2)), fill=col, width=round(1.4 * u))
    elif name == "leaf":
        d.line(P(5, 19, 8.5, 12, 13, 7.5, 19, 5, 18, 11, 14, 16, 8.5, 18.2, 5, 19), fill=col, width=lw, joint="curve")
        d.line(P(5, 19, 14, 10), fill=col, width=round(1.4 * u))
    elif name == "window":
        d.line(P(3.5, 4.5, 20.5, 4.5, 20.5, 19.5, 3.5, 19.5, 3.5, 4.5), fill=col, width=lw, joint="curve")
        d.line(P(12, 4.5, 12, 19.5), fill=col, width=round(1.4 * u))
        d.line(P(3.5, 12, 20.5, 12), fill=col, width=round(1.4 * u))
    elif name == "gem":
        d.line(P(7, 4, 17, 4, 21.5, 9.5, 12, 21, 2.5, 9.5, 7, 4), fill=col, width=lw, joint="curve")
        d.line(P(2.5, 9.5, 21.5, 9.5), fill=col, width=lw)
        d.line(P(7, 4, 10, 9.5, 12, 21), fill=col, width=round(1.4 * u))
        d.line(P(17, 4, 14, 9.5, 12, 21), fill=col, width=round(1.4 * u))
    elif name == "users":
        d.ellipse(P(7, 4, 13, 10), outline=col, width=lw)
        d.arc(P(3, 13, 17, 27), start=180, end=360, fill=col, width=lw)
        d.ellipse(P(15, 6.5, 19.5, 11), outline=col, width=lw)
        d.arc(P(14, 14, 23, 24), start=215, end=345, fill=col, width=lw)
    elif name == "check":
        d.line(P(5, 12.5, 10, 17.5, 19, 7), fill=col, width=round(2.4 * u), joint="curve")
    elif name == "undo":
        d.arc(P(5, 6, 20, 21), start=200, end=520, fill=col, width=lw)
        d.polygon(P(2.5, 9, 9.5, 8.2, 5.5, 14.2), fill=col)
    elif name == "bolt":
        d.polygon(P(13.5, 2.5, 5, 13.5, 11, 13.5, 10, 21.5, 19, 10, 13, 10), fill=col)
    elif name == "list":
        for yy in (6, 12, 18):
            d.ellipse(P(3.5, yy - 1.2, 5.9, yy + 1.2), fill=col)
            d.line(P(9, yy, 20.5, yy), fill=col, width=lw)
    elif name == "image":
        d.rounded_rectangle(P(3.5, 4.5, 20.5, 19.5), radius=round(2.5 * u), outline=col, width=lw)
        d.line(P(4.5, 17.5, 10, 12.5, 14, 16, 16.5, 13.5, 19.5, 16.5), fill=col, width=lw, joint="curve")
    return im.resize((size, size), _RES.LANCZOS)


def logo_image(size: int, c1: str, c2: str):
    """Логотип MyLauncher: градієнтний квадрат із кубом."""
    base = rr_image(size, size, size // 4, hex_rgb(c1) + (255,), fill2=hex_rgb(c2) + (255,),
                    border=(255, 255, 255, 110), pad=0)
    ic = icon_image("block", int(size * 0.62), "#ffffff")
    off = (size - ic.width) // 2
    base.alpha_composite(ic, (off, off))
    return base


# --------------------------------------------------------------------------
#  Головне вікно
# --------------------------------------------------------------------------

def run_gui(selftest: bool = False) -> None:
    import tkinter as tk
    import tkinter.font as tkfont
    from tkinter import filedialog, messagebox

    from mylauncher.ui_pages import SKIN_MODELS, PagesMixin
    from mylauncher.widgets import Dropdown, dark_titlebar, set_app_id, set_window_icon

    if not PIL_OK:
        root = tk.Tk()
        root.withdraw()
        messagebox.showerror("Потрібна бібліотека",
                             "Для нового інтерфейсу потрібен Pillow.\nВстановіть: pip install pillow\n"
                             "(або запустіть Запуск.bat)")
        return
    storage.init()  # міграція з 2.0 і читання шляху до папки гри
    set_app_id()

    def friendly_error(e: Exception, what: str) -> str:
        mod = type(e).__module__
        if isinstance(e, (ConnectionError, TimeoutError)) or mod.startswith(("requests", "urllib3")):
            return t("{what}: немає з'єднання з інтернетом або сервери недоступні. "
                     "Перевірте мережу чи антивірус/брандмауер і спробуйте ще раз.", what=what)
        return f"{what}: {e}"

    class App(PagesMixin, tk.Tk):
        PAGES = {"java": [("home", "Головна", "home"), ("mods", "Моди", "mods"), ("packs", "Ресурспаки", "packs"),
                          ("skins", "Скіни", "image"), ("servers", "Сервери", "list"),
                          ("accounts", "Акаунти", "gem"), ("friends", "Друзі", "users"),
                          ("settings", "Налаштування", "settings"), ("storage", "Сховище", "folder"), ("about", "Про програму", "info")],
                 "bedrock": [("bhome", "Головна", "home"), ("bpacks", "Пакунки", "packs"),
                             ("servers", "Сервери", "list"), ("accounts", "Акаунти", "gem"),
                             ("settings", "Налаштування", "settings"), ("storage", "Сховище", "folder"),
                             ("about", "Про програму", "info")]}
        theme_keys = tuple(THEMES)

        @property
        def game_dir(self) -> Path:
            """Завжди актуальна папка гри (змінюється при перенесенні)."""
            return default_game_dir()

        # ================================================================
        #  Ініціалізація
        # ================================================================
        def __init__(self):
            super().__init__()
            self.title("MyLauncher")
            try:
                self._icon = ImageTk.PhotoImage(Image.open(resource("assets", "icon.png")))
                self.iconphoto(True, self._icon)
                if sys.platform.startswith("win"):
                    self.iconbitmap(default=str(resource("assets", "mylauncher.ico")))
            except (OSError, tk.TclError):
                pass
            self.geometry("1080x740")
            self.minsize(1000, 720)

            self.cfg = load_config()
            if self.cfg.get("theme") not in THEMES:
                self.cfg["theme"] = DEFAULT_THEME
            self.theme_key = self.cfg["theme"]
            self.pal = THEMES[self.theme_key]
            set_language(self.cfg["language"])
            self.accounts = accounts.AccountStore(self.game_dir)
            self.server_list = servers.load(self.game_dir)
            self.friends = friends.FriendsClient(self.game_dir)
            self.server_status = ""
            self.pending_server = None
            self.login_busy = False
            self.game_proc = None
            self.game_state = friends.GameState()
            self.friend_data: dict = {}
            self.friend_error = ""
            self.friend_status = ""
            self.friend_service = None
            self.transfer_cancel = None
            self.transfer_text = ""
            self.storage_stats: dict = {}
            self.closing = False
            self.skin_yaw = 25.0
            self.bedrock_found: dict = {}
            self.bedrock_state = "checking"

            self.msgs: queue.Queue = queue.Queue()
            self.busy = False
            self.busy_msg = ""
            self.progress_value = 0.0
            self.page = "bhome" if self.cfg.get("edition") == "bedrock" else "home"
            self.log_lines: list[str] = []
            self.log_win = None
            self.log_text = None
            self.skin_hint = ""

            self._size = (0, 0)
            self._cache: dict = {}
            self._bgcache: dict = {}
            self._scenes: dict = {}
            self._strips: dict = {}      # панорами з клієнтів версій (для теми «Майнкрафт»)
            self._bg_job = None
            self._heavy_ok: set = set()  # вимогливі версії, про які вже попередили в цьому сеансі
            self._fonts: dict = {}
            self._hov: list = []
            self._n = itertools.count()
            self._anim_job = None
            self._resize_job = None
            self._snow_job = None
            self._moving_until = 0.0
            self._last_geo = None
            self._flakes: list = []
            self._bg_pil = None
            self._bg_photo = None
            self._fading = False
            self.dyn: dict = {}

            self.canvas = tk.Canvas(self, highlightthickness=0, bd=0, bg="#0b1530")
            self.canvas.pack(fill="both", expand=True)
            self.bg_item = self.canvas.create_image(0, 0, anchor="nw", tags="bg")

            self._make_vars()
            self._build_widgets()
            self._style_widgets()

            self.canvas.bind("<Configure>", self._on_resize)
            self.bind("<Configure>", self._on_window_configure, add="+")
            self.protocol("WM_DELETE_WINDOW", self._on_close)
            self.after(120, self._poll)
            self.after(600, self._tick_ram)
            self._reload_versions()
            self._refresh_lists()
            for ms in (60, 400, 1500):  # рамка та іконка застосовуються, коли вікно вже показане
                self.after(ms, self._apply_chrome)
            if self.cfg.get("edition") == "bedrock":
                self.after(300, self._detect_bedrock)
            self.after(700, self._check_storage_available)
            self.after(1200, self._friends_start)

        def report_callback_exception(self, exc, val, tb):
            import traceback

            self._log("".join(traceback.format_exception(exc, val, tb)))
            self.msgs.put(("error", t("Неочікувана помилка: {e}", e=val)))

        def _make_vars(self):
            c = self.cfg
            self.var_name = tk.StringVar(value=c["username"])
            self.var_version = tk.StringVar(value=c["version"])
            self.var_snap = tk.BooleanVar(value=bool(c["show_snapshots"]))
            self.max_ram = max_allowed_ram_gb()
            self.var_ram = tk.IntVar(value=max(1, min(int(c["ram_gb"]), self.max_ram)))
            self.var_java = tk.StringVar(value=c["java_path"])
            self.var_jvm = tk.StringVar(value=t(JVM_PROFILES[c["jvm_profile"]][0]))
            self.var_lang = tk.StringVar(value=LANGUAGES[c["language"]])
            self.var_model = tk.StringVar(value=SKIN_MODELS.get(c.get("skin_model"), SKIN_MODELS["classic"]))
            self.var_client_id = tk.StringVar(value=c.get("ms_client_id", ""))
            self.var_new_nick = tk.StringVar()
            self.var_fr_server = tk.StringVar(value=self.friends.server)
            self.var_fr_name = tk.StringVar(value=c["username"])
            self.var_fr_code = tk.StringVar()
            self.var_fr_share = tk.BooleanVar(value=bool(self.friends.data["share_server"]))
            self.var_srv_name = tk.StringVar()
            self.var_srv_addr = tk.StringVar()
            self.var_srv_edition = tk.StringVar(value="Java")
            self.var_bedrock = tk.StringVar()
            self.var_bclose = tk.BooleanVar(value=bool(c.get("bedrock_close")))
            self.var_prio = tk.BooleanVar(value=bool(c.get("high_priority")))
            self.var_close = tk.BooleanVar(value=bool(c.get("close_on_launch", True)))
            self.var_skin = tk.StringVar(value=c.get("skin_path", ""))
            self.var_anim = tk.BooleanVar(value=bool(c.get("animations", True)))
            self.var_bg = tk.StringVar(value=c.get("custom_bg", ""))
            for v in (self.var_name, self.var_version):
                v.trace_add("write", lambda *_: self._refresh_status())
            self.var_version.trace_add("write", lambda *_: self._on_version_bg())
            self.var_name.trace_add("write", lambda *_: self._on_nick_edited())
            self.var_lang.trace_add("write", lambda *_: self.after(10, self._on_language))
            self.var_model.trace_add("write", lambda *_: self.after(10, self._on_choice))
            self.var_bedrock.trace_add("write", lambda *_: self.after(10, self._on_choice))

        def _build_widgets(self):
            """Поля вводу створюються один раз; на сторінках лише розміщуються."""
            c = self.canvas
            ek = dict(relief="flat", bd=0, highlightthickness=0, font=(UI_FONT, 11))
            self.ent_nick = tk.Entry(c, textvariable=self.var_name, **ek)
            self.ent_java = tk.Entry(c, textvariable=self.var_java, **ek)
            self.ent_skin = tk.Entry(c, textvariable=self.var_skin, **ek)
            self.ent_bg = tk.Entry(c, textvariable=self.var_bg, **ek)
            self.ent_client = tk.Entry(c, textvariable=self.var_client_id, **ek)
            self.ent_new_nick = tk.Entry(c, textvariable=self.var_new_nick, **ek)
            self.ent_fr_server = tk.Entry(c, textvariable=self.var_fr_server, **ek)
            self.ent_fr_name = tk.Entry(c, textvariable=self.var_fr_name, **ek)
            self.ent_fr_code = tk.Entry(c, textvariable=self.var_fr_code, **ek)
            self.ent_srv_name = tk.Entry(c, textvariable=self.var_srv_name, **ek)
            self.ent_srv_addr = tk.Entry(c, textvariable=self.var_srv_addr, **ek)

            def drop(var):
                return Dropdown(c, var, lambda: self.pal, lambda: self.var_anim.get())

            self.cmb_version = drop(self.var_version)
            self.cmb_version.searchable = True
            self.cmb_version.categories = java_ext.CATEGORIES
            self.cmb_version.kind_of = lambda v: java_ext.version_kind(v, VERSION_TYPES)
            self.cmb_jvm = drop(self.var_jvm)
            self.cmb_lang = drop(self.var_lang)
            self.cmb_lang.set_items(LANGUAGES.values())
            self.var_theme = tk.StringVar(value=t(THEMES[self.theme_key]["name"]))
            self.cmb_theme = drop(self.var_theme)
            self.cmb_theme.set_items([t(th["name"]) for th in THEMES.values()])
            self.var_theme.trace_add("write", lambda *_: self.after(10, self._on_theme_pick))
            self.cmb_model = drop(self.var_model)
            self.cmb_model.set_items(SKIN_MODELS.values())
            self.cmb_srv_edition = drop(self.var_srv_edition)
            self.cmb_srv_edition.set_items(("Java", "Bedrock"))
            self.cmb_bedrock = drop(self.var_bedrock)
            self.cmb_bedrock.searchable = True
            self.txt_procs = tk.Text(c, wrap="none", relief="flat", bd=0, highlightthickness=0,
                                     font=("Consolas" if sys.platform.startswith("win") else "TkFixedFont", 10))
            self.txt_procs.insert("end", "")
            self.txt_procs.config(state="disabled")
            lk = dict(relief="flat", bd=0, highlightthickness=0, activestyle="none", font=(UI_FONT, 10))
            self.lst_mods = tk.Listbox(c, **lk)
            self.lst_packs = tk.Listbox(c, **lk)
            self.lst_accounts = tk.Listbox(c, exportselection=False, **lk)
            self.lst_servers = tk.Listbox(c, exportselection=False, **lk)
            self.lst_friends = tk.Listbox(c, exportselection=False, **lk)
            self.lst_friends.bind("<<ListboxSelect>>", self._on_friend_select)
            self._entries = [self.ent_nick, self.ent_java, self.ent_skin, self.ent_bg, self.ent_client,
                             self.ent_new_nick, self.ent_fr_server, self.ent_fr_name, self.ent_fr_code,
                             self.ent_srv_name, self.ent_srv_addr]
            self._combos = [self.cmb_version, self.cmb_jvm, self.cmb_lang, self.cmb_theme, self.cmb_model, self.cmb_srv_edition,
                            self.cmb_bedrock]
            self.cmb_jvm.set_items([t(v[0]) for v in JVM_PROFILES.values()])

        def _style_widgets(self):
            p = self.pal
            for e in self._entries:
                e.config(bg=p["field"], fg=p["fg"], insertbackground=p["fg"],
                         selectbackground=p["accent"], selectforeground=p["accent_fg"],
                         disabledbackground=p["field"], readonlybackground=p["field"])
            for w in (self.txt_procs, self.lst_mods, self.lst_packs, self.lst_accounts, self.lst_servers,
                      self.lst_friends):
                w.config(bg=p["field"], fg=p["fg"], selectbackground=p["logo"][0], selectforeground=p["accent_fg"])
            for cb in self._combos:
                cb.restyle()
            if self.log_text is not None:
                self.log_text.config(bg=p["field"], fg=p["fg"], insertbackground=p["fg"])
                self.log_win.config(bg=p["field"])

        # ================================================================
        #  Малювальні примітиви
        # ================================================================
        def fnt(self, size, bold=False):
            return (UI_FONT, size, "bold") if bold else (UI_FONT, size)

        def tw(self, text, size, bold=False):
            key = (size, bold)
            if key not in self._fonts:
                self._fonts[key] = tkfont.Font(font=self.fnt(size, bold))
            return self._fonts[key].measure(text)

        def T(self, x, y, text, size=10, bold=False, color=None, anchor="nw", width=0, tags=()):
            return self.canvas.create_text(x, y, text=text, font=self.fnt(size, bold), fill=color or self.pal["fg"],
                                           anchor=anchor, width=width, tags=("ui",) + tuple(tags))

        def rr(self, w, h, r, **kw):
            key = ("rr", w, h, r) + tuple((k, kw[k]) for k in sorted(kw))
            p = self._cache.get(key)
            if p is None:
                p = self._cache[key] = ImageTk.PhotoImage(rr_image(w, h, r, **kw))
            return p

        def icon(self, name, size, color):
            key = ("ic", name, size, color)
            p = self._cache.get(key)
            if p is None:
                p = self._cache[key] = ImageTk.PhotoImage(icon_image(name, size, color))
            return p

        def blank(self, w, h):
            key = ("blank", w, h)
            p = self._cache.get(key)
            if p is None:
                p = self._cache[key] = ImageTk.PhotoImage(Image.new("RGBA", (w, h), (0, 0, 0, 0)))
            return p

        def radius(self, r):
            return 4 if self.theme_key == "classic" else r

        # ---- наведення курсора з плавною анімацією ----
        def _reg_hover(self, img_id, tag, render, command=None):
            st = {"id": img_id, "t": 0.0, "to": 0.0, "render": render}
            self._hov.append(st)
            c = self.canvas

            def enter(_e):
                st["to"] = 1.0
                c.config(cursor="hand2")
                self._kick()

            def leave(_e):
                st["to"] = 0.0
                c.config(cursor="")
                self._kick()

            c.tag_bind(tag, "<Enter>", enter)
            c.tag_bind(tag, "<Leave>", leave)
            if command:
                c.tag_bind(tag, "<ButtonRelease-1>", lambda _e: command())

        def _kick(self):
            if self._anim_job is None:
                self._anim_job = self.after(1, self._hover_tick)

        def _hover_tick(self):
            self._anim_job = None
            step = 0.34 if self.var_anim.get() else 1.0
            more = False
            for st in self._hov:
                if st["t"] == st["to"]:
                    continue
                t = st["t"] + (step if st["to"] > st["t"] else -step)
                t = round(min(1.0, max(0.0, t)) * 3) / 3
                if abs(t - st["to"]) < 0.01:
                    t = st["to"]
                st["t"] = t
                try:
                    self.canvas.itemconfig(st["id"], image=st["render"](round(t * 3) / 3))
                except tk.TclError:
                    pass
                more = more or t != st["to"]
            if more:
                self._anim_job = self.after(24, self._hover_tick)

        # ---- елементи інтерфейсу ----
        def button(self, x, y, w, h, text, command, kind="secondary", icon=None, enabled=True, size=10):
            c, pal = self.canvas, self.pal
            st = pal["btn"][kind if enabled else "disabled"]
            tag = f"h{next(self._n)}"
            pad = 12 if (st["glow"] and (st["glow_a"] or st["glow_h"])) else 0
            r = self.radius(10)

            def render(t):
                fill = lerp_rgba(st["fill"], st["hfill"], t)
                fill2 = lerp_rgba(st["fill2"], st["hfill2"], t) if st["fill2"] else None
                if st["border"] and st["hborder"]:
                    border = lerp_rgba(st["border"], st["hborder"], t)
                else:
                    border = st["hborder"] if (t > 0.5 and st["hborder"]) else st["border"]
                ga = round(st["glow_a"] + (st["glow_h"] - st["glow_a"]) * t, 2)
                return self.rr(w, h, r, fill=fill, fill2=fill2, border=border, glow=st["glow"], glow_a=ga,
                               bevel=st["bevel"], pad=pad)

            img = c.create_image(x - pad, y - pad, image=render(0), anchor="nw", tags=("ui", tag))
            isz, gap = 16, 8
            tw_ = self.tw(text, size, True)
            total = tw_ + ((isz + gap) if icon else 0)
            sx = x + (w - total) / 2
            if icon:
                c.create_image(sx, y + (h - isz) / 2, image=self.icon(icon, isz, st["text"]), anchor="nw", tags=("ui", tag))
                sx += isz + gap
            c.create_text(sx, y + h / 2, text=text, font=self.fnt(size, True), fill=st["text"], anchor="w", tags=("ui", tag))
            if enabled:
                self._reg_hover(img, tag, render, command)

        def card(self, x, y, w, h, title=None, r=14):
            pal = self.pal
            self.canvas.create_image(x, y, image=self.rr(w, h, self.radius(r), fill=pal["card"], border=pal["card_border"]),
                                     anchor="nw", tags="ui")
            if title:
                self.T(x + 18, y + 14, title, 11, True)

        def field(self, widget, x, y, w, h=38):
            pal = self.pal
            self.canvas.create_image(x, y, image=self.rr(w, h, self.radius(9), fill=hex_rgb(pal["field"]) + (255,),
                                                          border=(255, 255, 255, 45)), anchor="nw", tags="ui")
            self.canvas.create_window(x + 10, y + 5, window=widget, anchor="nw", width=w - 20, height=h - 10, tags="ui")

        def label(self, x, y, text):
            return self.T(x, y, text, 9, False, self.pal["muted"])

        def toggle(self, x, y, text, var, command=None, width=300):
            c, pal = self.canvas, self.pal
            tag = f"h{next(self._n)}"
            on_col = hex_rgb(pal["logo"][0]) + (255,)

            def photo(on):
                key = ("tg", on, self.theme_key)
                p = self._cache.get(key)
                if p is None:
                    track = rr_image(40, 22, 11, on_col if on else (255, 255, 255, 50),
                                     border=None if on else (255, 255, 255, 100))
                    knob = Image.new("RGBA", (48, 48), (0, 0, 0, 0))
                    ImageDraw.Draw(knob).ellipse([0, 0, 47, 47], fill=(255, 255, 255, 255))
                    track.alpha_composite(knob.resize((16, 16), _RES.LANCZOS), (21 if on else 3, 3))
                    p = self._cache[key] = ImageTk.PhotoImage(track)
                return p

            img = c.create_image(x, y, image=photo(var.get()), anchor="nw", tags=("ui", tag))
            c.create_text(x + 52, y + 11, text=text, font=self.fnt(10), fill=pal["fg"], anchor="w", tags=("ui", tag))
            c.create_image(x, y - 3, image=self.blank(width, 28), anchor="nw", tags=("ui", tag))

            def click(_e):
                var.set(not var.get())
                c.itemconfig(img, image=photo(var.get()))
                if command:
                    command()

            c.tag_bind(tag, "<ButtonRelease-1>", click)
            c.tag_bind(tag, "<Enter>", lambda _e: c.config(cursor="hand2"))
            c.tag_bind(tag, "<Leave>", lambda _e: c.config(cursor=""))

        def slider(self, x, y, w, var, lo, hi, value_id=None):
            c, pal = self.canvas, self.pal
            tag = f"h{next(self._n)}"
            span = max(1, hi - lo)
            col = pal["logo"][0]
            c.create_image(x - 2, y - 4, image=self.rr(w + 4, 8, 4, fill=pal["track"]), anchor="nw", tags=("ui", tag))
            fill = c.create_line(x, y, x, y, width=8, capstyle="round", fill=col, tags=("ui", tag))
            knob = c.create_oval(0, 0, 0, 0, fill="#ffffff", outline=col, width=3, tags=("ui", tag))
            c.create_image(x - 12, y - 14, image=self.blank(w + 24, 28), anchor="nw", tags=("ui", tag))

            def update():
                px = x + (var.get() - lo) / span * w
                c.coords(fill, x, y, px, y)
                c.coords(knob, px - 9, y - 9, px + 9, y + 9)
                if value_id is not None:
                    c.itemconfig(value_id, text=t("{n} ГБ", n=var.get()))

            def drag(e):
                v = round(lo + (min(max(e.x, x), x + w) - x) / w * span)
                var.set(max(lo, min(hi, v)))
                update()

            update()
            c.tag_bind(tag, "<Button-1>", drag)
            c.tag_bind(tag, "<B1-Motion>", drag)
            c.tag_bind(tag, "<Enter>", lambda _e: c.config(cursor="hand2"))
            c.tag_bind(tag, "<Leave>", lambda _e: c.config(cursor=""))

        def title_block(self, x, y, title, sub):
            self.T(x, y, title, 20, True)
            self.T(x, y + 36, sub, 10, False, self.pal["muted"])

        # ================================================================
        #  Фон, перехід між темами, сніг
        # ================================================================
        def _geom(self, w=None, h=None):
            w, h = (w, h) if w else self._size
            m = 16
            sb = max(206, min(244, int(w * 0.21)))
            return dict(m=m, sidebar=(m, m, m + sb, h - m), content=(m * 2 + sb, m, w - m, h - m))

        def _scene_token(self, key):
            """Що, крім самої теми, змінює фон: власний файл («Рідке скло») або версія гри («Майнкрафт»)."""
            if key == "glass":
                return self.var_bg.get().strip()
            if key == "minecraft":
                v = self.var_version.get()
                return (v, panorama.client_jar(self.game_dir, v) is not None)
            return ""

        def _panorama_scene(self, w, h):
            v = self.var_version.get()
            strip = self._strips.get(v)
            if strip is None:
                strip = panorama.load_strip(self.game_dir, v)
                if strip is not None:
                    if len(self._strips) > 4:
                        self._strips.clear()
                    self._strips[v] = strip
            return panorama.fit(strip, w, h) if strip is not None else voxel_scene("classic", w, h)

        def _scene(self, key, w, h):
            ck = (key, w, h, self._scene_token(key))
            if ck in self._scenes:
                return self._scenes[ck]
            if key == "glass":
                path = self.var_bg.get().strip()
                img = None
                if path:
                    try:
                        img = cover_image(path, w, h)
                    except Exception:
                        img = None
                if img is None:
                    img = glass_scene(w, h)
            elif key == "autumn":
                img = autumn_scene(w, h)
            elif key == "aero":
                img = aero_scene(w, h)
            elif key == "minecraft":
                img = self._panorama_scene(w, h)
            else:
                img = voxel_scene(THEMES[key]["scene"], w, h)
            if len(self._scenes) > 8:
                self._scenes.clear()
            self._scenes[ck] = img
            return img

        def _compose_bg(self, key, w, h):
            ck = (key, w, h, self._scene_token(key))
            if ck in self._bgcache:
                return self._bgcache[ck]
            g = self._geom(w, h)
            img = bake_panels(self._scene(key, w, h), [g["sidebar"], g["content"]], THEMES[key]["panel"], r=20)
            if key == "winter":
                snow_caps(img, [g["sidebar"], g["content"]])
            if len(self._bgcache) > 5:
                self._bgcache.clear()
            self._bgcache[ck] = img
            return img

        def _show_bg(self, img):
            self._bg_photo = ImageTk.PhotoImage(img)
            self.canvas.itemconfig(self.bg_item, image=self._bg_photo)

        def _all_version_ids(self) -> set:
            """Усі відомі версії: офіційний список (з'являється після завантаження) плюс встановлені."""
            return set(VERSION_TYPES) | set(self.cmb_version.items) | set(self.cmb_version.installed)

        def _apply_chrome(self):
            dark_titlebar(self)
            set_window_icon(self, resource("assets", "mylauncher.ico"))

        def _on_window_configure(self, e):
            """Перетягування вікна: розмір той самий, змінилась позиція. На цей час ставимо анімацію на паузу."""
            if e.widget is not self:
                return
            geo = (e.x, e.y, e.width, e.height)
            last, self._last_geo = self._last_geo, geo
            if last and last[2:] == geo[2:] and last[:2] != geo[:2]:
                self._moving_until = time.monotonic() + 0.3

        def _on_resize(self, _e=None):
            if (self.canvas.winfo_width(), self.canvas.winfo_height()) == self._size and not self._resize_job:
                return  # розмір не змінився (наприклад, вікно лише переміщують)
            if self._resize_job:
                self.after_cancel(self._resize_job)
            self._resize_job = self.after(90, self._relayout)

        def _relayout(self):
            self._resize_job = None
            w, h = self.canvas.winfo_width(), self.canvas.winfo_height()
            if w < 300 or h < 300 or self._fading:
                return
            self._size = (w, h)
            self._bg_pil = self._compose_bg(self.theme_key, w, h)
            self._show_bg(self._bg_pil)
            self._render_ui()
            self._snow_sync()

        def _on_version_bg(self):
            """Тема «Майнкрафт»: після зміни версії ставимо панораму з її меню (з коротким відкладенням)."""
            if self.theme_key != "minecraft" or not getattr(self, "_size", (0, 0))[0]:
                return
            if self._bg_job:
                self.after_cancel(self._bg_job)
            self._bg_job = self.after(180, self._refresh_theme_bg)

        def _refresh_theme_bg(self):
            self._bg_job = None
            if self.theme_key != "minecraft" or not self._size[0]:
                return
            if self._fading:
                self._bg_job = self.after(120, self._refresh_theme_bg)
                return
            w, h = self._size
            new, old = self._compose_bg("minecraft", w, h), self._bg_pil
            if new is old:
                return
            if self.page == "home":
                self._render_ui()  # мініатюра теми показує ту саму панораму
            if not self.var_anim.get() or old is None or old.size != new.size:
                self._bg_pil = new
                self._show_bg(new)
                return
            self._fading = True
            self._fade_step(0, "minecraft", old, new)

        def _on_theme_pick(self):
            key = next((k for k, th in THEMES.items() if t(th["name"]) == self.var_theme.get()), None)
            if key and key != self.theme_key:
                if self._fading:
                    self.after(150, self._on_theme_pick)
                    return
                self._switch_theme(key)

        def _switch_theme(self, key):
            if key == self.theme_key or self._fading or not self._size[0]:
                return
            w, h = self._size
            new = self._compose_bg(key, w, h)
            old = self._bg_pil
            if not self.var_anim.get() or old is None or old.size != new.size:
                self._set_theme(key)
                self._bg_pil = new
                self._show_bg(new)
                return
            self._fading = True
            self._fade_step(0, key, old, new)

        def _fade_step(self, i, key, old, new, steps=8):
            self._show_bg(Image.blend(old, new, (i + 1) / steps))
            if i + 1 == steps // 2:
                self._set_theme(key)  # інтерфейс перемикається посередині переходу
            if i + 1 < steps:
                self.after(26, lambda: self._fade_step(i + 1, key, old, new, steps))
            else:
                self._bg_pil = new
                self._fading = False
                self._show_bg(new)

        def _set_theme(self, key):
            self.theme_key = key
            if hasattr(self, "var_theme"):
                self.var_theme.set(t(THEMES[key]["name"]))
            self.pal = THEMES[key]
            self.cfg["theme"] = key
            save_config(self.cfg)
            self._style_widgets()
            self._render_ui()
            self._snow_sync()

        # ---- сніг ----
        def _snow_sync(self):
            self._snow_stop()
            if self.theme_key in ("winter", "autumn") and self.var_anim.get() and self._size[0]:
                w, h = self._size
                rnd = random.Random()
                for _ in range(46):
                    x, y, r = rnd.randint(0, w), rnd.randint(0, h), rnd.choice((2, 2, 3, 3, 4))
                    i = self.canvas.create_oval(x - r, y - r, x + r, y + r, fill=self._flake_color(), outline="", tags="flake")
                    # [id, швидкість вниз, швидкість убік, x, y, радіус]: позиції рахуємо тут, без запитів до canvas
                    self._flakes.append([i, rnd.uniform(0.9, 2.3), rnd.uniform(-0.5, 0.5), x, y, r])
                self.canvas.tag_raise("flake", "bg")
                self.canvas.tag_lower("flake", "ui")
                self._snow_job = self.after(60, self._snow_tick)

        def _snow_tick(self):
            # під час перетягування вікна та в згорнутому стані не рухаємо сніг: це і є причина ривків
            if time.monotonic() < self._moving_until or self.state() == "iconic":
                self._snow_job = self.after(80, self._snow_tick)
                return
            w, h = self._size
            move = self.canvas.move
            for f in self._flakes:
                dx, dy = f[2], f[1]
                f[3] += dx
                f[4] += dy
                if f[4] - f[5] > h:
                    dy -= h + 14
                    f[4] -= h + 14
                if f[3] + f[5] < 0:
                    dx += w
                    f[3] += w
                elif f[3] - f[5] > w:
                    dx -= w
                    f[3] -= w
                move(f[0], dx, dy)
            self._snow_job = self.after(60, self._snow_tick)

        def _flake_color(self):
            if self.theme_key == "autumn":  # листя: помаранчеве, руде, жовте
                return random.choice(("#f08a2c", "#d9531e", "#e8b030", "#b8431f"))
            return "#ffffff"

        def _snow_stop(self):
            if self._snow_job:
                self.after_cancel(self._snow_job)
                self._snow_job = None
            self.canvas.delete("flake")
            self._flakes = []

        # ================================================================
        #  Малювання інтерфейсу
        # ================================================================
        def show_page(self, key):
            for cb in self._combos:
                cb.close()
            if key != self.page:
                self.page = key
                if key == "storage" and self.transfer_cancel is None:
                    self.storage_stats = {}  # заново порахувати зайняте місце
                self._render_ui()

        def _render_ui(self):
            if not self._size[0]:
                return
            c = self.canvas
            c.delete("ui")
            self._hov = []
            self._n = itertools.count()
            self.dyn = {}
            if len(self._cache) > 500:
                self._cache.clear()
            g = self._geom()
            self._draw_sidebar(g["sidebar"])
            x1, y1, x2, y2 = g["content"]
            x0, yy, W, H = x1 + 28, y1 + 24, (x2 - x1) - 56, (y2 - y1) - 48
            getattr(self, "page_" + self.page)(x0, yy, W, H)
            self._refresh_status()
            c.tag_lower("flake", "ui")

        def _draw_sidebar(self, rect):
            c, pal = self.canvas, self.pal
            x1, y1, x2, y2 = rect
            w = x2 - x1
            logo = ImageTk.PhotoImage(logo_image(44, *pal["logo"]))
            self._cache[("logo", self.theme_key)] = logo
            c.create_image(x1 + 20, y1 + 22, image=logo, anchor="nw", tags="ui")
            self.T(x1 + 74, y1 + 24, "MyLauncher", 15, True)
            self.T(x1 + 74, y1 + 47, "v" + APP_VERSION, 9, False, pal["muted"])
            c.create_line(x1 + 20, y1 + 80, x2 - 20, y1 + 80, fill=lerp_color(pal["field"], "#ffffff", 0.18), tags="ui")
            edition = self.cfg.get("edition", "java")
            bw = (w - 28 - 8) // 2
            for i, (key, text, pic) in enumerate((("java", "Java", "icon.png"), ("bedrock", "Bedrock", "bedrock.png"))):
                bx = x1 + 14 + i * (bw + 8)
                kind = "primary" if key == edition else "secondary"
                self.button(bx, y1 + 90, bw, 40, "", lambda k=key: self._set_edition(k), kind)
                tag = f"ed-{key}"
                c.create_image(bx + 5, y1 + 99, image=self.picture(pic, 22), anchor="nw", tags=("ui", tag))
                c.create_text(bx + 29, y1 + 110, text=text, font=self.fnt(9, True), fill=pal["btn"][kind]["text"],
                              anchor="w", tags=("ui", tag))
                c.tag_bind(tag, "<ButtonRelease-1>", lambda _e, k=key: self._set_edition(k))
            iy = y1 + 142
            for key, text, ic in self.PAGES[edition]:
                self._nav_item(x1 + 14, iy, w - 28, 40, key, t(text), ic)
                iy += 43
            # знизу: пам'ять і тема
            self.dyn["ram"] = self.T(x1 + 22, y2 - 58, "", 9, False, pal["muted"], width=w - 40)
            self._tick_ram(reschedule=False)
            self.T(x1 + 22, y2 - 34, t("Тема: {name}", name=t(pal["name"])), 9, True, pal["fg"])

        def _set_edition(self, edition):
            if edition == self.cfg.get("edition"):
                return
            self.cfg["edition"] = edition
            self.page = "bhome" if edition == "bedrock" else "home"
            self.var_srv_edition.set("Bedrock" if edition == "bedrock" else "Java")
            self._save_now()
            self._render_ui()
            if edition == "bedrock":
                self._detect_bedrock()

        def _save_now(self):
            self.cfg = self._collect_silent()
            save_config(self.cfg)

        def _on_choice(self):
            if self._model_key() != self.cfg.get("skin_model"):
                self._save_now()
                if self.page == "skins":
                    self._render_ui()
            if self.var_bedrock.get():
                self.cfg["bedrock_edition"] = self._bedrock_key()

        def _on_language(self):
            code = next((k for k, v in LANGUAGES.items() if v == self.var_lang.get()), "uk")
            if code == self.cfg["language"]:
                return
            jvm = self._jvm_key()
            self.cfg["language"] = code
            set_language(code)
            self.cmb_jvm.set_items([t(v[0]) for v in JVM_PROFILES.values()])
            self.var_jvm.set(t(JVM_PROFILES[jvm][0]))
            self.cmb_theme.set_items([t(th["name"]) for th in THEMES.values()])
            self.var_theme.set(t(THEMES[self.theme_key]["name"]))
            self.server_status = ""
            self._save_now()
            if self.log_win is not None:
                self.log_win.title(t("Журнал MyLauncher"))
            self._refresh_lists()
            self._render_ui()

        def _nav_item(self, x, y, w, h, key, text, ic):
            c, pal = self.canvas, self.pal
            active = key == self.page
            tag = f"h{next(self._n)}"
            r = self.radius(12)

            def render(t):
                if active:
                    return self.rr(w, h, r, fill=pal["nav_active"], border=pal["nav_border"])
                return self.rr(w, h, r, fill=(255, 255, 255, int(36 * t)))

            img = c.create_image(x, y, image=render(0), anchor="nw", tags=("ui", tag))
            col = pal["fg"] if active else pal["muted"]
            c.create_image(x + 16, y + (h - 20) / 2, image=self.icon(ic, 20, pal["fg"] if active else pal["muted"]),
                           anchor="nw", tags=("ui", tag))
            c.create_text(x + 48, y + h / 2, text=text, font=self.fnt(11, active), fill=col, anchor="w", tags=("ui", tag))
            if not active:
                self._reg_hover(img, tag, render, lambda k=key: self.show_page(k))

        # ---- Головна ----
        def _thumb(self, key, w, h, active, t):
            """Мініатюра теми для картки: сцена, мініатюра панелі, затемнення знизу, рамка та світіння."""
            th = THEMES[key]
            pad = 14
            sk = ("thumb", key, w, h, active, round(t, 2), self._scene_token(key))
            p = self._cache.get(sk)
            if p:
                return p
            base = self._scene(key, 640, 360).resize((w, h), _RES.LANCZOS)
            shade = Image.linear_gradient("L").resize((w, h)).point(lambda v: int(v * 0.62))
            base.paste((0, 0, 0), (0, 0), shade)
            rgba = base.convert("RGBA")
            rgba.putalpha(_rr_mask(w, h, 16))
            out = Image.new("RGBA", (w + 2 * pad, h + 2 * pad), (0, 0, 0, 0))
            gcol = hex_rgb(th["logo"][0])
            ga = 0.65 if active else 0.45 * t
            if ga > 0.01:
                out = Image.alpha_composite(out, rr_image(w, h, 16, (0, 0, 0, 0), glow=gcol, glow_a=ga, glow_r=11, pad=pad))
            out.alpha_composite(rgba, (pad, pad))
            border = (gcol + (255,)) if active else (255, 255, 255, int(70 + 120 * t))
            out = Image.alpha_composite(out, rr_image(w, h, 16, (0, 0, 0, 0), border=border, bw=3 if active else 1, pad=pad))
            p = self._cache[sk] = ImageTk.PhotoImage(out)
            return p

        def _theme_card(self, x, y, w, h, key):
            c = self.canvas
            th = THEMES[key]
            active = key == self.theme_key
            tag = f"h{next(self._n)}"
            pad = 14
            render = lambda t: self._thumb(key, w, h, active, t)
            img = c.create_image(x - pad, y - pad, image=render(0), anchor="nw", tags=("ui", tag))
            if w < 150:  # вузька картка (теми в один ряд): іконка й назва без підпису
                c.create_image(x + 10, y + h - 50, image=self.icon(th["icon"], 18, "#ffffff"), anchor="nw", tags=("ui", tag))
                c.create_text(x + 10, y + h - 12, text=t(th["name"]), font=self.fnt(10, True), fill="#ffffff", anchor="sw",
                              width=w - 16, tags=("ui", tag))
            else:
                c.create_image(x + 14, y + h - 52, image=self.icon(th["icon"], 20, "#ffffff"), anchor="nw", tags=("ui", tag))
                c.create_text(x + 42, y + h - 42, text=t(th["name"]), font=self.fnt(12, True), fill="#ffffff", anchor="w", tags=("ui", tag))
                c.create_text(x + 14, y + h - 12, text=t(th["sub"]), font=self.fnt(8), fill="#dfe8f2", anchor="sw",
                              width=w - 24, tags=("ui", tag))
            if active:
                gcol = hex_rgb(th["logo"][0]) + (255,)
                c.create_image(x + w - 34, y + 10, image=self.rr(24, 24, 12, fill=gcol), anchor="nw", tags=("ui", tag))
                c.create_image(x + w - 32, y + 12, image=self.icon("check", 20, "#04121f"), anchor="nw", tags=("ui", tag))
            self._reg_hover(img, tag, render, lambda k=key: self._switch_theme(k))

        def page_home(self, x0, y0, W, H):
            c, pal = self.canvas, self.pal
            self.title_block(x0, y0, t("Головна"), t("Оберіть тему, версію гри та запускайте Minecraft"))
            gap = 14
            ch = max(100, min(132, int(H * 0.19)))
            cg = 10
            cw = (W - (len(THEMES) - 1) * cg) // len(THEMES)
            ty = y0 + 76
            for i, key in enumerate(THEMES):
                self._theme_card(x0 + i * (cw + cg), ty, cw, ch, key)

            launch_h = 52
            bottom = y0 + H
            btn_y = bottom - launch_h
            prog_y = btn_y - 16
            stat_y = prog_y - 28
            cy = ty + ch + 22
            card_h = stat_y - 12 - cy
            colw = (W - gap) // 2
            lx, rx = x0, x0 + colw + gap
            self.card(lx, cy, colw, card_h, t("Гра"))
            self.card(rx, cy, colw, card_h, t("Запуск"))
            iw = colw - 36
            ps = max(56, min(66, (card_h - 130) // 3))

            # ліва картка
            fx, fy = lx + 18, cy + 46
            self.label(fx, fy, t("Нікнейм"))
            self.field(self.ent_nick, fx, fy + 16, iw)
            fy += ps
            self.label(fx, fy, t("Версія Minecraft"))
            self.field(self.cmb_version, fx, fy + 16, iw)
            fy += ps - 4
            self.toggle(fx, fy + 4, t("Показувати снапшоти"), self.var_snap, self._reload_versions, iw)
            acc = self.accounts.get()
            who = f"{acc['name']} ({self._account_kind(acc)})" if acc else t("офлайн (за нікнеймом)")
            self.T(fx, fy + 38, t("Вхід: {who}", who=who), 9, False, pal["muted"], width=iw)

            # права картка
            fx, fy = rx + 18, cy + 46
            modded = java_ext.version_kind(self.var_version.get(), VERSION_TYPES) in LOADERS
            rec = java_ext.recommended_ram(total_ram_gb(), self.max_ram, modded)
            self.label(fx, fy, t("ОЗП · радимо {n} ГБ", n=rec))
            vid = self.T(fx + iw, fy - 1, t("{n} ГБ", n=self.var_ram.get()), 10, True, pal["fg"], anchor="ne")
            self.slider(fx + 6, fy + 34, iw - 12, self.var_ram, 1, max(2, self.max_ram), vid)
            fy += ps - 4
            self.label(fx, fy, t("Java (порожньо = автоматично)"))
            self.field(self.ent_java, fx, fy + 16, iw - 48)
            self.button(fx + iw - 38, fy + 16, 38, 38, "", self._pick_java, "secondary", icon="folder")
            fy += ps
            self.label(fx, fy, t("Профіль JVM"))
            self.field(self.cmb_jvm, fx, fy + 16, iw)
            fy += ps
            self.toggle(fx, fy, t("Високий пріоритет гри"), self.var_prio, None, iw)
            self.toggle(fx, fy + 32, t("Закривати лаунчер після запуску"), self.var_close, None, iw)

            # статус, прогрес, запуск
            self.dyn["dot"] = c.create_image(x0, stat_y + 5, image=self.rr(10, 10, 5, fill=(255, 255, 255, 255)),
                                             anchor="nw", tags="ui")
            self.dyn["status"] = self.T(x0 + 18, stat_y, "", 10, False, pal["fg"], width=W - 140)
            self.button(x0 + W - 110, stat_y - 8, 110, 30, t("Журнал"), self._open_log, "ghost", icon="list", size=9)
            c.create_image(x0 - 2, prog_y - 4, image=self.rr(W + 4, 8, 4, fill=pal["track"]), anchor="nw", tags="ui")
            self.dyn["prog"] = c.create_line(x0, prog_y, x0, prog_y, width=8, capstyle="round", fill=pal["logo"][0], tags="ui")
            self.dyn["prog_geom"] = (x0, W, prog_y)
            self._set_progress(self.progress_value)
            self.button(x0, btn_y, W, launch_h, t("Виконується...") if self.busy else t("Запустити Minecraft"),
                        self._on_play, "primary", icon=None if self.busy else "play", enabled=not self.busy, size=13)

        # ---- Налаштування ----
        def page_settings(self, x0, y0, W, H):
            pal = self.pal
            java = self.cfg.get("edition") != "bedrock"
            self.title_block(x0, y0, t("Налаштування"), t("Оптимізація, вигляд і пам'ять"))
            gap = 14
            top = y0 + 76
            hh = H - 76
            lw = int((W - gap) * 0.56)
            rw = W - gap - lw
            oh = 232
            ix = x0 + 18
            if java:
                self.card(x0, top, lw, oh, t("Оптимізація Minecraft"))
                self.T(ix, top + 44, t("Змінює графіку в options.txt, профіль Java та пріоритет гри. Перед змінами "
                                       "покажемо їх список і збережемо копію."), 9, False, pal["muted"], width=lw - 36)
                self.dyn["opt"] = self.T(ix, top + 108, "", 9, True, pal["fg"], width=lw - 36)
                self._refresh_opt_state()
                bw = (lw - 36 - 16) // 3
                for i, (level, text) in enumerate((("max", "Слабкий"), ("balanced", "Баланс"), ("high", "Потужний"))):
                    self.button(ix + i * (bw + 8), top + 136, bw, 38, t(text), lambda k=level: self._on_optimize(k),
                                "primary" if level == "balanced" else "secondary", size=9)
                self.button(ix, top + 182, lw - 36, 36, t("Відкотити"), self._on_restore, "secondary", icon="undo",
                            enabled=optimization_backup_exists())
            else:
                self.card(x0, top, lw, oh, t("Налаштування Bedrock"))
                self.toggle(ix, top + 52, t("Закривати лаунчер після запуску"), self.var_bclose, self._save_now, lw - 36)
                self.T(ix, top + 96, t("Графіка й керування Bedrock налаштовуються всередині самої гри."),
                       9, False, pal["muted"], width=lw - 36)
                self.button(ix, top + 150, lw - 36, 38, t("Папка даних гри"), self._open_bedrock_data, icon="folder")
            vy = top + oh + gap
            self.card(x0, vy, lw, hh - oh - gap, t("Вигляд і мова"))
            self.toggle(ix, vy + 46, t("Анімації (сніг, переходи)"), self.var_anim, self._on_anim_toggle, lw - 36)
            self.label(ix, vy + 82, t("Власний фон для теми «Рідке скло»"))
            self.field(self.ent_bg, ix, vy + 98, lw - 36)
            bw2 = (lw - 36 - 8) // 2
            self.button(ix, vy + 142, bw2, 36, t("Обрати файл"), self._pick_bg, "secondary", icon="image")
            self.button(ix + bw2 + 8, vy + 142, bw2, 36, t("Скинути"), self._clear_bg, "secondary", icon="undo")
            half = (lw - 36 - 8) // 2
            self.label(ix, vy + 190, t("Тема"))
            self.field(self.cmb_theme, ix, vy + 206, half)
            self.label(ix + half + 8, vy + 190, t("Мова"))
            self.field(self.cmb_lang, ix + half + 8, vy + 206, lw - 36 - half - 8)
            self.button(ix, vy + 256, lw - 36, 36, t("Розташування файлів"), lambda: self.show_page("storage"),
                        "secondary", icon="folder", size=9)

            rx = x0 + lw + gap
            self.card(rx, top, rw, hh, t("Пам'ять і копії"))
            total, free = ram_status()
            if total:
                self.T(rx + 18, top + 44, t("Вільно {free} з {total} ГБ", free=f"{free:.1f}", total=f"{total:.1f}"), 10)
            self.button(rx + 18, top + 70, rw - 36, 34, t("Що займає пам'ять"), self._on_show_procs, "secondary", icon="undo", size=9)
            self.canvas.create_window(rx + 18, top + 112, window=self.txt_procs, anchor="nw",
                                      width=rw - 36, height=hh - 112 - 112, tags="ui")
            self.button(rx + 18, top + hh - 100, rw - 36, 38, t("Створити копію налаштувань"), self._on_backup, icon="folder", size=9)
            self.button(rx + 18, top + hh - 54, rw - 36, 38, t("Відновити з копії"), self._on_backup_restore, icon="undo", size=9)

        def _on_backup(self):
            try:
                self._save_now()
                out = java_ext.create_backup(self.game_dir)
            except OSError as e:
                self.error(str(e))
                return
            self.info(t("Копія"), t("Збережено: {path}", path=out))

        def _on_backup_restore(self):
            path = filedialog.askopenfilename(title=t("Відновити з копії"), initialdir=str(self.game_dir / "backups"),
                                              filetypes=[("ZIP", "*.zip")])
            if not path or not self.confirm(t("Копія"), t("Замінити поточні налаштування? Лаунчер закриється.")):
                return
            try:
                java_ext.restore_backup(self.game_dir, Path(path))
            except (OSError, ValueError, zipfile.BadZipFile):
                self.error(t("Не вдалося відновити: файл пошкоджений або це не копія MyLauncher."))
                return
            self.info(t("Копія"), t("Відновлено. Відкрийте лаунчер знову."))
            self.closing = True
            self.destroy()

        # ---- Моди ----
        def page_mods(self, x0, y0, W, H):
            pal = self.pal
            self.title_block(x0, y0, t("Моди"), t("Завантажувачі модів і встановлені моди"))
            gap = 14
            top = y0 + 76
            th = 170
            self.card(x0, top, W, th, t("Завантажувачі модів"))
            ix = x0 + 18
            ver = self.var_version.get() or t("не обрано")
            self.T(ix, top + 44, t("Обрана версія гри: {version}", version=ver), 10, True, pal["fg"], width=W - 36)
            self.T(ix, top + 70, t("Завантажувач встановлюється поверх обраної версії та з'являється в списку версій."),
                   9, False, pal["muted"], width=W - 36)
            bw = (W - 36 - 24) // 4
            for i, (key, name) in enumerate(LOADERS.items()):
                self.button(ix + i * (bw + 8), top + 112, bw, 42, name, lambda k=key: self._on_install_loader(k),
                            "primary", icon="bolt", enabled=not self.busy)
            ly = top + th + gap
            lh = H - 76 - th - gap
            self.card(x0, ly, W, lh, t("Встановлені моди (папка mods)"))
            self.button(x0 + W - 18 - 150, ly + 8, 150, 32, t("Відкрити папку"), lambda: self._open_dir("mods"), "ghost", icon="folder", size=9)
            self.button(x0 + W - 18 - 150 - 120, ly + 8, 110, 32, t("Оновити"), self._refresh_lists, "ghost", icon="undo", size=9)
            self.canvas.create_window(ix, ly + 52, window=self.lst_mods, anchor="nw", width=W - 36, height=lh - 52 - 18, tags="ui")

        # ---- Ресурспаки ----
        def page_packs(self, x0, y0, W, H):
            self.title_block(x0, y0, t("Ресурспаки"), t("Ресурспаки гри"))
            top = y0 + 76
            lh = H - 76
            ix = x0 + 18
            self.card(x0, top, W, lh, t("Папка resourcepacks"))
            self.button(x0 + W - 18 - 150, top + 8, 150, 32, t("Відкрити папку"), lambda: self._open_dir("resourcepacks"), "ghost", icon="folder", size=9)
            self.button(x0 + W - 18 - 150 - 120, top + 8, 110, 32, t("Оновити"), self._refresh_lists, "ghost", icon="undo", size=9)
            self.canvas.create_window(ix, top + 52, window=self.lst_packs, anchor="nw", width=W - 36, height=lh - 70, tags="ui")

        # ---- Про програму ----
        def page_about(self, x0, y0, W, H):
            pal = self.pal
            self.title_block(x0, y0, t("Про програму"), t("MyLauncher для Minecraft"))
            top = y0 + 76
            self.card(x0, top, W, 320, "MyLauncher " + APP_VERSION)
            ix = x0 + 18
            total, _free = ram_status()
            ram = (t("{total} ГБ всього, грі можна віддати до {max} ГБ", total=f"{total:.1f}", max=self.max_ram)
                   if total else t("невідомо"))
            rows = [(t("Папка гри"), str(default_game_dir())), (t("Оперативна пам'ять"), ram)]
            yy = top + 48
            for k, v in rows:
                self.T(ix, yy, k, 9, False, pal["muted"])
                self.T(ix + 170, yy - 1, v, 10, False, pal["fg"], width=W - 36 - 170)
                yy += 36
            self.button(ix, top + 210, 240, 40, t("Відкрити папку гри"), lambda: self._open_dir(""), "secondary", icon="folder")
            self.button(ix + 252, top + 210, 160, 40, t("Журнал"), self._open_log, "secondary", icon="list")
            self.T(ix, top + 266, t("Неофіційний лаунчер: не пов'язаний з Mojang та Microsoft. Фони й іконки "
                                    "намальовані кодом і не містять ресурсів гри."), 9, False, pal["muted"], width=W - 36)

        # ================================================================
        #  Статус, прогрес, дрібні оновлення без перемальовування
        # ================================================================
        def _status_info(self):
            if self.busy_msg:
                return "busy", self.busy_msg
            name = self.var_name.get().strip()
            if not valid_username(name):
                return "err", t("Введіть коректний нікнейм: 3-16 символів, латиниця, цифри або _")
            v = self.var_version.get()
            if not v:
                return "warn", t("Оберіть версію Minecraft")
            if panorama.is_heavy(v):
                return "warn", t("Версія {v} вимоглива: на старих комп'ютерах може не потягнути.", v=v)
            if not is_installed(v):
                return "warn", t("Версія {v} буде встановлена під час запуску", v=v)
            acc = self.accounts.get()
            return "ok", t("Готово до запуску: {v}, нік {name}", v=v, name=acc["name"] if acc else name)

        def _refresh_status(self):
            if "status" not in self.dyn:
                return
            level, text = self._status_info()
            col = {"ok": self.pal["ok"], "warn": self.pal["warn"], "err": self.pal["err"],
                   "busy": self.pal["logo"][0]}[level]
            rgb = hex_rgb(col) + (255,)
            self.dyn["dot_img"] = self.rr(10, 10, 5, fill=rgb)
            self.canvas.itemconfig(self.dyn["dot"], image=self.dyn["dot_img"])
            self.canvas.itemconfig(self.dyn["status"], text=text)

        def _set_progress(self, value):
            self.progress_value = value
            if "prog" not in self.dyn:
                return
            x, w, y = self.dyn["prog_geom"]
            if value <= 0:
                self.canvas.itemconfig(self.dyn["prog"], state="hidden")
            else:
                self.canvas.itemconfig(self.dyn["prog"], state="normal")
                self.canvas.coords(self.dyn["prog"], x + 4, y, x + 4 + (w - 8) * min(value, 100) / 100, y)

        def _tick_ram(self, reschedule=True):
            total, free = ram_status()
            if "ram" in self.dyn and total > 0:
                txt = (t("ОЗП: вільно {free} з {total} ГБ", free=f"{free:.1f}", total=f"{total:.1f}") if free > 0
                       else t("ОЗП: {total} ГБ", total=f"{total:.1f}"))
                try:
                    self.canvas.itemconfig(self.dyn["ram"], text=txt)
                except tk.TclError:
                    pass
            if reschedule:
                self.after(3000, self._tick_ram)

        def _refresh_opt_state(self):
            if "opt" not in self.dyn:
                return
            level = self.cfg.get("opt_level", "")
            if level in OPT_LEVELS and optimization_backup_exists():
                text = t("Застосовано: {level} (відкат доступний)", level=t(OPT_LEVELS[level]))
            else:
                text = t("Оптимізація не застосована")
            self.canvas.itemconfig(self.dyn["opt"], text=text)

        # ================================================================
        #  Дії користувача (логіка збережена з попередньої версії)
        # ================================================================
        def _log(self, text: str):
            self.log_lines.append(text)
            del self.log_lines[:-5000]
            try:
                folder = default_game_dir() / "logs"
                folder.mkdir(parents=True, exist_ok=True)
                path = folder / "launcher.log"
                if path.is_file() and path.stat().st_size > 2_000_000:
                    path.replace(folder / "launcher.old.log")
                with open(path, "a", encoding="utf-8", errors="replace") as f:
                    f.write(text + "\n")
            except OSError:
                pass
            if self.log_text is not None:
                try:
                    self.log_text.config(state="normal")
                    self.log_text.insert("end", text + "\n")
                    self.log_text.see("end")
                    self.log_text.config(state="disabled")
                except tk.TclError:
                    self.log_text = None

        def _open_log(self):
            if self.log_win is not None:
                try:
                    self.log_win.deiconify()
                    self.log_win.lift()
                    return
                except tk.TclError:
                    self.log_win = None
            win = tk.Toplevel(self)
            win.title(t("Журнал MyLauncher"))
            dark_titlebar(win)
            win.geometry("760x420")
            txt = tk.Text(win, wrap="word", relief="flat", bd=0, highlightthickness=0, padx=10, pady=8,
                          font=("Consolas" if sys.platform.startswith("win") else "TkFixedFont", 10))
            txt.pack(fill="both", expand=True)
            txt.insert("end", "\n".join(self.log_lines) + ("\n" if self.log_lines else ""))
            txt.config(state="disabled")
            txt.see("end")
            self.log_win, self.log_text = win, txt

            def closed():
                self.log_win, self.log_text = None, None
                win.destroy()

            win.protocol("WM_DELETE_WINDOW", closed)
            self._style_widgets()

        def _pick_java(self):
            path = filedialog.askopenfilename(title=t("Оберіть java / javaw"))
            if path:
                self.var_java.set(path)

        def _pick_skin(self):
            path = filedialog.askopenfilename(title=t("Оберіть скін"), filetypes=[("PNG", "*.png")])
            if not path:
                return
            err = validate_skin(path)
            if err:
                self.error(err, t("Скіни"))
                return
            try:  # копія в папку лаунчера, щоб скін не зник разом із вихідним файлом
                self.var_skin.set(self._store_skin(Path(path).read_bytes(), Path(path).name))
            except OSError as e:
                self.error(str(e))
                return
            self._save_now()
            self._render_ui()

        def _pick_bg(self):
            path = filedialog.askopenfilename(title=t("Оберіть фон"), filetypes=[(t("Зображення"), "*.png *.jpg *.jpeg *.bmp *.webp")])
            if not path:
                return
            try:
                with Image.open(path) as im:
                    im.verify()
            except Exception:
                self.error(t("Не вдалося відкрити це зображення."))
                return
            self.var_bg.set(path)
            self._apply_bg()

        def _clear_bg(self):
            self.var_bg.set("")
            self._apply_bg()

        def _apply_bg(self):
            self.cfg["custom_bg"] = self.var_bg.get().strip()
            save_config(self.cfg)
            self._scenes.clear()
            self._bgcache.clear()
            if self.theme_key == "glass":
                self._relayout()
            else:
                self.info(t("Фон"), t("Фон збережено. Він використовується в темі «Рідке скло»."))

        def _on_anim_toggle(self):
            self.cfg["animations"] = self.var_anim.get()
            save_config(self.cfg)
            self._snow_sync()

        def _make_callback(self) -> dict:
            state = {"max": 1}
            return {
                "setStatus": lambda s: self.msgs.put(("status", s)),
                "setMax": lambda m: state.update(max=max(m, 1)),
                "setProgress": lambda p: self.msgs.put(("progress", p * 100 / state["max"])),
            }

        def _set_busy(self, busy: bool):
            self.busy = busy
            if not busy:
                self.busy_msg = ""
            self._render_ui()

        def _open_dir(self, sub=""):
            d = default_game_dir() / sub if sub else default_game_dir()
            d.mkdir(parents=True, exist_ok=True)
            if sys.platform.startswith("win"):
                os.startfile(d)  # type: ignore[attr-defined]
            elif sys.platform == "darwin":
                subprocess.Popen(["open", str(d)])
            else:
                subprocess.Popen(["xdg-open", str(d)])

        def _refresh_lists(self):
            for lst, sub, exts in ((self.lst_mods, "mods", (".jar",)), (self.lst_packs, "resourcepacks", (".zip",))):
                lst.delete(0, "end")
                d = default_game_dir() / sub
                items = []
                if d.is_dir():
                    for p in sorted(d.iterdir(), key=lambda q: q.name.lower()):
                        if p.is_dir() and sub == "resourcepacks":
                            items.append(p.name + "  " + t("(папка)"))
                        elif p.suffix.lower() in exts:
                            items.append(p.name + ("  " + t("(скін з лаунчера)") if p.name == SKIN_PACK_NAME else ""))
                if not items:
                    items = [t("Поки порожньо. Покладіть файли в папку: {path}", path=d)]
                for it in items:
                    lst.insert("end", it)

        def _reload_versions(self):
            show_snaps = self.var_snap.get()
            self.cfg["show_snapshots"] = show_snaps
            self.busy_msg = self.busy_msg or ""

            def work():
                self.msgs.put(("versions", fetch_versions(show_snaps)))

            threading.Thread(target=work, daemon=True).start()

        def _jvm_key(self) -> str:
            return next((k for k, v in JVM_PROFILES.items() if t(v[0]) == self.var_jvm.get()), "low")

        def _collect_cfg(self) -> dict | None:
            name = self.var_name.get().strip()
            if not valid_username(name):
                self.show_page("home")
                self.error(t("Нікнейм має містити 3-16 символів: латиниця, цифри або _."))
                return None
            if not self.var_version.get():
                self.show_page("home")
                self.error(t("Оберіть версію Minecraft"))
                return None
            skin = self.var_skin.get().strip()
            if skin:
                err = validate_skin(skin)
                if err:
                    self.error(err, t("Скіни"))
                    return None
            cfg = dict(self.cfg)
            cfg.update({
                "username": name, "version": self.var_version.get(), "ram_gb": self.var_ram.get(),
                "show_snapshots": self.var_snap.get(), "java_path": self.var_java.get().strip(),
                "jvm_profile": self._jvm_key(), "high_priority": self.var_prio.get(),
                "close_on_launch": self.var_close.get(), "skin_path": skin, "theme": self.theme_key,
                "animations": self.var_anim.get(), "custom_bg": self.var_bg.get().strip(),
                "skin_model": self._model_key(), "ms_client_id": self.var_client_id.get().strip(),
            })
            return cfg

        def _apply_cfg_updates(self, updates: dict):
            self.cfg.update(updates)
            if "jvm_profile" in updates:
                self.var_jvm.set(t(JVM_PROFILES[self.cfg["jvm_profile"]][0]))
            if "high_priority" in updates:
                self.var_prio.set(bool(updates["high_priority"]))
            if "close_on_launch" in updates:
                self.var_close.set(bool(updates["close_on_launch"]))
            save_config(self.cfg)
            self._refresh_opt_state()

        def _on_optimize(self, level: str):
            version = self.var_version.get() or "1.8.9"
            changes = "\n".join(f"{k} = {v}" for k, v in perf_options(version, level).items())
            profile = {"max": "max", "balanced": "low", "high": "standard"}[level]
            if not self.confirm(t(OPT_LEVELS[level]), t("Буде змінено в options.txt:\n{changes}\n\nПрофіль Java: {jvm}. "
                                                        "Налаштування Windows не змінюються.", changes=changes,
                                                        jvm=t(JVM_PROFILES[profile][0]))):
                return
            try:
                updates = apply_optimization(self.cfg, version, level)
            except Exception as e:  # noqa: BLE001
                self.error(t("Не вдалося застосувати оптимізацію: {e}", e=e))
                return
            self._apply_cfg_updates(updates)
            self._render_ui()
            self.info(t("Готово"), t("Зміни діють з наступного запуску гри. Повернути як було можна кнопкою «Відкотити»."))

        def _on_restore(self):
            try:
                saved = restore_optimization()
            except Exception as e:  # noqa: BLE001
                self.error(t("Не вдалося відкотити: {e}", e=e))
                return
            if saved is None:
                self.info(t("Відкат"), t("Резервної копії нема, відкочувати нічого."))
                return
            self._apply_cfg_updates(saved)
            self._render_ui()
            self.info(t("Відкат"), t("Налаштування гри та лаунчера повернуто до стану до оптимізації."))

        def _on_show_procs(self):
            self._set_text(self.txt_procs, t("Збираю список..."))

            def work():
                self.msgs.put(("procs", top_memory_processes(10)))

            threading.Thread(target=work, daemon=True).start()

        @staticmethod
        def _set_text(widget, text: str):
            widget.config(state="normal")
            widget.delete("1.0", "end")
            widget.insert("end", text)
            widget.config(state="disabled")

        # ---- Forge та інші завантажувачі ----
        def _on_install_loader(self, loader_id: str):
            if self.busy:
                return
            version = self.var_version.get()
            if not version:
                self.error(t("Спершу оберіть версію гри на вкладці «Головна»."))
                return
            cfg = dict(self.cfg, java_path=self.var_java.get().strip())
            self._set_busy(True)
            threading.Thread(target=self._loader_worker, args=(loader_id, base_mc_version(version), cfg), daemon=True).start()

        def _loader_worker(self, loader_id: str, mc_version: str, cfg: dict):
            name = LOADERS[loader_id]
            try:
                Path(default_game_dir()).mkdir(parents=True, exist_ok=True)
                self.msgs.put(("log", t("Встановлюю {name} для {version}... (може зайняти кілька хвилин)", name=name, version=mc_version)))
                installed = install_loader(loader_id, mc_version, cfg, self._make_callback())
                self.msgs.put(("log", t("Готово") + f": {installed}"))
                self.msgs.put(("select", installed))
            except Exception as e:  # noqa: BLE001
                self.msgs.put(("error", friendly_error(e, t("Не вдалося встановити {name}", name=name))))
            finally:
                self.msgs.put(("done", None))

        # ---- запуск ----
        def _on_play(self):
            if self.busy:
                return
            cfg = self._collect_cfg()
            if cfg is None:
                return
            ver = cfg["version"]
            if panorama.is_heavy(ver) and ver not in self._heavy_ok:
                if not self.confirm(t("Вимоглива версія"),
                                    t("Версія {v} вимоглива: на старих або слабких комп'ютерах гра може лагати чи не запуститися. "
                                      "Все одно продовжити?", v=ver)):
                    return
                self._heavy_ok.add(ver)
            self.cfg = cfg
            save_config(cfg)
            self._set_busy(True)
            threading.Thread(target=self._play_worker, args=(dict(cfg), self.pending_server), daemon=True).start()

        def _play_worker(self, cfg: dict, server: tuple | None = None):
            game_dir = str(default_game_dir())
            Path(game_dir).mkdir(parents=True, exist_ok=True)
            if not cfg.get("servers_synced"):  # один раз: сервери, додані до 2.3, з'являються і в списку самої гри
                try:
                    servers.sync_to_game_list(Path(game_dir), list(self.server_list))
                except Exception:  # noqa: BLE001 - список серверів не має заважати запуску
                    pass
                cfg["servers_synced"] = True
                self.msgs.put(("cfg_update", {"servers_synced": True}))
            try:
                if not is_installed(cfg["version"]):
                    self.msgs.put(("log", t("Встановлюю {name}...", name=cfg["version"])))
                    mll.install.install_minecraft_version(cfg["version"], game_dir, callback=self._make_callback())
                    self.msgs.put(("log", t("Встановлення завершено.")))
                try:
                    options = default_game_dir() / "options.txt"
                    if not cfg.get("auto_opt_done") and not options.is_file():
                        updates = apply_optimization(cfg, cfg["version"], "balanced")
                        updates["auto_opt_done"] = True
                        cfg.update(updates)
                        self.msgs.put(("cfg_update", updates))
                        self.msgs.put(("log", t("Увімкнено легку графіку (Баланс). Відкат: Налаштування, Оптимізація.")))
                    elif not cfg.get("auto_opt_done"):
                        self.msgs.put(("cfg_update", {"auto_opt_done": True}))
                    acc_now = self.accounts.get()
                    offline = acc_now is None or acc_now["type"] == "offline"
                    apply_skin(cfg if offline else dict(cfg, skin_path=""))
                    if offline and cfg.get("skin_path"):
                        self.msgs.put(("log", t("Скін підключено.")))
                except Exception as e:  # noqa: BLE001
                    self.msgs.put(("log", t("Не вдалося застосувати налаштування/скін: {e}", e=e)))

                self.msgs.put(("status", t("Запускаю гру...")))
                try:  # якщо вхід не вдався, гру від імені акаунта не запускаємо
                    identity = accounts.launch_identity(self.accounts, default_game_dir(), cfg.get("ms_client_id", ""))
                except accounts.AuthError as e:
                    self.msgs.put(("error", self.explain(e)))
                    return
                cmd = build_command(cfg, identity, server)
                self.msgs.put(("log", t("Старт гри як {name}", name=identity["username"] if identity else cfg["username"])))
                flags = 0
                if sys.platform.startswith("win"):
                    flags = 0x08000000  # CREATE_NO_WINDOW
                    if cfg.get("high_priority"):
                        flags |= 0x00000080  # HIGH_PRIORITY_CLASS
                kwargs = {"creationflags": flags} if flags else {}

                if cfg.get("close_on_launch", True) and not self.friends.enabled:  # друзі бачать гру, поки лаунчер відкритий
                    if sys.platform.startswith("win"):
                        kwargs["creationflags"] = kwargs.get("creationflags", 0) | 0x00000008  # DETACHED_PROCESS
                    subprocess.Popen(cmd, cwd=game_dir, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                     stderr=subprocess.DEVNULL, **kwargs)
                    self.msgs.put(("quit", None))
                    return

                proc = subprocess.Popen(cmd, cwd=game_dir, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                        stdin=subprocess.DEVNULL, text=True, errors="replace", **kwargs)
                self.game_proc = proc
                self.game_state.start(cfg["version"], server)
                self._friends_wake()
                self.msgs.put(("status", t("Гра запущена")))
                for line in proc.stdout:  # type: ignore[union-attr]
                    self.msgs.put(("log", line.rstrip()))
                    if self.game_state.feed(line):
                        self._friends_wake()
                code = proc.wait()
                self.game_state.stop()
                self._friends_wake()
                self.msgs.put(("log", t("Гру закрито (код {code}).", code=code)))
                if code != 0:
                    self.msgs.put(("error", t("Гра завершилась з кодом {code}. Деталі дивіться в журналі.", code=code)))
            except FileNotFoundError:
                self.msgs.put(("error", t("Java не знайдено. Встановіть Java або вкажіть шлях до неї на вкладці «Головна».")))
            except Exception as e:  # noqa: BLE001
                self.msgs.put(("error", friendly_error(e, t("Помилка"))))
            finally:
                self.msgs.put(("done", None))

        # ---- повідомлення з потоків ----
        def _poll(self):
            try:
                while True:
                    kind, data = self.msgs.get_nowait()
                    if kind == "log":
                        self._log(data)
                    elif kind == "status":
                        self.busy_msg = data
                        self._refresh_status()
                    elif kind == "progress":
                        self._set_progress(data)
                    elif kind == "cfg_update":
                        self._apply_cfg_updates(data)
                    elif kind == "procs":
                        if data:
                            lines = [f"{name[:22]:<22}{mb:>7.0f} MB" for name, mb in data]
                            self._set_text(self.txt_procs, "\n".join(lines))
                        else:
                            self._set_text(self.txt_procs, t("Не вдалося отримати список програм."))
                    elif kind == "quit":
                        self._on_close()
                        return
                    elif kind == "select":
                        self.var_version.set(data)
                        self._reload_versions()
                    elif kind == "versions":
                        data = data or list(LIGHT_VERSIONS)
                        self.cmb_version.set_items(data)
                        self.cmb_version.installed = {v for v in data if is_installed(v)}
                        if self.var_version.get() not in data and data:
                            self.var_version.set(next((v for v in LIGHT_VERSIONS if v in data), data[0]))
                        self._refresh_status()
                    elif kind == "call":
                        data()
                    elif kind == "error":
                        self.error(data)
                    elif kind == "done":
                        self._set_progress(0)
                        self._set_busy(False)
            except queue.Empty:
                pass
            self.after(100, self._poll)

        def _on_close(self):
            self.closing = True
            try:
                if self.friends.enabled:
                    self._friends_stop()
                    t_off = threading.Thread(target=self.friends.offline, daemon=True)
                    t_off.start()
                    t_off.join(1.5)
            except Exception:
                pass
            try:
                self._snow_stop()
                cfg = self._collect_silent()
                save_config(cfg)
            except Exception:
                pass
            self.destroy()

        def _collect_silent(self) -> dict:
            cfg = dict(self.cfg)
            cfg.update({
                "username": self.var_name.get().strip() or cfg["username"],
                "version": self.var_version.get(), "ram_gb": self.var_ram.get(),
                "show_snapshots": self.var_snap.get(), "java_path": self.var_java.get().strip(),
                "jvm_profile": self._jvm_key(), "high_priority": self.var_prio.get(),
                "close_on_launch": self.var_close.get(), "skin_path": self.var_skin.get().strip(),
                "theme": self.theme_key, "animations": self.var_anim.get(), "custom_bg": self.var_bg.get().strip(),
                "skin_model": self._model_key(), "ms_client_id": self.var_client_id.get().strip(),
                "bedrock_close": self.var_bclose.get(),
            })
            return cfg

    app = App()
    if not selftest:
        app.mainloop()
        return
    # Самоперевірка збірки: реальний Tk, усі сторінки, теми, мови та списки.
    errors: list = []
    app.report_callback_exception = lambda *exc: errors.append(exc[1])
    app.update()
    for edition in ("java", "bedrock"):
        if app.cfg["edition"] != edition:
            app._set_edition(edition)
        for name in LANGUAGES.values():
            app.var_lang.set(name)
            app._on_language()
            for theme in THEMES:
                app._set_theme(theme)
                for page, _title, _icon in app.PAGES[edition]:
                    app.page = page
                    app._render_ui()
                    app.update()
    app._set_edition("java")
    app.page = "home"
    app._render_ui()
    app.update()
    app.cmb_version.set_items(["1.21.1", "fabric-loader-0.16.0-1.21"])
    app.cmb_version.open()
    app.update()
    app.cmb_version.close()
    app.closing = True
    app.destroy()
    if errors:
        raise errors[0]


def main() -> None:
    if "--selftest" in sys.argv:  # використовується під час збирання
        import traceback

        try:
            run_gui(selftest=True)
        except BaseException:
            Path("selftest.log").write_text(traceback.format_exc(), encoding="utf-8")
            sys.exit(1)
        Path("selftest.log").write_text("OK", encoding="utf-8")
        return
    if sys.platform.startswith("win"):
        try:  # власна іконка на панелі завдань
            import ctypes

            ctypes.windll.shell32.SetCurrentProcessExplicitAppUserModelID("MyLauncher.MyLauncher.2")
        except Exception:
            pass
    run_gui()


if __name__ == "__main__":
    main()
