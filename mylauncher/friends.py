"""Друзі: клієнт сервера статусів (server/presence_server.py), розбір журналу гри, вибір версії для приєднання."""
from __future__ import annotations

import json
import re
import threading
import time
from pathlib import Path

import requests

from . import accounts

# Адреса вашого сервера статусів. Якщо вписати її тут перед збіркою, у всіх користувачів вона буде за замовчуванням.
DEFAULT_SERVER = "https://ehsqmvwaxhuldqukhfdh.supabase.co"
# Якщо сервер статусів стоїть на Supabase: DEFAULT_SERVER = "https://xxxx.supabase.co", а тут публічний ключ
# (Project Settings -> API Keys: "Publishable key" або "anon"). Він публічний за задумом: доступ до даних дають лише функції ml_*.
DEFAULT_KEY = "sb_publishable_kBaTgkSrnhNzSQvGjKKvwQ_flR3caVc"
TIMEOUT = 8

# Відповідність адрес власного сервера (server/presence_server.py) функціям Supabase (server/supabase/schema.sql).
RPC = {
    "/v1/register": ("ml_register", lambda b, tok: {"p_name": b.get("name", "")}),
    "/v1/presence": ("ml_sync", lambda b, tok: {"p_token": tok, "p_status": b}),
    "/v1/friends/request": ("ml_request", lambda b, tok: {"p_token": tok, "p_code": b.get("code", "")}),
    "/v1/friends/accept": ("ml_accept", lambda b, tok: {"p_token": tok, "p_id": b.get("id", "")}),
    "/v1/friends/decline": ("ml_decline", lambda b, tok: {"p_token": tok, "p_id": b.get("id", "")}),
    "/v1/friends/remove": ("ml_remove", lambda b, tok: {"p_token": tok, "p_id": b.get("id", "")}),
    "/v1/delete": ("ml_delete", lambda b, tok: {"p_token": tok}),
    "/v1/friends": ("ml_overview", lambda b, tok: {"p_token": tok}),
}


class FriendsError(Exception):
    """code: no_server, network, unauthorized, not_found, already, self, rate, limit, bad_name, other."""

    def __init__(self, code: str, detail: str = ""):
        super().__init__(detail or code)
        self.code, self.detail = code, detail


def normalize_url(url: str) -> str:
    url = (url or "").strip().rstrip("/")
    if url and "://" not in url:
        url = "https://" + url
    return url


