"""Акаунти: офлайн, Microsoft (OAuth + PKCE), Ely.by. Паролі ніколи не зберігаються."""
import base64
import hashlib
import http.server
import inspect
import json
import sys
import time
import urllib.parse
import uuid
import webbrowser
from pathlib import Path

import requests

ELY_AUTH = "https://authserver.ely.by/auth/"
ELY_SKINS = "https://skinsystem.ely.by/textures/"
ELY_SKIN_PAGE = "https://ely.by/skins"
INJECTOR_META = "https://authlib-injector.yushi.moe/artifact/latest.json"
MS_PORT = 28562
MS_REDIRECT = f"http://localhost:{MS_PORT}/callback"


def valid_nick(name: str) -> bool:
    """Нік у Minecraft: 3-16 символів, латиниця, цифри, підкреслення."""
    return 3 <= len(name) <= 16 and all(c.isascii() and (c.isalnum() or c == "_") for c in name)


def offline_uuid(name: str) -> str:
    """UUID, який ванільний клієнт/сервер у offline-режимі рахує для нікнейму (UUID v3 від "OfflinePlayer:<name>")."""
    digest = bytearray(hashlib.md5(f"OfflinePlayer:{name}".encode("utf-8")).digest())
    digest[6] = (digest[6] & 0x0F) | 0x30
    digest[8] = (digest[8] & 0x3F) | 0x80
    return str(uuid.UUID(bytes=bytes(digest)))


class AuthError(Exception):
    """code: 2fa, credentials, cancelled, no_client_id, not_permitted, no_game, expired, other."""

    def __init__(self, code: str, detail: str = ""):
        super().__init__(detail or code)
        self.code, self.detail = code, detail


# ---------------- безпечне зберігання токенів (Windows DPAPI) ----------------

def _dpapi(data: bytes, protect: bool) -> bytes:
    import ctypes
    from ctypes import wintypes

    class Blob(ctypes.Structure):
        _fields_ = [("cbData", wintypes.DWORD), ("pbData", ctypes.POINTER(ctypes.c_char))]

    buf = ctypes.create_string_buffer(data, len(data))
    src = Blob(len(data), ctypes.cast(buf, ctypes.POINTER(ctypes.c_char)))
    dst = Blob()
    fn = ctypes.windll.crypt32.CryptProtectData if protect else ctypes.windll.crypt32.CryptUnprotectData
    if not fn(ctypes.byref(src), None, None, None, None, 0, ctypes.byref(dst)):
        raise OSError("DPAPI error")
    try:
        return ctypes.string_at(dst.pbData, dst.cbData)
    finally:
        ctypes.windll.kernel32.LocalFree(dst.pbData)


def seal(secret: dict) -> str:
    """Поза Windows токени на диск не пишуться (повертається порожній рядок)."""
    if not sys.platform.startswith("win"):
        return ""
    return base64.b64encode(_dpapi(json.dumps(secret).encode(), True)).decode()


def unseal(blob: str) -> dict:
    if not blob or not sys.platform.startswith("win"):
        return {}
    try:
        return json.loads(_dpapi(base64.b64decode(blob), False))
    except (OSError, ValueError):
        return {}


