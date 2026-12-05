"""Розташування ігрових даних MyLauncher 2.1.

Дві окремі речі:
  * папка налаштувань (маленька, не переміщується): %APPDATA%\\MyLauncher
      storage.json          - вказівник на папку гри
      launcher_config.json  - налаштування лаунчера
      config_backups\\       - копії конфігурації перед змінами
  * папка гри (будь-який диск): versions, libraries, assets, mods, saves, accounts.json ...

Усі модулі беруть шлях лише через game_dir(). Вказівник змінюється тільки після
успішного перенесення й перевірки, тому лаунчер не може опинитись у стані
"версії на D:, моди на C:".
"""
from __future__ import annotations

import hashlib
import json
import os
import shutil
import sys
import threading
import time
from pathlib import Path
from typing import Callable

POINTER_NAME = "storage.json"
CONFIG_NAME = "launcher_config.json"
SUBFOLDER = Path("MyLauncher") / "GameData"
# ключові теки Java Edition, які показуємо в інтерфейсі
KEY_FOLDERS = ("versions", "libraries", "assets", "mods", "resourcepacks", "saves",
               "screenshots", "logs", "backups")
# файли, які переносяться навіть у режимі «чиста папка»
CARRY_FILES = ("accounts.json",)
SMALL_FILE = 32 * 1024 * 1024  # файли до цього розміру перевіряються повним SHA-256
EDGE = 1024 * 1024             # у більших хешуються перший і останній мегабайт
RESERVE = 256 * 1024 * 1024    # запас вільного місця


class StorageError(Exception):
    """code: busy, nested, not_empty, not_writable, no_space, same, copy, verify, cancelled, pointer."""

    def __init__(self, code: str, detail: str = ""):
        super().__init__(detail or code)
        self.code, self.detail = code, detail


# ---------------- де що лежить ----------------

def _appdata() -> Path:
    if sys.platform.startswith("win"):
        return Path(os.environ.get("APPDATA") or Path.home())
    if sys.platform == "darwin":
        return Path.home() / "Library" / "Application Support"
    return Path(os.environ.get("XDG_CONFIG_HOME") or Path.home() / ".config")


def settings_dir() -> Path:
    override = os.environ.get("MYLAUNCHER_SETTINGS")
    return Path(override) if override else _appdata() / "MyLauncher"


def legacy_dir() -> Path:
    """Папка MyLauncher 2.0 (там лежали і налаштування, і гра)."""
    override = os.environ.get("MYLAUNCHER_LEGACY")
    if override:
        return Path(override)
    base = Path(os.environ.get("APPDATA") or Path.home()) if sys.platform.startswith("win") else _appdata()
    return base / ".mylauncher"


def pointer_path() -> Path:
    return settings_dir() / POINTER_NAME


def config_path() -> Path:
    return settings_dir() / CONFIG_NAME


def default_location() -> Path:
    """Куди кладемо гру за замовчуванням для нових користувачів."""
    return legacy_dir()


def _atomic_write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + ".tmp")
    tmp.write_text(text, encoding="utf-8")
    os.replace(tmp, path)


# ---------------- поточний шлях ----------------

_current: Path | None = None
_lock = threading.Lock()


def read_pointer() -> Path | None:
    try:
        data = json.loads(pointer_path().read_text(encoding="utf-8-sig"))
        raw = str(data["game_dir"]).strip()
    except (OSError, ValueError, KeyError, TypeError):
        return None
    return Path(raw) if raw else None


def write_pointer(path: Path) -> None:
    _atomic_write(pointer_path(), json.dumps({"game_dir": str(path), "version": 1}, ensure_ascii=False, indent=2))


def migrate_from_2_0() -> bool:
    """Користувачі 2.0: гра лишається там, де була, налаштування копіюються в нову папку.

    Нічого не видаляється й не переноситься автоматично. Повертає True, якщо міграція була потрібна.
    """
    if pointer_path().is_file():
        return False
    old = legacy_dir()
    old_cfg = old / CONFIG_NAME
    if old.is_dir() and (old_cfg.is_file() or (old / "versions").is_dir() or (old / "accounts.json").is_file()):
        if old_cfg.is_file() and not config_path().exists():
            config_path().parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(old_cfg, config_path())
        write_pointer(old)
        return True
    return False


def init() -> Path:
    """Викликається на старті: міграція 2.0, читання вказівника, створення папки."""
    global _current
    with _lock:
        try:
            migrate_from_2_0()
        except OSError:
            pass
        path = read_pointer() or default_location()
        _current = path
        return path


def game_dir() -> Path:
    with _lock:
        cur = _current
    return cur if cur is not None else init()


def set_game_dir(path: Path) -> None:
    """Зберегти вказівник і перемкнути весь лаунчер. Піднімає OSError, якщо вказівник не записався."""
    global _current
    write_pointer(path)
    with _lock:
        _current = path


