"""Java Edition: типи версій, завантажувачі, RAM, резервні копії."""
import json
import re
import time
import zipfile
from pathlib import Path

LOADERS = {"forge": "Forge", "fabric": "Fabric", "neoforge": "NeoForge", "quilt": "Quilt"}
CATEGORIES = ("all", "installed", "release", "snapshot", "forge", "fabric", "neoforge", "quilt", "old")


def version_kind(version_id: str, types: dict | None = None) -> str:
    low = version_id.lower()
    for key in ("neoforge", "fabric", "quilt", "forge"):  # neoforge раніше за forge
        if key in low:
            return key
    kind = (types or {}).get(version_id, "")
    if kind in ("old_beta", "old_alpha"):
        return "old"
    if kind in ("release", "snapshot"):
        return kind
    return "release" if re.fullmatch(r"\d+\.\d+(\.\d+)?", version_id) else "snapshot"


def base_version(version_id: str, game_dir: Path) -> str:
    """Версія ванільної гри, на якій побудовано профіль (за inheritsFrom, інакше за назвою)."""
    try:
        data = json.loads((game_dir / "versions" / version_id / f"{version_id}.json").read_text(encoding="utf-8"))
        if data.get("inheritsFrom"):
            return data["inheritsFrom"]
    except (OSError, ValueError):
        pass
    if version_id.startswith(("fabric-loader-", "quilt-loader-")):
        return version_id.split("-", 3)[-1]
    if "-forge-" in version_id:
        return version_id.split("-forge-")[0]
    m = re.match(r"neoforge-(\d+)\.(\d+)", version_id)
    if m:
        a, b = int(m.group(1)), int(m.group(2))
        if a >= 26:
            return f"{a}.{b}"
        return f"1.{a}.{b}" if b else f"1.{a}"
    return version_id


def resource_pack_version(version_id: str, game_dir: Path) -> int | None:
    """Номер формату ресурспака прямо з jar встановленої гри (точніше за таблицю)."""
    base = base_version(version_id, game_dir)
    try:
        with zipfile.ZipFile(game_dir / "versions" / base / f"{base}.jar") as z:
            pv = json.loads(z.read("version.json"))["pack_version"]
        if isinstance(pv, int):
            return pv
        value = pv.get("resource_major", pv.get("resource"))
        return int(value) if value is not None else None
    except (OSError, KeyError, ValueError, zipfile.BadZipFile):
        return None


def recommended_ram(total_gb: float, max_allowed: int, modded: bool = False) -> int:
    if total_gb <= 0:
        return min(2, max_allowed)
    if total_gb < 6:
        base = 2
    elif total_gb < 12:
        base = 3
    elif total_gb < 24:
        base = 4
    else:
        base = 6
    return max(1, min(max_allowed, base + (1 if modded else 0)))


_BACKUP_FILES = ("launcher_config.json", "options.txt", "servers.json", "optimizer_backup.json")


def create_backup(game_dir: Path, tag: str = "manual") -> Path:
    """Архів налаштувань. Паролі й токени (accounts.json) навмисно не входять."""
    folder = game_dir / "backups"
    folder.mkdir(parents=True, exist_ok=True)
    out = folder / f"settings-{time.strftime('%Y%m%d-%H%M%S')}-{tag}.zip"
    n = 1
    while out.exists():
        n += 1
        out = out.with_name(f"{out.stem.split('~')[0]}~{n}.zip")
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        for name in _BACKUP_FILES:
            if (game_dir / name).is_file():
                z.write(game_dir / name, name)
    return out


def restore_backup(game_dir: Path, archive: Path) -> list[str]:
    """Відновлює лише відомі файли. Спершу зберігає поточний стан."""
    with zipfile.ZipFile(archive) as z:
        names = [n for n in z.namelist() if n in _BACKUP_FILES]
        if not names:
            raise ValueError("empty backup")
        data = {n: z.read(n) for n in names}
    create_backup(game_dir, "before-restore")
    for name, content in data.items():
        (game_dir / name).write_bytes(content)
    return names
