"""Перевірка SQL-схеми Supabase (server/supabase/schema.sql) разом із клієнтом друзів.

Потрібен справжній PostgreSQL із застосованою схемою і ролями anon/authenticated, адресу задають змінною
MYLAUNCHER_TEST_PG (DSN для psycopg2). БАЗА МАЄ БУТИ ТЕСТОВОЮ: тести створюють акаунти й міняють час активності.
Без змінної тести пропускаються. Між клієнтом і базою стоїть крихітна заміна PostgREST, яка викликає ml_* від імені ролі anon."""
import json
import os
import shutil
import sys
import tempfile
import threading
import types
import unittest
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
try:
    import minecraft_launcher_lib  # noqa: F401
except ImportError:
    sys.modules["minecraft_launcher_lib"] = types.ModuleType("minecraft_launcher_lib")

from mylauncher import friends  # noqa: E402

DSN = os.environ.get("MYLAUNCHER_TEST_PG", "")
try:
    import psycopg2
    import psycopg2.extras
except ImportError:
    psycopg2 = None

APIKEY = "test-publishable-key"
FUNCS = {v[0] for v in friends.RPC.values()}


class FakePostgrest:
    def __init__(self):
        self.calls = []
        outer = self

        class H(BaseHTTPRequestHandler):
            def log_message(self, *_a):
                pass

            def do_POST(self):  # noqa: N802
                name = self.path.rsplit("/", 1)[-1]
                if self.headers.get("apikey") != APIKEY:
                    return self._send(401, {"message": "Invalid API key"})
                if name not in FUNCS or not self.path.startswith("/rest/v1/rpc/"):
                    return self._send(404, {"message": "not found"})
                body = json.loads(self.rfile.read(int(self.headers.get("Content-Length") or 0)) or b"{}")
                outer.calls.append(name)
                conn = psycopg2.connect(DSN)
                try:
                    with conn, conn.cursor() as cur:
                        cur.execute("set local role anon")
                        cur.execute("select set_config('request.headers', %s, true)",
                                    (json.dumps({"x-forwarded-for": self.headers.get("X-Forwarded-For", "")}),))
                        args = ", ".join(f"{k} => %s" for k in body)
                        cur.execute(f"select public.{name}({args})", [psycopg2.extras.Json(v) if isinstance(v, dict) else v
                                                                    for v in body.values()])
                        self._send(200, cur.fetchone()[0])
                except psycopg2.Error as e:
                    self._send(400, {"message": str(e)})
                finally:
                    conn.close()

            def _send(self, status, payload):
                data = json.dumps(payload).encode()
                self.send_response(status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), H)
        self.url = f"http://127.0.0.1:{self.httpd.server_address[1]}"
        threading.Thread(target=self.httpd.serve_forever, daemon=True).start()

    def close(self):
        self.httpd.shutdown()
        self.httpd.server_close()


class FromIp:
    """Сесія requests, що додає X-Forwarded-For (як це робить Supabase)."""

    def __init__(self, ip):
        import requests
        self.ip, self.s = ip, requests.Session()

    def request(self, method, url, **kw):
        kw["headers"] = dict(kw.get("headers") or {}, **{"X-Forwarded-For": self.ip})
        return self.s.request(method, url, **kw)


