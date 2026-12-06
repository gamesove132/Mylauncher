"""Тести 2.2: сервер статусів, клієнт друзів, журнал гри, вибір версії, офлайн-акаунти, імпорт TLauncher."""
import json
import shutil
import sys
import tempfile
import threading
import types
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "server"))
try:
    import minecraft_launcher_lib  # noqa: F401
except ImportError:
    sys.modules["minecraft_launcher_lib"] = types.ModuleType("minecraft_launcher_lib")

import presence_server as ps  # noqa: E402
from mylauncher import accounts, friends, tlauncher  # noqa: E402
try:
    from mylauncher import widgets  # потребує tkinter
except ImportError:
    widgets = None
import launcher  # noqa: E402


class ServerLogic(unittest.TestCase):
    def setUp(self):
        self.now = [1000.0]
        self.s = ps.Store(None, clock=lambda: self.now[0])
        self.a = self.s.register("Alice", "1.1.1.1")
        self.b = self.s.register("Bob", "1.1.1.2")
        self.c = self.s.register("Carol", "1.1.1.3")

    def befriend(self, x, y):
        self.s.request(x["token"], y["code"])
        return self.s.request(y["token"], x["code"])

    def test_request_is_pending_until_the_other_side_confirms(self):
        r = self.s.request(self.a["token"], self.b["code"])
        self.assertEqual(r["result"], "pending")
        self.assertEqual(self.s.overview(self.a["token"])["friends"], [])
        self.assertEqual([x["name"] for x in self.s.overview(self.b["token"])["incoming"]], ["Alice"])
        self.assertEqual(self.s.accept(self.b["token"], self.a["id"])["result"], "friends")
        self.assertEqual([f["name"] for f in self.s.overview(self.a["token"])["friends"]], ["Bob"])

    def test_mutual_request_makes_friends_and_code_is_forgiving(self):
        self.s.request(self.a["token"], self.b["code"].lower().replace("-", " "))
        self.assertEqual(self.s.request(self.b["token"], self.a["code"])["result"], "friends")

    def test_status_visible_only_to_mutual_friends(self):
        self.befriend(self.a, self.b)
        self.s.presence(self.b["token"], {"state": "playing", "where": "server", "version": "1.21.1", "server": "play.x.net:25565"})
        seen = self.s.overview(self.a["token"])["friends"][0]
        self.assertEqual((seen["online"], seen["state"], seen["where"], seen["version"], seen["server"]),
                         (True, "playing", "server", "1.21.1", "play.x.net:25565"))
        self.assertEqual(self.s.overview(self.c["token"])["friends"], [])  # Carol не друг: нічого не бачить

    def test_offline_after_timeout_and_last_seen_kept(self):
        self.befriend(self.a, self.b)
        self.s.presence(self.b["token"], {"state": "online"})
        self.now[0] += ps.ONLINE_WINDOW + 5
        f = self.s.overview(self.a["token"])["friends"][0]
        self.assertFalse(f["online"])
        self.assertEqual((f["state"], f["server"], f["last_seen"]), ("offline", "", 1000.0))

    def test_explicit_offline_and_menu_hides_stale_fields(self):
        self.befriend(self.a, self.b)
        self.s.presence(self.b["token"], {"state": "online", "where": "server", "server": "x:1", "version": "1.20"})
        self.assertEqual(self.s.overview(self.a["token"])["friends"][0]["server"], "")
        self.s.presence(self.b["token"], {"state": "offline"})
        self.assertFalse(self.s.overview(self.a["token"])["friends"][0]["online"])

    def test_errors(self):
        for fn, code in ((lambda: self.s.request(self.a["token"], "ZZZZZZZZ"), "not_found"),
                         (lambda: self.s.request(self.a["token"], self.a["code"]), "self"),
                         (lambda: self.s.overview("bad-token"), "unauthorized"),
                         (lambda: self.s.presence(self.a["token"], {"state": "hacking"}), "bad_state"),
                         (lambda: self.s.presence(self.a["token"], {"state": "playing", "where": "server", "server": "a b;c"}), "bad_server"),
                         (lambda: self.s.register("<b>x</b>"), "bad_name")):
            with self.assertRaises(ps.ApiError) as cm:
                fn()
            self.assertEqual(cm.exception.code, code)
        self.befriend(self.a, self.b)
        with self.assertRaises(ps.ApiError) as cm:
            self.s.request(self.a["token"], self.b["code"])
        self.assertEqual(cm.exception.code, "already")

    def test_registration_rate_limit(self):
        with self.assertRaises(ps.ApiError) as cm:
            for _ in range(12):
                self.s.register("Spam", "9.9.9.9")
        self.assertEqual(cm.exception.code, "rate")

    def test_remove_and_delete_cleanup_both_sides(self):
        self.befriend(self.a, self.b)
        self.s.remove(self.a["token"], self.b["id"])
        self.assertEqual(self.s.overview(self.b["token"])["friends"], [])
        self.befriend(self.a, self.b)
        self.s.delete_account(self.b["token"])
        self.assertEqual(self.s.overview(self.a["token"])["friends"], [])
        with self.assertRaises(ps.ApiError):
            self.s.overview(self.b["token"])

    def test_persistence_stores_only_token_hash(self):
        tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, tmp, ignore_errors=True)
        path = str(tmp / "d.json")
        s1 = ps.Store(path, clock=lambda: self.now[0])
        u = s1.register("Zed", "2.2.2.2")
        s1.save(force=True)
        self.assertNotIn(u["token"], Path(path).read_text())
        s2 = ps.Store(path, clock=lambda: self.now[0])
        self.assertEqual(s2.overview(u["token"])["me"]["name"], "Zed")