class FriendsClient:
    """Налаштування друзів (friends.json у папці гри) і виклики сервера."""

    def __init__(self, folder: Path, session=None):
        self.path = folder / "friends.json"
        self.http = session or requests
        self.data = {"server": DEFAULT_SERVER, "id": "", "code": "", "name": "", "token": "", "sealed": "",
                     "share_server": True, "enabled": False, "key": DEFAULT_KEY}
        try:
            saved = json.loads(self.path.read_text(encoding="utf-8"))
            self.data.update({k: v for k, v in saved.items() if k in self.data})
        except (OSError, ValueError):
            pass
        self._token = self.data["token"] or accounts.unseal(self.data["sealed"]).get("t", "")
        self._sync_cache: tuple[float, dict] | None = None  # відповідь ml_sync: містить і список друзів

    # ---- стан ----
    @property
    def server(self) -> str:
        return self.data["server"]

    @property
    def registered(self) -> bool:
        return bool(self._token and self.data["server"])

    @property
    def enabled(self) -> bool:
        return self.registered and bool(self.data["enabled"])

    def save(self) -> None:
        sealed = accounts.seal({"t": self._token}) if self._token else ""
        out = dict(self.data, sealed=sealed, token="" if sealed else self._token)  # поза Windows токен лишається в файлі
        self.path.parent.mkdir(parents=True, exist_ok=True)
        tmp = self.path.with_suffix(".tmp")
        tmp.write_text(json.dumps(out, ensure_ascii=False, indent=2), encoding="utf-8")
        tmp.replace(self.path)

    def set_server(self, url: str, key: str | None = None) -> None:
        """Адреса власного сервера або Supabase. Для Supabase ключ можна дописати через #: https://xxx.supabase.co#КЛЮЧ"""
        url, _, inline = (url or "").partition("#")
        url = normalize_url(url)
        if key is None:
            key = inline.strip() or (DEFAULT_KEY if url and url == normalize_url(DEFAULT_SERVER) else "")
        if url != self.data["server"] or key != self.data["key"]:  # інший сервер: старий акаунт там не діє
            self.data.update(server=url, key=key, id="", code="", token="", sealed="", enabled=False)
            self._token = ""
            self._sync_cache = None
        self.save()

    def forget(self) -> None:
        self.data.update(id="", code="", token="", sealed="", enabled=False)
        self._token = ""
        self._sync_cache = None
        self.save()

    # ---- HTTP ----
    def _call_rpc(self, path: str, body: dict | None, timeout: float) -> dict:
        """Те саме, що _call, але через Supabase: POST /rest/v1/rpc/<функція>. Помилки приходять як {"error": код}."""
        name, build = RPC.get(path, (None, None))
        if not name:
            raise FriendsError("other", path)
        if path == "/v1/friends" and self._sync_cache and time.monotonic() - self._sync_cache[0] < 10:
            data, self._sync_cache = self._sync_cache[1], None  # щойно прийшло разом зі статусом: другий запит не потрібен
            return data
        try:
            r = self.http.request("POST", f"{self.data['server']}/rest/v1/rpc/{name}", json=build(body or {}, self._token),
                                  headers={"apikey": self.data["key"]}, timeout=timeout)
        except requests.RequestException as e:
            raise FriendsError("network", str(e)) from e
        try:
            payload = r.json()
        except ValueError:
            payload = {}
        if r.status_code != 200 or not isinstance(payload, dict):
            raise FriendsError("rate" if r.status_code == 429 else "other", f"HTTP {r.status_code}")
        if payload.get("error"):
            raise FriendsError(str(payload["error"]))
        if path == "/v1/presence":
            self._sync_cache = (time.monotonic(), payload)
            return {"ok": True, "now": payload.get("now", 0)}
        return payload

    def _call(self, method: str, path: str, body: dict | None = None, auth: bool = True, timeout: float = TIMEOUT) -> dict:
        if not self.data["server"]:
            raise FriendsError("no_server")
        if self.data["key"]:
            return self._call_rpc(path, body, timeout)
        headers = {"Authorization": f"Bearer {self._token}"} if auth else {}
        try:
            r = self.http.request(method, self.data["server"] + path, json=body if method == "POST" else None,
                                  headers=headers, timeout=timeout)
        except requests.RequestException as e:
            raise FriendsError("network", str(e)) from e
        try:
            payload = r.json()
        except ValueError:
            payload = {}
        if r.status_code == 200:
            return payload
        code = payload.get("error", "") if isinstance(payload, dict) else ""
        if r.status_code == 401:
            code = "unauthorized"
        elif r.status_code == 429:
            code = "rate"
        raise FriendsError(code or "other", f"HTTP {r.status_code}")

    def register(self, name: str) -> dict:
        data = self._call("POST", "/v1/register", {"name": name}, auth=False)
        self._token = data["token"]
        self.data.update(id=data["id"], code=data["code"], name=data["name"], enabled=True)
        self.save()
        return data

    def heartbeat(self, status: dict) -> dict:
        return self._call("POST", "/v1/presence", status)

    def offline(self) -> None:
        """Остання спроба при закритті: друзі одразу бачать, що вас нема. Помилки ігноруємо."""
        try:
            self._call("POST", "/v1/presence", {"state": "offline"}, timeout=3)
        except FriendsError:
            pass

    def overview(self) -> dict:
        return self._call("GET", "/v1/friends")

    def request(self, code: str) -> dict:
        return self._call("POST", "/v1/friends/request", {"code": code})

    def accept(self, uid: str) -> dict:
        return self._call("POST", "/v1/friends/accept", {"id": uid})

    def decline(self, uid: str) -> dict:
        return self._call("POST", "/v1/friends/decline", {"id": uid})

    def remove(self, uid: str) -> dict:
        return self._call("POST", "/v1/friends/remove", {"id": uid})

    def delete_account(self) -> None:
        self._call("POST", "/v1/delete", {})
        self.forget()


# ---------------- що робить гравець зараз (з журналу гри) ----------------

CONNECT_RE = re.compile(r"Connecting to ([^\s,]+), (\d{1,5})")