@unittest.skipUnless(DSN and psycopg2, "потрібні MYLAUNCHER_TEST_PG і psycopg2")
class SupabaseSchema(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.api = FakePostgrest()

    @classmethod
    def tearDownClass(cls):
        cls.api.close()

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.api.calls.clear()
        self.run_id = uuid.uuid4().hex[:6]
        self.ip = f"10.{uuid.uuid4().int % 250}.{uuid.uuid4().int % 250}.{uuid.uuid4().int % 250}"

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def user(self, name):
        c = friends.FriendsClient(self.tmp / name, session=FromIp(self.ip))
        c.set_server(self.api.url, key=APIKEY)
        c.register(f"{name}{self.run_id}"[:24])
        return c

    def sql(self, query, args=()):
        with psycopg2.connect(DSN) as conn, conn.cursor() as cur:
            cur.execute(query, args)
            return cur.fetchall() if cur.description else None

    def test_register_befriend_and_visibility(self):
        a, b, c = self.user("Alice"), self.user("Bob"), self.user("Carol")
        self.assertRegex(a.data["code"], r"^[A-Z2-9]{4}-[A-Z2-9]{4}$")
        self.assertEqual(a.request(b.data["code"].lower().replace("-", " "))["result"], "pending")
        self.assertEqual(a.overview()["friends"], [])
        self.assertEqual([x["name"] for x in b.overview()["incoming"]], [a.data["name"]])
        self.assertEqual([x["name"] for x in a.overview()["outgoing"]], [b.data["name"]])
        self.assertEqual(b.request(a.data["code"])["result"], "friends")  # зустрічний запит = підтвердження
        b.heartbeat({"state": "playing", "where": "server", "version": "1.21.1", "server": "play.x.net:25565"})
        f = a.overview()["friends"][0]
        self.assertEqual((f["online"], f["state"], f["where"], f["version"], f["server"]),
                         (True, "playing", "server", "1.21.1", "play.x.net:25565"))
        self.assertEqual(c.overview()["friends"], [])  # чужа людина нічого не бачить
        self.assertEqual(a.overview()["incoming"], [])

    def test_accept_decline_remove_delete(self):
        a, b, c = self.user("Anna"), self.user("Boris"), self.user("Clara")
        a.request(b.data["code"])
        b.accept(a.data["id"])
        self.assertEqual(len(a.overview()["friends"]), 1)
        a.remove(b.data["id"])
        self.assertEqual((a.overview()["friends"], b.overview()["friends"]), ([], []))
        c.request(a.data["code"])
        a.decline(c.data["id"])
        self.assertEqual((a.overview()["incoming"], c.overview()["outgoing"]), ([], []))
        a.request(b.data["code"])
        b.accept(a.data["id"])
        a_id = a.data["id"]
        a.delete_account()
        self.assertEqual(b.overview()["friends"], [])
        self.assertEqual(self.sql("select count(*) from ml_friends where a = %s or b = %s", (a_id, a_id))[0][0], 0)
        self.assertEqual(self.sql("select count(*) from ml_users where id = %s", (a_id,))[0][0], 0)

    def test_offline_after_timeout_and_privacy_flags(self):
        a, b = self.user("Dana"), self.user("Egor")
        a.request(b.data["code"])
        b.request(a.data["code"])
        b.heartbeat({"state": "playing", "where": "server", "version": "1.21.1", "server": ""})
        self.assertEqual(friends.describe(a.overview()["friends"][0], a.overview()["now"])[:2], ("playing", "server_hidden"))
        self.sql("update ml_users set last_seen = last_seen - 100 where id = (select b from ml_friends where a = %s limit 1)"
                 " or name = %s", (a.data["id"], b.data["name"]))
        f = a.overview()["friends"][0]
        self.assertFalse(f["online"])
        self.assertEqual((f["state"], f["version"], f["server"]), ("offline", "", ""))
        self.assertGreater(f["last_seen"], 0)  # коли був у мережі, лишається
        b.offline()
        self.assertFalse(a.overview()["friends"][0]["online"])

    def test_errors_use_the_same_codes_as_the_own_server(self):
        a, b = self.user("Fred"), self.user("Gina")
        checks = [(lambda: a.request("ZZZZ-ZZZZ"), "not_found"), (lambda: a.request(a.data["code"]), "self"),
                  (lambda: a.accept("nobody"), "not_found"), (lambda: a.heartbeat({"state": "bad"}), "bad_state"),
                  (lambda: a.heartbeat({"state": "playing", "where": "server", "server": "<x>"}), "bad_server"),
                  (lambda: a.heartbeat({"state": "playing", "version": "a b"}), "bad_version")]
        for fn, code in checks:
            with self.assertRaises(friends.FriendsError) as cm:
                fn()
            self.assertEqual(cm.exception.code, code)
        a.request(b.data["code"])
        b.accept(a.data["id"])
        with self.assertRaises(friends.FriendsError) as cm:
            a.request(b.data["code"])
        self.assertEqual(cm.exception.code, "already")
        a._token = "wrong"
        with self.assertRaises(friends.FriendsError) as cm:
            a.overview()
        self.assertEqual(cm.exception.code, "unauthorized")
        with self.assertRaises(friends.FriendsError) as cm:
            self._bad_name()
        self.assertEqual(cm.exception.code, "bad_name")

    def _bad_name(self):
        c = friends.FriendsClient(self.tmp / "bn", session=FromIp(self.ip))
        c.set_server(self.api.url, key=APIKEY)
        c.register("bad<name>")

    def test_one_request_per_cycle(self):
        a = self.user("Hugo")
        self.api.calls.clear()
        a.heartbeat({"state": "online"})
        self.assertEqual(a.overview()["me"]["name"], a.data["name"])
        self.assertEqual(self.api.calls, ["ml_sync"])  # статус і друзі одним запитом
        a.overview()
        self.assertEqual(self.api.calls, ["ml_sync", "ml_overview"])  # без свіжого кешу іде звичайний запит

    def test_register_rate_limit_per_ip(self):
        ip = FromIp(f"203.0.113.{uuid.uuid4().int % 250}.{self.run_id}")
        for i in range(10):
            c = friends.FriendsClient(self.tmp / f"r{i}", session=ip)
            c.set_server(self.api.url, key=APIKEY)
            c.register(f"R{i}{self.run_id}")
        c = friends.FriendsClient(self.tmp / "r11", session=ip)
        c.set_server(self.api.url, key=APIKEY)
        with self.assertRaises(friends.FriendsError) as cm:
            c.register("Eleven")
        self.assertEqual(cm.exception.code, "rate")

    def test_anon_cannot_touch_tables_or_internal_functions(self):
        a = self.user("Ivan")
        for query in ("select * from public.ml_users", "insert into public.ml_users(id,name,token_hash,code,created) values ('x','x','x','x',0)",
                      "select * from public.ml_friends", "select public.ml_auth('whatever')",
                      "select public.ml_overview_for('whatever')"):
            with psycopg2.connect(DSN) as conn, conn.cursor() as cur:
                cur.execute("set local role anon")
                with self.assertRaises(psycopg2.errors.InsufficientPrivilege, msg=query):
                    cur.execute(query)
        token_in_db = self.sql("select token_hash from ml_users where id = %s", (a.data["id"],))[0][0]
        self.assertNotEqual(token_in_db, a._token)  # у базі лише хеш
        self.assertEqual(len(token_in_db), 64)

    def test_wrong_key_is_reported_not_crashing(self):
        c = friends.FriendsClient(self.tmp / "k", session=FromIp(self.ip))
        c.set_server(self.api.url, key="nope")
        with self.assertRaises(friends.FriendsError) as cm:
            c.register("Zed")
        self.assertEqual(cm.exception.code, "other")

    def test_key_in_address_and_account_reset_on_server_change(self):
        c = friends.FriendsClient(self.tmp / "u", session=FromIp(self.ip))
        c.set_server(self.api.url + "/#" + APIKEY)
        self.assertEqual((c.data["server"], c.data["key"]), (self.api.url, APIKEY))
        c.register("Kate" + self.run_id)
        self.assertTrue(c.registered)
        c.set_server(self.api.url, key=APIKEY)  # те саме: акаунт лишається
        self.assertTrue(c.registered)
        c.set_server("http://other.example")  # інший сервер без ключа: звичайний режим, акаунт скинуто
        self.assertEqual((c.registered, c.data["key"]), (False, ""))


if __name__ == "__main__":
    unittest.main()
