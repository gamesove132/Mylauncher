"""Сервер статусів друзів для MyLauncher 2.2.

Один файл, лише стандартна бібліотека. Запуск:  python presence_server.py --port 8080
Дані зберігаються у JSON-файлі (DATA_FILE, за замовчуванням ./presence_data.json).

Що зберігається: випадковий id, нікнейм для показу, код друга, хеш токена, список друзів і останній статус.
Паролів, IP-адрес і пошти немає. Статус бачать тільки ВЗАЄМНІ друзі (обидва підтвердили).
Для інтернету запускайте за HTTPS (Render, Fly.io, Cloudflare Tunnel, nginx): токен передається в заголовку.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import secrets
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

ONLINE_WINDOW = 75          # секунд без сигналу, після яких людина вважається не в мережі
MAX_BODY = 4096
PURGE_AFTER = 180 * 86400   # акаунти без активності видаляються
CODE_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"  # без плутаних 0/O, 1/I
NAME_RE = re.compile(r"^[^\x00-\x1f<>]{1,24}$")
VERSION_RE = re.compile(r"^[A-Za-z0-9._+\-]{1,80}$")
ADDR_RE = re.compile(r"^[A-Za-z0-9.\-_\[\]:]{1,100}$")
STATES = {"online", "playing", "offline"}
WHERES = {"menu", "world", "server"}
MAX_FRIENDS = 200


class ApiError(Exception):
    def __init__(self, status: int, code: str):
        super().__init__(code)
        self.status, self.code = status, code


def _hash(token: str) -> str:
    return hashlib.sha256(token.encode()).hexdigest()


def normalize_code(code: str) -> str:
    return re.sub(r"[^A-Z0-9]", "", str(code).upper())


class Store:
    """Уся логіка без HTTP, щоб її було легко тестувати."""

    def __init__(self, path: str | None = None, clock=time.time):
        self.path, self.clock = path, clock
        self.lock = threading.RLock()
        self.users: dict[str, dict] = {}
        self.by_token: dict[str, str] = {}
        self.by_code: dict[str, str] = {}
        self.dirty = False
        self.reg_log: dict[str, list[float]] = {}
        if path and os.path.isfile(path):
            try:
                with open(path, encoding="utf-8") as f:
                    self.users = json.load(f).get("users", {})
            except (OSError, ValueError):
                self.users = {}
        now = self.clock()
        self.users = {k: u for k, u in self.users.items() if now - u.get("last_seen", u.get("created", now)) < PURGE_AFTER}
        for uid, u in self.users.items():
            self.by_token[u["token_hash"]] = uid
            self.by_code[u["code"]] = uid

    # ---- збереження ----
    def save(self, force: bool = False) -> None:
        with self.lock:
            if not self.path or not (self.dirty or force):
                return
            tmp = self.path + ".tmp"
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump({"users": self.users}, f, ensure_ascii=False)
            os.replace(tmp, self.path)
            self.dirty = False

    # ---- допоміжне ----
    def _auth(self, token: str) -> dict:
        uid = self.by_token.get(_hash(token or ""))
        if not uid:
            raise ApiError(401, "unauthorized")
        return self.users[uid]

    def _new_code(self) -> str:
        while True:
            code = "".join(secrets.choice(CODE_ALPHABET) for _ in range(8))
            if code not in self.by_code:
                return code

    @staticmethod
    def pretty(code: str) -> str:
        return f"{code[:4]}-{code[4:]}"

    def _check_name(self, name) -> str:
        name = str(name or "").strip()
        if not NAME_RE.match(name):
            raise ApiError(400, "bad_name")
        return name

    # ---- API ----
    def register(self, name: str, ip: str = "") -> dict:
        name = self._check_name(name)
        with self.lock:
            now = self.clock()
            log = [x for x in self.reg_log.get(ip, []) if now - x < 3600]
            if ip and len(log) >= 10:
                raise ApiError(429, "rate")
            self.reg_log[ip] = log + [now]
            uid, token, code = secrets.token_hex(8), secrets.token_urlsafe(32), self._new_code()
            self.users[uid] = {"name": name, "token_hash": _hash(token), "code": code, "friends": [],
                               "incoming": [], "outgoing": [], "created": now, "last_seen": 0,
                               "status": {"state": "offline", "where": "menu", "version": "", "server": ""}}
            self.by_token[_hash(token)] = uid
            self.by_code[code] = uid
            self.dirty = True
            return {"id": uid, "code": self.pretty(code), "token": token, "name": name}

    def presence(self, token: str, body: dict) -> dict:
        with self.lock:
            u = self._auth(token)
            state = body.get("state", "online")
            where = body.get("where", "menu")
            version = str(body.get("version", "") or "")
            server = str(body.get("server", "") or "")
            if state not in STATES or where not in WHERES:
                raise ApiError(400, "bad_state")
            if version and not VERSION_RE.match(version):
                raise ApiError(400, "bad_version")
            if server and not ADDR_RE.match(server):
                raise ApiError(400, "bad_server")
            if "name" in body:
                u["name"] = self._check_name(body["name"])
            now = self.clock()
            u["last_seen"] = now
            u["status"] = {"state": state, "where": where if state == "playing" else "menu",
                           "version": version if state == "playing" else "",
                           "server": server if (state == "playing" and where == "server") else ""}
            self.dirty = True
            return {"ok": True, "now": now}

    def _public(self, other: dict, now: float) -> dict:
        age = now - other.get("last_seen", 0)
        online = other.get("last_seen", 0) > 0 and age <= ONLINE_WINDOW and other["status"]["state"] != "offline"
        st = other["status"] if online else {"state": "offline", "where": "menu", "version": "", "server": ""}
        return {"id": self._id_of(other), "name": other["name"], "online": online, "state": st["state"],
                "where": st["where"], "version": st["version"], "server": st["server"],
                "last_seen": other.get("last_seen", 0)}

    def _id_of(self, user: dict) -> str:
        return self.by_code[user["code"]]

    def overview(self, token: str) -> dict:
        with self.lock:
            me = self._auth(token)
            now = self.clock()
            friends = [self._public(self.users[f], now) for f in me["friends"] if f in self.users]
            friends.sort(key=lambda f: (not f["online"], f["name"].lower()))
            brief = lambda ids: [{"id": i, "name": self.users[i]["name"]} for i in ids if i in self.users]  # noqa: E731
            return {"now": now, "me": {"id": self._id_of(me), "name": me["name"], "code": self.pretty(me["code"])},
                    "friends": friends, "incoming": brief(me["incoming"]), "outgoing": brief(me["outgoing"])}

    def request(self, token: str, code: str) -> dict:
        with self.lock:
            me = self._auth(token)
            uid = self.by_code.get(normalize_code(code))
            if not uid:
                raise ApiError(404, "not_found")
            other = self.users[uid]
            my_id = self._id_of(me)
            if uid == my_id:
                raise ApiError(400, "self")
            if uid in me["friends"]:
                raise ApiError(409, "already")
            if len(me["friends"]) >= MAX_FRIENDS:
                raise ApiError(400, "limit")
            if uid in me["incoming"]:  # він уже просив нас: це підтвердження
                return self._make_friends(me, other, my_id, uid)
            if uid not in me["outgoing"]:
                me["outgoing"].append(uid)
                other["incoming"].append(my_id)
            self.dirty = True
            return {"result": "pending", "name": other["name"]}

    def _make_friends(self, me: dict, other: dict, my_id: str, uid: str) -> dict:
        for a, b_id in ((me, uid), (other, my_id)):
            if b_id not in a["friends"]:
                a["friends"].append(b_id)
            a["incoming"] = [x for x in a["incoming"] if x != b_id]
            a["outgoing"] = [x for x in a["outgoing"] if x != b_id]
        self.dirty = True
        return {"result": "friends", "name": other["name"]}

    def accept(self, token: str, uid: str) -> dict:
        with self.lock:
            me = self._auth(token)
            if uid not in me["incoming"] or uid not in self.users:
                raise ApiError(404, "not_found")
            return self._make_friends(me, self.users[uid], self._id_of(me), uid)

    def decline(self, token: str, uid: str) -> dict:
        with self.lock:
            me = self._auth(token)
            my_id = self._id_of(me)
            me["incoming"] = [x for x in me["incoming"] if x != uid]
            me["outgoing"] = [x for x in me["outgoing"] if x != uid]
            if uid in self.users:
                other = self.users[uid]
                other["incoming"] = [x for x in other["incoming"] if x != my_id]
                other["outgoing"] = [x for x in other["outgoing"] if x != my_id]
            self.dirty = True
            return {"ok": True}

    def remove(self, token: str, uid: str) -> dict:
        with self.lock:
            me = self._auth(token)
            my_id = self._id_of(me)
            me["friends"] = [x for x in me["friends"] if x != uid]
            if uid in self.users:
                self.users[uid]["friends"] = [x for x in self.users[uid]["friends"] if x != my_id]
            self.dirty = True
            return {"ok": True}

    def delete_account(self, token: str) -> dict:
        with self.lock:
            me = self._auth(token)
            my_id = self._id_of(me)
            for other in self.users.values():
                for key in ("friends", "incoming", "outgoing"):
                    other[key] = [x for x in other[key] if x != my_id]
            self.by_token.pop(me["token_hash"], None)
            self.by_code.pop(me["code"], None)
            del self.users[my_id]
            self.dirty = True
            return {"ok": True}


def make_handler(store: Store):
    class Handler(BaseHTTPRequestHandler):
        server_version = "MyLauncherPresence/1"
        protocol_version = "HTTP/1.1"

        def log_message(self, *_a):  # без шуму в консолі
            pass

        def _send(self, status: int, payload: dict):
            data = json.dumps(payload, ensure_ascii=False).encode()
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(data)

        def _token(self) -> str:
            h = self.headers.get("Authorization", "")
            return h[7:].strip() if h.lower().startswith("bearer ") else ""

        def _body(self) -> dict:
            try:
                n = int(self.headers.get("Content-Length") or 0)
            except ValueError:
                raise ApiError(400, "bad_request")
            if n > MAX_BODY:
                raise ApiError(413, "too_big")
            if n == 0:
                return {}
            try:
                data = json.loads(self.rfile.read(n))
            except ValueError:
                raise ApiError(400, "bad_json")
            if not isinstance(data, dict):
                raise ApiError(400, "bad_json")
            return data

        def _dispatch(self, method: str):
            try:
                path = self.path.split("?", 1)[0]
                if method == "GET" and path in ("/", "/health"):
                    return self._send(200, {"ok": True, "service": "mylauncher-presence", "version": 1})
                token = self._token()
                if method == "GET" and path == "/v1/friends":
                    return self._send(200, store.overview(token))
                if method != "POST":
                    raise ApiError(404, "not_found")
                body = self._body()
                if path == "/v1/register":
                    return self._send(200, store.register(body.get("name"), self.client_address[0]))
                if path == "/v1/presence":
                    return self._send(200, store.presence(token, body))
                if path == "/v1/friends/request":
                    return self._send(200, store.request(token, str(body.get("code", ""))))
                if path == "/v1/friends/accept":
                    return self._send(200, store.accept(token, str(body.get("id", ""))))
                if path == "/v1/friends/decline":
                    return self._send(200, store.decline(token, str(body.get("id", ""))))
                if path == "/v1/friends/remove":
                    return self._send(200, store.remove(token, str(body.get("id", ""))))
                if path == "/v1/delete":
                    return self._send(200, store.delete_account(token))
                raise ApiError(404, "not_found")
            except ApiError as e:
                self._send(e.status, {"error": e.code})
            except Exception:  # noqa: BLE001
                self._send(500, {"error": "server"})

        def do_GET(self):  # noqa: N802
            self._dispatch("GET")

        def do_POST(self):  # noqa: N802
            self._dispatch("POST")

    return Handler


def make_server(host: str, port: int, data_file: str | None, clock=time.time):
    store = Store(data_file, clock)
    httpd = ThreadingHTTPServer((host, port), make_handler(store))
    httpd.daemon_threads = True

    def saver():
        while True:
            time.sleep(20)
            try:
                store.save()
            except OSError:
                pass

    threading.Thread(target=saver, daemon=True).start()
    return httpd, store


def main() -> None:
    ap = argparse.ArgumentParser(description="MyLauncher presence server")
    ap.add_argument("--host", default=os.environ.get("HOST", "0.0.0.0"))
    ap.add_argument("--port", type=int, default=int(os.environ.get("PORT", "8080")))
    ap.add_argument("--data", default=os.environ.get("DATA_FILE", "presence_data.json"))
    args = ap.parse_args()
    httpd, store = make_server(args.host, args.port, args.data)
    print(f"MyLauncher presence server: http://{args.host}:{args.port}  data={args.data}")
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        store.save(force=True)


if __name__ == "__main__":
    main()