class ClientOverHttp(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.httpd, cls.store = ps.make_server("127.0.0.1", 0, None)
        cls.url = f"http://127.0.0.1:{cls.httpd.server_address[1]}"
        threading.Thread(target=cls.httpd.serve_forever, daemon=True).start()

    @classmethod
    def tearDownClass(cls):
        cls.httpd.shutdown()

    def client(self, name):
        tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, tmp, ignore_errors=True)
        c = friends.FriendsClient(tmp)
        c.set_server(self.url + "/")
        c.register(name)
        return c, tmp

    def test_full_flow_and_privacy_toggle(self):
        a, _ = self.client("Anna")
        b, tmp_b = self.client("Boris")
        self.assertEqual(a.request(b.data["code"])["result"], "pending")
        self.assertEqual(b.request(a.data["code"])["result"], "friends")
        gs = friends.GameState()
        gs.start("1.21.1", ("play.example.net", 25565))
        b.heartbeat(gs.payload(share_server=True))
        f = a.overview()["friends"][0]
        self.assertEqual((f["name"], f["server"], f["version"]), ("Boris", "play.example.net:25565", "1.21.1"))
        b.heartbeat(gs.payload(share_server=False))  # друг приховав сервер
        f = a.overview()["friends"][0]
        self.assertEqual((f["where"], f["server"]), ("server", ""))
        self.assertEqual(friends.describe(f, a.overview()["now"])[:2], ("playing", "server_hidden"))
        # налаштування переживають перезапуск
        again = friends.FriendsClient(tmp_b)
        self.assertTrue(again.enabled)
        self.assertEqual(again.overview()["me"]["name"], "Boris")

    def test_errors_are_mapped(self):
        a, tmp = self.client("Cora")
        with self.assertRaises(friends.FriendsError) as cm:
            a.request("NOSUCHCD")
        self.assertEqual(cm.exception.code, "not_found")
        a.delete_account()
        self.assertFalse(a.registered)
        dead = friends.FriendsClient(Path(tempfile.mkdtemp()))
        dead.set_server("http://127.0.0.1:9")  # порт без сервера
        dead._token = "x"
        with self.assertRaises(friends.FriendsError) as cm:
            dead.overview()
        self.assertEqual(cm.exception.code, "network")


class GameLog(unittest.TestCase):
    def test_server_world_menu_transitions(self):
        gs = friends.GameState()
        gs.start("1.20.4")
        self.assertEqual(gs.payload(True)["where"], "menu")
        self.assertTrue(gs.feed("[12:00:01] [Render thread/INFO]: Connecting to mc.hypixel.net, 25565"))
        self.assertEqual(gs.payload(True), {"state": "playing", "where": "server", "version": "1.20.4", "server": "mc.hypixel.net:25565"})
        self.assertEqual(gs.payload(False)["server"], "")
        self.assertFalse(gs.feed("[Render thread/INFO]: Some other line"))
        self.assertTrue(gs.feed("[Server thread/INFO]: Starting integrated minecraft server version 1.20.4"))
        self.assertEqual(gs.payload(True)["where"], "world")
        self.assertTrue(gs.feed("[Server thread/INFO]: Stopping server"))
        self.assertEqual(gs.payload(True)["where"], "menu")
        gs.stop()
        self.assertEqual(gs.payload(True)["state"], "online")

    def test_launch_into_server_is_known_immediately(self):
        gs = friends.GameState()
        gs.start("1.21.1", ("play.example.net", 25565))
        self.assertEqual(gs.payload(True)["server"], "play.example.net:25565")


