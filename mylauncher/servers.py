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
