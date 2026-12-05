"""python -m unittest discover tests"""
import json
import os
import socket
import string
import struct
import sys
import tempfile
import threading
import types
import unittest
import zipfile
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "tools"))
try:
    import minecraft_launcher_lib  # noqa: F401
except ImportError:
    sys.modules["minecraft_launcher_lib"] = types.ModuleType("minecraft_launcher_lib")

import launcher  # noqa: E402
from extract_strings import strings  # noqa: E402
from mylauncher import accounts, bedrock, java_ext, servers, skins  # noqa: E402


class Tests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        patches = [mock.patch.object(launcher, "default_game_dir", lambda: self.tmp),
                   mock.patch.object(launcher, "opt_backup", lambda: self.tmp / "optimizer_backup.json"),
                   mock.patch.object(launcher, "CONFIG_PATH", self.tmp / "launcher_config.json")]
        for p in patches:
            p.start()
            self.addCleanup(p.stop)

    def test_translations_complete(self):
        fields = lambda s: sorted(f for _, f, _, _ in string.Formatter().parse(s) if f)
        for code in ("en", "ru", "it", "uk"):
            table = json.loads((ROOT / "locales" / f"{code}.json").read_text(encoding="utf-8"))
            for key in strings():
                self.assertIn(key, table, code)
                self.assertEqual(fields(key), fields(table[key]), (code, key))

    def test_config_roundtrip_and_broken_file(self):
        cfg = launcher.load_config()
        cfg.update(theme="glass", language="it")
        launcher.save_config(cfg)
        self.assertEqual((launcher.load_config()["theme"], launcher.load_config()["language"]), ("glass", "it"))
        launcher.CONFIG_PATH.write_text("{oops")
        self.assertEqual(launcher.load_config()["language"], "uk")
        self.assertTrue((self.tmp / "launcher_config.broken.json").is_file())

    def test_version_kinds_and_base(self):
        for vid, kind, base in (("1.21.1", "release", "1.21.1"), ("neoforge-21.1.77", "neoforge", "1.21.1"),
                                ("1.20.1-forge-47.2.0", "forge", "1.20.1"),
                                ("fabric-loader-0.16.0-1.21", "fabric", "1.21"),
                                ("quilt-loader-0.26.0-1.20.4", "quilt", "1.20.4")):
            self.assertEqual(java_ext.version_kind(vid), kind)
            self.assertEqual(java_ext.base_version(vid, self.tmp), base)

    def test_optimization_restore(self):
        (self.tmp / "options.txt").write_text("renderDistance:12\nfov:0.5\n")
        cfg = launcher.load_config()
        for level in ("max", "balanced", "high"):
            launcher.apply_optimization(cfg, "1.21.1", level)
        launcher.restore_optimization()
        self.assertEqual((self.tmp / "options.txt").read_text(), "renderDistance:12\nfov:0.5\n")

    def test_backup_restore_excludes_accounts(self):
        (self.tmp / "options.txt").write_text("a:1")
        (self.tmp / "accounts.json").write_text("{}")
        archive = java_ext.create_backup(self.tmp)
        self.assertEqual(zipfile.ZipFile(archive).namelist(), ["options.txt"])
        (self.tmp / "options.txt").write_text("a:2")
        java_ext.restore_backup(self.tmp, archive)
        self.assertEqual((self.tmp / "options.txt").read_text(), "a:1")

    def test_server_address_and_args(self):
        self.assertEqual(servers.parse_address("mc.example.net", "bedrock"), ("mc.example.net", 19132))
        for bad in ("", "a b", "x:99999", "http://x"):
            self.assertRaises(ValueError, servers.parse_address, bad, "java")
        self.assertEqual(servers.java_join_args("h", 1, "1.8.9")[0], "--server")
        self.assertEqual(servers.java_join_args("h", 1, "26.1")[0], "--quickPlayMultiplayer")

    def test_java_ping_against_local_server(self):
        srv = socket.create_server(("127.0.0.1", 0))

        def serve():
            c, _ = srv.accept()
            c.recv(1024)
            body = json.dumps({"players": {"online": 3, "max": 10}, "version": {"name": "x"}}).encode()
            packet = b"\x00" + servers._varint(len(body)) + body
            c.sendall(servers._varint(len(packet)) + packet)
            c.close()

        threading.Thread(target=serve, daemon=True).start()
        self.assertEqual(servers.ping_java("127.0.0.1", srv.getsockname()[1])["online"], 3)
        srv.close()

    def test_bedrock_ping_against_local_server(self):
        srv = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        srv.bind(("127.0.0.1", 0))

        def serve():
            _data, addr = srv.recvfrom(100)
            motd = b"MCPE;Test;800;1.0;2;20;1;w"
            srv.sendto(b"\x1c" + bytes(16) + servers._MAGIC + struct.pack(">H", len(motd)) + motd, addr)

        threading.Thread(target=serve, daemon=True).start()
        self.assertEqual(servers.ping_bedrock("127.0.0.1", srv.getsockname()[1])["max"], "20")
        srv.close()

    def test_bedrock_parsing_and_packs(self):
        self.assertEqual(bedrock.parse_appx('{"Name":"Microsoft.MinecraftUWP","Version":"1.2"}'), {"release": "1.2"})
        self.assertEqual(bedrock.parse_appx(""), {})
        good = self.tmp / "a.mcpack"
        with zipfile.ZipFile(good, "w") as z:
            z.writestr("manifest.json", '{"header":{"name":"Pack"}}')
        self.assertEqual(bedrock.check_pack(good), ["Pack"])
        bad = self.tmp / "b.mcaddon"
        bad.write_text("no")
        self.assertRaises(ValueError, bedrock.check_pack, bad)

    def test_ely_login_and_2fa_without_storing_password(self):
        def reply(code, body):
            return mock.Mock(status_code=code, content=b"x", json=lambda: body)

        store = accounts.AccountStore(self.tmp)
        with mock.patch.object(accounts.requests, "post",
                               return_value=reply(401, {"errorMessage": "Account protected with two factor auth."})):
            with self.assertRaises(accounts.AuthError) as ctx:
                accounts.ely_login(store, "u", "SECRETPASS")
            self.assertEqual(ctx.exception.code, "2fa")
        ok = {"accessToken": "TOKEN123", "clientToken": "c", "selectedProfile": {"id": "id1", "name": "Nick"}}
        with mock.patch.object(accounts.requests, "post", return_value=reply(200, ok)) as post:
            accounts.ely_login(store, "u", "SECRETPASS", "111222")
            self.assertEqual(post.call_args.kwargs["json"]["password"], "SECRETPASS:111222")
        saved = (self.tmp / "accounts.json").read_text()
        self.assertNotIn("SECRETPASS", saved)
        self.assertNotIn("TOKEN123", saved)
        store.remove("ely:id1")
        self.assertIsNone(store.get())

    def test_skin_pack_and_render(self):
        png = self.tmp / "s.png"
        skins.default_skin().save(png)
        self.assertIsNone(launcher.validate_skin(str(png)))
        out = launcher.build_skin_pack(str(png), "1.21.1")
        self.assertIn("pack.mcmeta", zipfile.ZipFile(out).namelist())
        for model in ("classic", "slim"):
            self.assertIsNotNone(skins.render(skins.load_skin(png), 40, model, 200).getbbox())


if __name__ == "__main__":
    unittest.main()