class JoinVersion(unittest.TestCase):
    def test_resolution(self):
        r = friends.resolve_join_version
        self.assertEqual(r("1.21.1", {"1.21.1", "1.20"}, set()), ("1.21.1", "exact"))
        self.assertEqual(r("fabric-loader-0.16.0-1.21.1", {"1.21.1"}, set()), ("1.21.1", "base"))
        self.assertEqual(r("fabric-loader-0.16.0-1.21.1", {"1.21.1"}, {"fabric-loader-0.16.0-1.21.1"}),
                         ("fabric-loader-0.16.0-1.21.1", "exact"))
        self.assertIsNone(r("9.9.9", {"1.21.1"}, set()))
        self.assertIsNone(r("", {"1.21.1"}, set()))

    def test_describe(self):
        base = {"online": False, "state": "offline", "where": "menu", "version": "", "server": "", "last_seen": 0}
        self.assertEqual(friends.describe(base, 10_000)[1], "never")
        self.assertEqual(friends.describe(dict(base, last_seen=10_000 - 5 * 60), 10_000)[1:], ("minutes", {"n": 5}))
        self.assertEqual(friends.describe(dict(base, last_seen=10_000 - 3 * 3600), 10_000)[1:], ("hours", {"n": 3}))
        self.assertEqual(friends.describe(dict(base, last_seen=10_000 - 2 * 86400 - 1), 20_0000)[1], "days")

    def test_join_args_use_friend_server(self):
        from mylauncher import servers
        self.assertEqual(servers.java_join_args("h", 25565, "1.21.1"), ["--quickPlayMultiplayer", "h:25565"])
        self.assertEqual(servers.java_join_args("h", 25565, "1.12.2"), ["--server", "h", "--port", "25565"])
        self.assertEqual(friends.parse_server_address("play.example.net:25570"), ("play.example.net", 25570))
        self.assertIsNone(friends.parse_server_address("bad address!"))


class OfflineAccountsAndTLauncher(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)

    def test_many_offline_accounts_no_duplicates_and_identity(self):
        st = accounts.AccountStore(self.tmp)
        for n in ("Steve", "Alex_2", "steve"):
            st.add_offline(n, accounts.offline_uuid(n))
        self.assertEqual([a["name"] for a in st.accounts], ["Steve", "Alex_2"])  # "steve" це той самий акаунт
        st.add_offline("Alex_2", accounts.offline_uuid("Alex_2"), activate=True)
        ident = accounts.launch_identity(st, self.tmp, "")
        self.assertEqual((ident["username"], ident["uuid"], ident["token"]),
                         ("Alex_2", launcher.offline_uuid("Alex_2"), "0"))
        self.assertEqual(accounts.AccountStore(self.tmp).active, "offline:alex_2")  # зберігається на диску
        cmd_name = launcher.valid_username("Alex_2") and ident["username"]
        self.assertEqual(cmd_name, "Alex_2")

    def test_tlauncher_json_and_properties(self):
        j = self.tmp / "TlauncherProfiles.json"
        j.write_text(json.dumps({"accounts": {"1": {"username": "Kostyan_4", "type": "plain"},
                                              "2": {"displayName": "Valid_Name", "username": "bad name!"},
                                              "3": {"username": "Kostyan_4"}}, "clientToken": "secret"}), encoding="utf-8")
        p = self.tmp / "tlauncher-2.0.properties"
        p.write_text("login.account.username=Third_One\nlogin.account.password=hunter2\nminecraft.gamedir=C:\\x\n")
        self.assertEqual(tlauncher.parse_file(j), ["Kostyan_4", "Valid_Name"])
        self.assertEqual(tlauncher.parse_file(p), ["Third_One"])
        self.assertEqual(tlauncher.parse_file(self.tmp / "missing.json"), [])
        (self.tmp / "broken.json").write_text("{not json")
        self.assertEqual(tlauncher.parse_file(self.tmp / "broken.json"), [])

    @unittest.skipIf(widgets is None, "tkinter не встановлено")
    def test_windows_only_chrome_helpers_are_noops_elsewhere(self):
        win = types.SimpleNamespace()
        widgets.dark_titlebar(win)
        widgets.set_window_icon(win, "x.ico")
        widgets.set_app_id()


if __name__ == "__main__":
    unittest.main()