class GameState:
    """Стан гри за рядками журналу. Це оцінка: вихід із сервера в меню журнал не показує
    (стан «на сервері» тримається, доки гравець не зайде у світ чи на інший сервер або не закриє гру)."""

    def __init__(self):
        self.running = False
        self.where = "menu"
        self.server = ""
        self.version = ""

    def start(self, version: str, server: tuple | None = None) -> None:
        self.running, self.version = True, version
        self.where, self.server = ("server", f"{server[0]}:{server[1]}") if server else ("menu", "")

    def stop(self) -> None:
        self.running, self.where, self.server = False, "menu", ""

    def feed(self, line: str) -> bool:
        """True, якщо стан змінився."""
        before = (self.where, self.server)
        m = CONNECT_RE.search(line)
        if m:
            self.where, self.server = "server", f"{m.group(1)}:{m.group(2)}"
        elif "Starting integrated minecraft server version" in line:
            self.where, self.server = "world", ""
        elif self.where == "world" and "Stopping server" in line:
            self.where, self.server = "menu", ""
        return (self.where, self.server) != before

    def payload(self, share_server: bool) -> dict:
        if not self.running:
            return {"state": "online", "where": "menu", "version": "", "server": ""}
        return {"state": "playing", "where": self.where, "version": self.version,
                "server": self.server if (share_server and self.where == "server") else ""}


# ---------------- приєднання до друга ----------------

def resolve_join_version(friend_version: str, available: list[str] | set[str], installed: list[str] | set[str]):
    """Яку версію поставити, щоб приєднатися. Повертає (версія, 'exact'|'base') або None.

    Спершу точний збіг (встановлена або з офіційного списку). Для збірок із завантажувачем (Fabric, Forge)
    беремо базову версію Minecraft, але моди друга доведеться поставити самому ('base')."""
    if not friend_version:
        return None
    if friend_version in installed or friend_version in available:
        return friend_version, "exact"
    # у 'fabric-loader-0.16.0-1.21.1' перше число це версія завантажувача: беремо перше, яке є серед версій гри
    for candidate in re.findall(r"\d+\.\d+(?:\.\d+)?", friend_version):
        if candidate in installed or candidate in available:
            return candidate, "base"
    return None


def parse_server_address(addr: str) -> tuple[str, int] | None:
    from . import servers

    try:
        return servers.parse_address(addr, "java")
    except ValueError:
        return None


def describe(friend: dict, now: float) -> tuple[str, str, dict]:
    """(рівень, ключ тексту, параметри). Рівень: playing / online / offline. Переклад робить інтерфейс."""
    if friend["online"]:
        if friend["state"] == "playing":
            if friend["where"] == "server":
                return ("playing", "server" if friend["server"] else "server_hidden",
                        {"version": friend["version"], "server": friend["server"]})
            if friend["where"] == "world":
                return "playing", "world", {"version": friend["version"]}
            return "playing", "menu", {"version": friend["version"]}
        return "online", "online", {}
    if not friend.get("last_seen"):
        return "offline", "never", {}
    mins = max(0, int((now - friend["last_seen"]) // 60))
    if mins < 60:
        return "offline", "minutes", {"n": max(1, mins)}
    if mins < 60 * 24:
        return "offline", "hours", {"n": mins // 60}
    return "offline", "days", {"n": mins // (60 * 24)}


class PresenceService:
    """Фоновий потік: надсилає свій статус і оновлює список друзів кожні `interval` секунд."""

    def __init__(self, client: FriendsClient, get_status, on_update, interval: float = 30):
        self.client, self.get_status, self.on_update, self.interval = client, get_status, on_update, interval
        self._stop = threading.Event()
        self._wake = threading.Event()
        self._thread: threading.Thread | None = None

    def start(self) -> None:
        if self._thread and self._thread.is_alive():
            return
        self._stop.clear()
        self._thread = threading.Thread(target=self._loop, daemon=True)
        self._thread.start()

    def stop(self) -> None:
        self._stop.set()
        self._wake.set()

    def wake(self) -> None:
        """Надіслати статус негайно (змінився стан гри або натиснули «Оновити»)."""
        self._wake.set()

    def _loop(self) -> None:
        while not self._stop.is_set():
            try:
                self.client.heartbeat(self.get_status())
                self.on_update(self.client.overview(), None)
            except FriendsError as e:
                self.on_update(None, e)
            self._wake.wait(self.interval)
            self._wake.clear()
