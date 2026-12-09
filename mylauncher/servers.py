"""Збережені сервери та перевірка доступності (Java ping і Bedrock RakNet ping)."""
import json
import socket
import struct
import time
import urllib.parse
from pathlib import Path

DEFAULT_PORT = {"java": 25565, "bedrock": 19132}
_MAGIC = bytes.fromhex("00ffff00fefefefefdfdfdfd12345678")


def parse_address(text: str, edition: str) -> tuple[str, int]:
    text = text.strip()
    host, port = text, DEFAULT_PORT[edition]
    if text.count(":") == 1:
        host, raw = text.split(":")
        if not raw.isdigit() or not 0 < int(raw) < 65536:
            raise ValueError("port")
        port = int(raw)
    if not host or any(c.isspace() or c in "/\\|?&:" for c in host):
        raise ValueError("host")
    return host, port


def load(folder: Path) -> list[dict]:
    try:
        return json.loads((folder / "servers.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return []


def save(folder: Path, items: list[dict]) -> None:
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "servers.json").write_text(json.dumps(items, ensure_ascii=False, indent=2), encoding="utf-8")


def _varint(n: int) -> bytes:
    out = bytearray()
    while True:
        b, n = n & 0x7F, n >> 7
        out.append(b | (0x80 if n else 0))
        if not n:
            return bytes(out)


def _read_varint(f) -> int:
    value = 0
    for shift in range(0, 35, 7):
        b = f.read(1)
        if not b:
            raise OSError("closed")
        value |= (b[0] & 0x7F) << shift
        if not b[0] & 0x80:
            return value
    raise OSError("bad varint")


def ping_java(host: str, port: int, timeout: float = 4) -> dict:
    start = time.time()
    with socket.create_connection((host, port), timeout) as s:
        name = host.encode("idna")
        hs = b"\x00" + _varint(767) + _varint(len(name)) + name + struct.pack(">H", port) + b"\x01"
        s.sendall(_varint(len(hs)) + hs + b"\x01\x00")
        f = s.makefile("rb")
        _read_varint(f)
        _read_varint(f)
        size = _read_varint(f)
        if size > 1 << 20:
            raise OSError("too big")
        data = json.loads(f.read(size))
    players = data.get("players", {})
    return {"online": players.get("online", 0), "max": players.get("max", 0),
            "version": data.get("version", {}).get("name", ""), "ms": int((time.time() - start) * 1000)}


def ping_bedrock(host: str, port: int, timeout: float = 4) -> dict:
    start = time.time()
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.settimeout(timeout)
        s.sendto(b"\x01" + struct.pack(">q", int(start * 1000)) + _MAGIC + struct.pack(">q", 2), (host, port))
        data, _ = s.recvfrom(4096)
    if len(data) < 35 or data[0] != 0x1C:
        raise OSError("bad reply")
    f = data[35:].decode("utf-8", "replace").split(";")
    if len(f) < 6:
        raise OSError("bad reply")
    return {"online": f[4], "max": f[5], "version": f[3], "ms": int((time.time() - start) * 1000)}


def java_join_args(host: str, port: int, version: str) -> list[str]:
    """Аргументи швидкого підключення: quickPlay з 1.20, раніше --server/--port."""
    parts = version.split(".")
    old = parts[0] == "1" and len(parts) > 1 and parts[1].split("-")[0].isdigit() and int(parts[1].split("-")[0]) < 20
    return ["--server", host, "--port", str(port)] if old else ["--quickPlayMultiplayer", f"{host}:{port}"]


def bedrock_add_uri(name: str, host: str, port: int, scheme: str = "minecraft") -> str:
    return f"{scheme}://?addExternalServer={urllib.parse.quote(name.replace('|', ' '))}|{host}:{port}"


# ---------------- список серверів самої гри (Java: servers.dat) ----------------
# Файл у форматі NBT без стиснення. Читаємо його повністю, додаємо лише свій запис і пишемо назад: чужі записи та
# невідомі поля (іконки, hidden тощо) лишаються як були. Якщо файл не вдалося розібрати, ми його НЕ чіпаємо.

import shutil  # noqa: E402
import struct as _struct  # noqa: E402

_NUM = {1: ">b", 2: ">h", 3: ">i", 4: ">q", 5: ">f", 6: ">d"}
_MAX_DAT = 8 << 20


class _Reader:
    def __init__(self, data: bytes):
        self.data, self.pos = data, 0

    def take(self, n: int) -> bytes:
        if n < 0 or self.pos + n > len(self.data):
            raise ValueError("nbt: обрізано")
        chunk = self.data[self.pos:self.pos + n]
        self.pos += n
        return chunk

    def unpack(self, fmt: str):
        return _struct.unpack(fmt, self.take(_struct.calcsize(fmt)))[0]


def _read_payload(r: _Reader, tid: int, depth: int = 0):
    if depth > 32:
        raise ValueError("nbt: завглибоко")
    if tid in _NUM:
        return r.unpack(_NUM[tid])
    if tid == 7:
        return r.take(r.unpack(">i"))
    if tid == 8:
        return r.take(r.unpack(">H"))  # лишаємо байти як є: модифікований UTF-8 не псуємо
    if tid == 9:
        item, count = r.unpack(">b"), r.unpack(">i")
        if count < 0 or (count and item == 0):
            raise ValueError("nbt: список")
        return item, [_read_payload(r, item, depth + 1) for _ in range(count)]
    if tid == 10:
        out = {}
        while True:
            sub = r.unpack(">b")
            if sub == 0:
                return out
            name = r.take(r.unpack(">H"))
            out[name] = (sub, _read_payload(r, sub, depth + 1))
    if tid == 11:
        return r.take(4 * r.unpack(">i"))
    if tid == 12:
        return r.take(8 * r.unpack(">i"))
    raise ValueError("nbt: невідомий тег")


def _write_payload(tid: int, value, out: bytearray) -> None:
    if tid in _NUM:
        out += _struct.pack(_NUM[tid], value)
    elif tid == 7:
        out += _struct.pack(">i", len(value)) + value
    elif tid == 8:
        out += _struct.pack(">H", len(value)) + value
    elif tid == 9:
        item, values = value
        out += _struct.pack(">bi", item, len(values))
        for v in values:
            _write_payload(item, v, out)
    elif tid == 10:
        for name, (sub, v) in value.items():
            out += _struct.pack(">bH", sub, len(name)) + name
            _write_payload(sub, v, out)
        out += b"\x00"
    elif tid == 11:
        out += _struct.pack(">i", len(value) // 4) + value
    elif tid == 12:
        out += _struct.pack(">i", len(value) // 8) + value
    else:
        raise ValueError("nbt: невідомий тег")


def _mutf8(text: str) -> bytes:
    """Рядок у «модифікованому UTF-8» Java (NUL як C0 80, символи поза BMP парою сурогатів)."""
    units = text.encode("utf-16-be", "surrogatepass")
    out = bytearray()
    for i in range(0, len(units), 2):
        ch = _struct.unpack(">H", units[i:i + 2])[0]
        out += b"\xc0\x80" if ch == 0 else chr(ch).encode("utf-8", "surrogatepass")
    return bytes(out)


def _text(raw: bytes) -> str:
    return raw.decode("utf-8", "replace")


def _dat_load(folder: Path):
    """(кореневий тег, список записів) або None, якщо файл є, але його не вдалося розібрати."""
    path = Path(folder) / "servers.dat"
    if not path.exists():
        root = {b"servers": (9, (10, []))}
        return root, root[b"servers"][1][1]
    try:
        if path.stat().st_size > _MAX_DAT:
            return None
        r = _Reader(path.read_bytes())
        if r.unpack(">b") != 10:
            return None
        r.take(r.unpack(">H"))
        root = _read_payload(r, 10)
    except (OSError, ValueError, _struct.error):
        return None
    tag = root.get(b"servers")
    if tag is None:
        root[b"servers"] = (9, (10, []))
    elif tag[0] != 9 or tag[1][0] not in (0, 10):
        return None
    elif tag[1][0] == 0:
        root[b"servers"] = (9, (10, []))
    return root, root[b"servers"][1][1]


def _dat_save(folder: Path, root: dict) -> None:
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    path = folder / "servers.dat"
    out = bytearray(b"\x0a\x00\x00")
    _write_payload(10, root, out)
    backup = folder / "servers.dat.mylauncher.bak"
    if path.exists() and not backup.exists():
        shutil.copy2(path, backup)  # одна копія до нашої першої зміни
    tmp = folder / "servers.dat.tmp"
    tmp.write_bytes(bytes(out))
    tmp.replace(path)


def _same(entry_ip: str, host: str, port: int) -> bool:
    ip = entry_ip.strip().lower()
    if ip.endswith(":25565"):
        ip = ip[:-6]
    want = host.strip().lower() if port == 25565 else f"{host.strip().lower()}:{port}"
    return ip == want


def game_list(folder: Path) -> list[dict] | None:
    """Записи списку серверів гри: [{'name', 'ip'}]. None, якщо файл не вдалося прочитати."""
    loaded = _dat_load(folder)
    if loaded is None:
        return None
    return [{"name": _text(e.get(b"name", (8, b""))[1]), "ip": _text(e.get(b"ip", (8, b""))[1])} for e in loaded[1]]


def add_to_game_list(folder: Path, name: str, host: str, port: int) -> str:
    """Додає сервер у servers.dat. Повертає 'added', 'exists' або 'unreadable' (файл пошкоджений: не чіпали)."""
    loaded = _dat_load(folder)
    if loaded is None:
        return "unreadable"
    root, entries = loaded
    if any(_same(_text(e.get(b"ip", (8, b""))[1]), host, port) for e in entries):
        return "exists"
    ip = host if port == 25565 else f"{host}:{port}"
    entries.append({b"ip": (8, _mutf8(ip)), b"name": (8, _mutf8(name or host))})
    try:
        _dat_save(folder, root)
    except OSError:
        return "unreadable"
    return "added"


def remove_from_game_list(folder: Path, name: str, host: str, port: int) -> bool:
    """Прибирає запис, тільки якщо збігаються і адреса, і назва (чужі записи не чіпаємо)."""
    loaded = _dat_load(folder)
    if loaded is None:
        return False
    root, entries = loaded
    keep = [e for e in entries if not (_same(_text(e.get(b"ip", (8, b""))[1]), host, port)
                                      and _text(e.get(b"name", (8, b""))[1]) == (name or host))]
    if len(keep) == len(entries):
        return False
    root[b"servers"] = (9, (10, keep))
    try:
        _dat_save(folder, root)
    except OSError:
        return False
    return True


def sync_to_game_list(folder: Path, items: list[dict]) -> int:
    """Дописує в список гри всі Java-сервери лаунчера, яких там ще нема. Повертає, скільки додано."""
    added = 0
    for s in items:
        if s.get("edition") == "java" and add_to_game_list(folder, s["name"], s["host"], s["port"]) == "added":
            added += 1
    return added
