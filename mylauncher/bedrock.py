"""Bedrock Edition: лише офіційні механізми Windows, Microsoft Store та самої гри."""
import json
import os
import subprocess
import sys
import zipfile
from pathlib import Path

PACKAGES = {"release": "Microsoft.MinecraftUWP", "preview": "Microsoft.MinecraftWindowsBeta"}
SCHEMES = {"release": "minecraft", "preview": "minecraft-preview"}
STORE_URL = "ms-windows-store://pdp/?ProductId=9NBLGGH2JHXJ"
XBOX_URL = "https://www.xbox.com/games/store/minecraft-for-windows/9nblggh2jhxj"


def is_windows() -> bool:
    return sys.platform.startswith("win")


def parse_appx(output: str) -> dict:
    """{'release': '1.x', ...} з JSON від Get-AppxPackage."""
    output = output.strip()
    if not output:
        return {}
    data = json.loads(output)
    items = data if isinstance(data, list) else [data]
    found = {}
    for item in items:
        for edition, name in PACKAGES.items():
            if item.get("Name") == name:
                found[edition] = str(item.get("Version", ""))
    return found


def detect() -> dict:
    """Встановлені редакції. Помилка PowerShell піднімається, а не видається за «не встановлено»."""
    if not is_windows():
        raise OSError("windows only")
    names = ",".join(f"'{n}'" for n in PACKAGES.values())
    cmd = f"@({names}) | ForEach-Object {{ Get-AppxPackage -Name $_ }} | Select-Object Name,Version | ConvertTo-Json -Compress"
    out = subprocess.check_output(["powershell", "-NoProfile", "-NonInteractive", "-Command", cmd],
                                  text=True, errors="replace", timeout=40, creationflags=0x08000000,
                                  stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return parse_appx(out)


def open_uri(uri: str) -> None:
    os.startfile(uri)  # type: ignore[attr-defined]


def launch(edition: str = "release") -> None:
    open_uri(f"{SCHEMES[edition]}://")


def data_dir(edition: str = "release") -> Path | None:
    """Папка com.mojang: нова (GDK) або стара (UWP)."""
    folder = "Minecraft Bedrock" if edition == "release" else "Minecraft Bedrock Preview"
    new = Path(os.environ.get("APPDATA", "")) / folder / "Users" / "Shared" / "games" / "com.mojang"
    family = PACKAGES[edition] + "_8wekyb3d8bbwe"
    old = Path(os.environ.get("LOCALAPPDATA", "")) / "Packages" / family / "LocalState" / "games" / "com.mojang"
    return next((p for p in (new, old) if p.is_absolute() and p.is_dir()), None)


def check_pack(path: Path) -> list[str]:
    """Назви паків у .mcpack/.mcaddon. ValueError, якщо файл не схожий на пак."""
    if path.suffix.lower() not in (".mcpack", ".mcaddon"):
        raise ValueError("extension")
    try:
        with zipfile.ZipFile(path) as z:
            names = z.namelist()
            found = []
            for n in names:
                if n.replace("\\", "/").split("/")[-1] == "manifest.json":
                    try:
                        found.append(str(json.loads(z.read(n).decode("utf-8-sig"))["header"]["name"]))
                    except (ValueError, KeyError, TypeError):
                        found.append(n)
            found += [n for n in names if n.lower().endswith(".mcpack")]
    except zipfile.BadZipFile as e:
        raise ValueError("zip") from e
    if not found:
        raise ValueError("manifest")
    return found


def import_pack(path: Path) -> None:
    """Імпорт виконує сама гра: відкриваємо файл, і Minecraft його приймає."""
    check_pack(path)
    os.startfile(path)  # type: ignore[attr-defined]


# Підпапки com.mojang: (тека, підпис для інтерфейсу)
SUBFOLDERS = (("minecraftWorlds", "Світи"), ("resource_packs", "Ресурспаки"),
              ("behavior_packs", "Behavior-паки"), ("skin_packs", "Скіни"))


def real_location(path: Path) -> Path | None:
    """Якщо папка є посиланням (junction або symlink) на інший диск, повертає справжній шлях."""
    try:
        real = path.resolve()
    except OSError:
        return None
    return real if real != path.absolute() else None


def data_info(edition: str = "release") -> dict:
    """Де лежать дані Bedrock. Лише читає, нічого не змінює. {'root', 'real', 'folders': {name: Path}}."""
    root = data_dir(edition)
    return {"root": root, "real": real_location(root) if root else None,
            "folders": {name: root / name for name, _label in SUBFOLDERS} if root else {}}