def use_temporarily(path: Path) -> None:
    """Тимчасово працювати з іншою папкою (диск відключений). Вказівник у файлі не змінюється."""
    global _current
    with _lock:
        _current = path


def is_available(path: Path | None = None) -> bool:
    """False, якщо диск з папкою гри відключений."""
    p = path or game_dir()
    anchor = Path(p.anchor) if p.anchor else p
    return anchor.exists()


# ---------------- місце на диску ----------------

def nearest_existing(path: Path) -> Path:
    p = path
    while not p.exists():
        if p.parent == p:
            break
        p = p.parent
    return p


def free_space(path: Path) -> int:
    try:
        return shutil.disk_usage(nearest_existing(path)).free
    except OSError:
        return 0


def list_files(root: Path) -> list[tuple[Path, int]]:
    """Усі файли (відносний шлях, розмір). Символічні посилання не розкриваються."""
    out: list[tuple[Path, int]] = []
    if not root.is_dir():
        return out
    for dirpath, dirnames, filenames in os.walk(root, followlinks=False):
        for name in filenames:
            p = Path(dirpath) / name
            try:
                if p.is_symlink():
                    continue
                out.append((p.relative_to(root), p.stat().st_size))
            except OSError:
                continue
    return out


def used_space(root: Path) -> int:
    return sum(size for _p, size in list_files(root))


def folder_sizes(root: Path) -> dict[str, int]:
    """Розмір ключових тек: {'saves': байти, ..., 'other': байти}."""
    sizes = {k: 0 for k in KEY_FOLDERS}
    sizes["other"] = 0
    for rel, size in list_files(root):
        top = rel.parts[0] if len(rel.parts) > 1 else ""
        sizes[top if top in sizes else "other"] += size
    return sizes


def human(n: float) -> str:
    n = float(n)
    for unit in ("Б", "КБ", "МБ", "ГБ", "ТБ"):
        if n < 1024 or unit == "ТБ":
            return f"{n:.0f} {unit}" if unit == "Б" else f"{n:.1f} {unit}"
        n /= 1024
    return f"{n:.1f} ТБ"


# ---------------- перевірка цільової папки ----------------

def _inside(child: Path, parent: Path) -> bool:
    try:
        c, p = child.resolve(), parent.resolve()
    except OSError:
        c, p = child.absolute(), parent.absolute()
    return c == p or p in c.parents


def suggest_target(chosen: str | Path) -> Path:
    """Корінь диска (D:\\) або непорожню чужу папку не займаємо: додаємо MyLauncher\\GameData."""
    p = Path(chosen)
    if p.parent == p:
        return p / SUBFOLDER
    try:
        if p.is_dir() and any(p.iterdir()):
            return p / SUBFOLDER
    except OSError:
        pass
    return p


def check_target(new: Path, old: Path, need_bytes: int = 0, require_empty: bool = True) -> None:
    """Піднімає StorageError з кодом причини, якщо сюди переносити не можна."""
    if _same(new, old):
        raise StorageError("same")
    if _inside(new, old) or _inside(old, new):
        raise StorageError("nested")
    if new.exists():
        if not new.is_dir():
            raise StorageError("not_writable")
        if require_empty and any(new.iterdir()):
            raise StorageError("not_empty")
    probe_dir = nearest_existing(new)
    try:
        probe = probe_dir / f".mylauncher_probe_{os.getpid()}"
        probe.write_text("x")
        probe.unlink()
    except OSError as e:
        raise StorageError("not_writable", str(e)) from e
    if need_bytes and free_space(new) < need_bytes + RESERVE:
        raise StorageError("no_space")


def _same(a: Path, b: Path) -> bool:
    try:
        return a.resolve() == b.resolve()
    except OSError:
        return a.absolute() == b.absolute()


# ---------------- резервна копія конфігурації ----------------

def backup_config(old_game_dir: Path) -> Path:
    """Копія вказівника, налаштувань та акаунтів у settings_dir/config_backups/<час>."""
    dest = settings_dir() / "config_backups" / time.strftime("%Y%m%d-%H%M%S")
    dest.mkdir(parents=True, exist_ok=True)
    for src in (pointer_path(), config_path(), old_game_dir / "accounts.json", old_game_dir / "servers.json"):
        if src.is_file():
            shutil.copy2(src, dest / src.name)
    return dest


# ---------------- перенесення ----------------

def _digest(path: Path, size: int) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        if size <= SMALL_FILE:
            for chunk in iter(lambda: f.read(1024 * 1024), b""):
                h.update(chunk)
        else:
            h.update(f.read(EDGE))
            f.seek(max(0, size - EDGE))
            h.update(f.read(EDGE))
    return h.hexdigest()