class AccountStore:
    def __init__(self, folder: Path):
        self.path = folder / "accounts.json"
        self.accounts: list[dict] = []
        self.active = ""  # "" = офлайн-профіль
        self._session: dict = {}  # розшифровані токени в пам'яті
        try:
            data = json.loads(self.path.read_text(encoding="utf-8"))
            self.accounts, self.active = data["accounts"], data.get("active", "")
        except (OSError, ValueError, KeyError):
            pass

    def save(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        tmp = self.path.with_suffix(".tmp")
        tmp.write_text(json.dumps({"accounts": self.accounts, "active": self.active}, indent=2), encoding="utf-8")
        tmp.replace(self.path)

    def get(self, key: str | None = None) -> dict | None:
        key = self.active if key is None else key
        return next((a for a in self.accounts if a["key"] == key), None)

    def put(self, kind: str, name: str, uid: str, secret: dict) -> dict:
        key = f"{kind}:{uid}"
        self._session[key] = secret
        acc = {"key": key, "type": kind, "name": name, "uuid": uid, "secret": seal(secret)}
        self.accounts = [a for a in self.accounts if a["key"] != key] + [acc]
        self.active = key
        self.save()
        return acc

    def add_offline(self, name: str, uid: str, source: str = "", activate: bool = False) -> tuple[dict, bool]:
        """Офлайн-акаунт (нікнейм без входу). Повертає (акаунт, чи створено новий). Дублікатів не буває."""
        key = f"offline:{name.lower()}"
        acc = self.get(key)
        created = acc is None
        if created:
            acc = {"key": key, "type": "offline", "name": name, "uuid": uid, "secret": "", "source": source}
            self.accounts.append(acc)
        if activate:
            self.active = key
        if created or activate:
            self.save()
        return acc, created

    def secret(self, acc: dict) -> dict:
        return self._session.get(acc["key"]) or unseal(acc.get("secret", ""))

    def remove(self, key: str) -> None:
        self.accounts = [a for a in self.accounts if a["key"] != key]
        self._session.pop(key, None)
        if self.active == key:
            self.active = ""
        self.save()


# ---------------- Ely.by (docs.ely.by/en/minecraft-auth.html) ----------------

def _ely(endpoint: str, payload: dict) -> dict:
    r = requests.post(ELY_AUTH + endpoint, json=payload, timeout=20)
    if r.status_code != 200:
        try:
            message = r.json().get("errorMessage", "")
        except ValueError:
            message = f"HTTP {r.status_code}"
        if "two factor" in message.lower():
            raise AuthError("2fa", message)
        if "credentials" in message.lower():
            raise AuthError("credentials", message)
        raise AuthError("other", message)
    return r.json() if r.content else {}


def ely_login(store: AccountStore, login: str, password: str, totp: str = "") -> dict:
    client = uuid.uuid4().hex
    data = _ely("authenticate", {"username": login, "password": f"{password}:{totp}" if totp else password,
                                 "clientToken": client, "requestUser": True})
    profile = data.get("selectedProfile")
    if not profile:
        raise AuthError("no_game")
    return store.put("ely", profile["name"], profile["id"],
                     {"access": data["accessToken"], "client": data.get("clientToken", client)})


def ely_session(store: AccountStore, acc: dict) -> str:
    sec = store.secret(acc)
    if not sec:
        raise AuthError("expired")
    r = requests.post(ELY_AUTH + "validate", json={"accessToken": sec["access"]}, timeout=20)
    if r.status_code == 200:
        return sec["access"]
    try:
        data = _ely("refresh", {"accessToken": sec["access"], "clientToken": sec["client"]})
    except AuthError as e:
        raise AuthError("expired", e.detail) from e
    store.put("ely", acc["name"], acc["uuid"], {"access": data["accessToken"], "client": sec["client"]})
    return data["accessToken"]


def ely_logout(store: AccountStore, acc: dict) -> None:
    sec = store.secret(acc)
    store.remove(acc["key"])  # локальний вихід відбувається навіть без мережі
    if sec:
        try:
            _ely("invalidate", {"accessToken": sec["access"], "clientToken": sec["client"]})
        except (AuthError, requests.RequestException):
            pass


def ely_textures(nick: str) -> tuple[bytes, str] | None:
    """(PNG скіна, 'classic'|'slim') або None, якщо скіна нема."""
    r = requests.get(ELY_SKINS + urllib.parse.quote(nick), timeout=20)
    if r.status_code == 204:
        return None
    r.raise_for_status()
    skin = r.json().get("SKIN")
    if not skin:
        return None
    png = requests.get(skin["url"], timeout=20)
    png.raise_for_status()
    return png.content, "slim" if skin.get("metadata", {}).get("model") == "slim" else "classic"


def ensure_injector(folder: Path) -> Path:
    """authlib-injector для Ely.by: завантаження з перевіркою SHA-256."""
    jar = folder / "tools" / "authlib-injector.jar"
    try:
        meta = requests.get(INJECTOR_META, timeout=20).json()
        digest, url = meta["checksums"]["sha256"], meta["download_url"]
    except (requests.RequestException, ValueError, KeyError) as e:
        if jar.is_file():
            return jar
        raise AuthError("other", f"authlib-injector: {e}") from e
    if jar.is_file() and hashlib.sha256(jar.read_bytes()).hexdigest() == digest:
        return jar
    if not url.startswith("https://"):
        raise AuthError("other", "authlib-injector: insecure URL")
    data = requests.get(url, timeout=60).content
    if hashlib.sha256(data).hexdigest() != digest:
        raise AuthError("other", "authlib-injector: SHA-256 mismatch")
    jar.parent.mkdir(parents=True, exist_ok=True)
    jar.write_bytes(data)
    return jar


# ---------------- Microsoft ----------------

def _call(fn, client_id: str, *rest):
    """У різних версіях бібліотеки є або нема застарілого параметра client_secret."""
    if "client_secret" in inspect.signature(fn).parameters:
        return fn(client_id, None, *rest)
    return fn(client_id, *rest)


def _wait_for_redirect(url: str, cancelled, timeout: int = 300) -> str:
    result: dict = {}

    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path.startswith("/callback"):
                result["url"] = f"http://localhost:{MS_PORT}{self.path}"
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.end_headers()
            self.wfile.write(b"<h2>MyLauncher</h2><p>OK. You can close this tab.</p>")

        def log_message(self, *_a):
            pass

    with http.server.HTTPServer(("localhost", MS_PORT), Handler) as server:
        server.timeout = 1
        webbrowser.open(url)
        end = time.time() + timeout
        while "url" not in result and time.time() < end and not cancelled():
            server.handle_request()
    if "url" not in result:
        raise AuthError("cancelled")
    return result["url"]


def ms_login(store: AccountStore, client_id: str, cancelled=lambda: False) -> dict:
    if not client_id:
        raise AuthError("no_client_id")
    from minecraft_launcher_lib import microsoft_account as ms

    url, state, verifier = ms.get_secure_login_data(client_id, MS_REDIRECT)
    code = ms.parse_auth_code_url(_wait_for_redirect(url, cancelled), state)
    try:
        data = _call(ms.complete_login, client_id, MS_REDIRECT, code, verifier)
    except Exception as e:
        name = type(e).__name__
        if name == "AzureAppNotPermitted":
            raise AuthError("not_permitted") from e
        if name in ("AccountNotOwnMinecraft", "AccountNotHaveXbox"):
            raise AuthError("no_game", name) from e
        raise AuthError("other", f"{name}: {e}") from e
    if not data.get("id"):
        raise AuthError("no_game")
    return store.put("microsoft", data["name"], data["id"],
                     {"access": data["access_token"], "refresh": data["refresh_token"]})


def ms_session(store: AccountStore, acc: dict, client_id: str) -> str:
    sec = store.secret(acc)
    if not sec or not client_id:
        raise AuthError("expired")
    from minecraft_launcher_lib import microsoft_account as ms

    try:
        data = _call(ms.complete_refresh, client_id, None, sec["refresh"])
    except Exception as e:
        if type(e).__name__ == "InvalidRefreshToken":
            raise AuthError("expired") from e
        raise
    store.put("microsoft", data["name"], data["id"],
              {"access": data["access_token"], "refresh": data["refresh_token"]})
    return data["access_token"]


def launch_identity(store: AccountStore, game_dir: Path, client_id: str) -> dict | None:
    """Дані для запуску активним акаунтом; None означає офлайн-профіль."""
    acc = store.get()
    if acc is None:
        return None
    if acc["type"] == "offline":
        return {"username": acc["name"], "uuid": acc["uuid"], "token": "0", "jvm": []}
    if acc["type"] == "ely":
        token = ely_session(store, acc)
        jar = ensure_injector(game_dir)
        return {"username": acc["name"], "uuid": acc["uuid"], "token": token, "jvm": [f"-javaagent:{jar}=ely.by"]}
    token = ms_session(store, acc, client_id)
    acc = store.get() or acc
    return {"username": acc["name"], "uuid": acc["uuid"], "token": token, "jvm": []}


def ms_upload_skin(token: str, png: Path, model: str) -> None:
    """Офіційний сервіс Minecraft: заміна скіна власного акаунта."""
    with open(png, "rb") as f:
        r = requests.post("https://api.minecraftservices.com/minecraft/profile/skins",
                          headers={"Authorization": f"Bearer {token}"},
                          data={"variant": "slim" if model == "slim" else "classic"},
                          files={"file": ("skin.png", f, "image/png")}, timeout=30)
    if r.status_code not in (200, 204):
        raise AuthError("other", f"HTTP {r.status_code}")