def verify_copy(src_root: Path, dst_root: Path, files: list[tuple[Path, int]],
                progress: Callable[[str, float], None] | None = None,
                cancel: threading.Event | None = None) -> None:
    """Розмір усіх файлів + SHA-256 (малі повністю, великі за краями). StorageError('verify') при розбіжності."""
    total = max(1, len(files))
    for i, (rel, size) in enumerate(files):
        if cancel is not None and cancel.is_set():
            raise StorageError("cancelled")
        a, b = src_root / rel, dst_root / rel
        try:
            ok = b.is_file() and b.stat().st_size == size == a.stat().st_size and _digest(a, size) == _digest(b, size)
        except OSError as e:
            raise StorageError("verify", f"{rel}: {e}") from e
        if not ok:
            raise StorageError("verify", str(rel))
        if progress and i % 25 == 0:
            progress("verify", (i + 1) / total)


def transfer(old: Path, new: Path, mode: str = "move",
             progress: Callable[[str, float], None] | None = None,
             cancel: threading.Event | None = None) -> dict:
    """Переносить дані й перемикає вказівник.

    mode="move"  - копіює всю папку гри, перевіряє, потім перемикає вказівник;
    mode="clean" - порожня нова папка (переноситься лише accounts.json).
    Оригінали не видаляються: це окремий крок delete_old(). Невдача або скасування прибирає лише те,
    що створено тут, і залишає вказівник на старій папці.
    Повертає {"files": [...відносні шляхи...], "backup": Path}.
    """
    files: list[tuple[Path, int]]
    if mode == "move":
        files = list_files(old)
    elif mode == "clean":
        files = [(Path(n), (old / n).stat().st_size) for n in CARRY_FILES if (old / n).is_file()]
    else:
        raise ValueError(mode)
    need = sum(s for _p, s in files)
    check_target(new, old, need if mode == "move" else 0)

    backup = backup_config(old)
    prev_pointer = read_pointer()
    created_dirs: list[Path] = []
    created_files: list[Path] = []
    p = new
    while not p.exists():
        created_dirs.append(p)
        p = p.parent
    new.mkdir(parents=True, exist_ok=True)
    total = max(1, need)
    done = 0
    try:
        for rel, size in files:
            if cancel is not None and cancel.is_set():
                raise StorageError("cancelled")
            dst = new / rel
            if not dst.parent.exists():
                d = dst.parent
                while not d.exists() and d != new:
                    created_dirs.append(d)
                    d = d.parent
                dst.parent.mkdir(parents=True, exist_ok=True)
            try:
                created_files.append(dst)
                shutil.copy2(old / rel, dst)
            except OSError as e:
                raise StorageError("copy", f"{rel}: {e}") from e
            done += size
            if progress:
                progress("copy", done / total * 0.8)  # копіювання - 80% шкали
        if mode == "move":
            verify_copy(old, new, files, (lambda s, f: progress(s, 0.8 + f * 0.2)) if progress else None, cancel)
        try:
            set_game_dir(new)
        except OSError as e:
            raise StorageError("pointer", str(e)) from e
    except BaseException as exc:
        _rollback(created_files, created_dirs, prev_pointer, old)
        if isinstance(exc, (StorageError, KeyboardInterrupt)):
            raise
        raise StorageError("copy", str(exc)) from exc
    return {"files": [str(p) for p, _s in files], "backup": backup}


def _rollback(created_files: list[Path], created_dirs: list[Path], prev_pointer: Path | None, old: Path) -> None:
    global _current
    for f in created_files:
        try:
            f.unlink()
        except OSError:
            pass
    # від глибоких до мілких
    for d in sorted(created_dirs, key=lambda x: len(x.parts), reverse=True):
        try:
            d.rmdir()
        except OSError:
            pass
    try:
        if prev_pointer is not None:
            write_pointer(prev_pointer)
        else:
            pointer_path().unlink(missing_ok=True)
    except OSError:
        pass
    with _lock:
        _current = prev_pointer or old


def delete_old(old: Path, files: list[str], new: Path) -> int:
    """Видаляє зі старої папки тільки перевірені та перенесені файли, потім порожні теки.

    Нічого не робить, якщо нова папка недоступна або вказівник не на ній. Повертає кількість видалених файлів.
    """
    if _same(game_dir(), old) or not _same(game_dir(), new) or _inside(new, old) or _inside(old, new):
        return 0
    removed = 0
    for rel in files:
        src, dst = old / rel, new / rel
        try:
            if dst.is_file() and src.is_file() and src.stat().st_size == dst.stat().st_size:
                src.unlink()
                removed += 1
        except OSError:
            continue
    for dirpath, _dirs, _files in os.walk(old, topdown=False):
        try:
            Path(dirpath).rmdir() if Path(dirpath) != old else None
        except OSError:
            pass
    return removed


def rebase_path(value: str, old: Path, new: Path) -> str:
    """Шлях у конфігу, що лежить усередині старої папки гри, переписуємо на нову."""
    if not value:
        return value
    try:
        rel = Path(value).relative_to(old)
    except ValueError:
        return value
    return str(new / rel)
