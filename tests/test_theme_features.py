"""Тести 2.3: список серверів гри (servers.dat), панорама з клієнта, попередження про вимогливі версії."""
import io
import json
import shutil
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from mylauncher import panorama, servers  # noqa: E402

# servers.dat, зібраний вручну за специфікацією NBT: один запис ip=localhost, name=Test, плюс байт hidden=1 та іконка.
SAMPLE = (b"\x0a\x00\x00"
          b"\x09\x00\x07servers\x0a\x00\x00\x00\x01"
          b"\x08\x00\x02ip\x00\x09localhost"
          b"\x08\x00\x04name\x00\x04Test"
          b"\x01\x00\x06hidden\x01"
          b"\x08\x00\x04icon\x00\x03abc"
          b"\x00"
          b"\x00")


class ServersDat(unittest.TestCase):
    def setUp(self):
        self.dir = Path(tempfile.mkdtemp())

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def test_creates_file_from_scratch_and_reads_it_back(self):
        self.assertEqual(servers.add_to_game_list(self.dir, "Мій сервер", "play.example.net", 25565), "added")
        self.assertEqual(servers.game_list(self.dir), [{"name": "Мій сервер", "ip": "play.example.net"}])
        self.assertTrue(servers.game_list(self.dir) is not None and not (self.dir / "servers.dat.mylauncher.bak").exists())

    def test_keeps_foreign_entries_and_unknown_fields_byte_exact(self):
        (self.dir / "servers.dat").write_bytes(SAMPLE)
        self.assertEqual(servers.game_list(self.dir), [{"name": "Test", "ip": "localhost"}])
        self.assertEqual(servers.add_to_game_list(self.dir, "Second", "mc.example.org", 25570), "added")
        data = (self.dir / "servers.dat").read_bytes()
        self.assertIn(b"\x01\x00\x06hidden\x01", data)  # чужі поля на місці
        self.assertIn(b"\x08\x00\x04icon\x00\x03abc", data)
        self.assertEqual([e["ip"] for e in servers.game_list(self.dir)], ["localhost", "mc.example.org:25570"])
        self.assertEqual((self.dir / "servers.dat.mylauncher.bak").read_bytes(), SAMPLE)  # копія до першої зміни

    def test_no_duplicates_default_port_is_equivalent(self):
        servers.add_to_game_list(self.dir, "A", "Play.Example.net", 25565)
        self.assertEqual(servers.add_to_game_list(self.dir, "B", "play.example.net:25565".split(":")[0], 25565), "exists")
        self.assertEqual(len(servers.game_list(self.dir)), 1)

    def test_remove_only_matching_name_and_address(self):
        (self.dir / "servers.dat").write_bytes(SAMPLE)
        self.assertFalse(servers.remove_from_game_list(self.dir, "Інша назва", "localhost", 25565))  # чужий запис не чіпаємо
        self.assertEqual(len(servers.game_list(self.dir)), 1)
        self.assertTrue(servers.remove_from_game_list(self.dir, "Test", "localhost", 25565))
        self.assertEqual(servers.game_list(self.dir), [])

    def test_corrupt_file_is_never_touched(self):
        for junk in (b"\x1f\x8b\x08gzip-ish", b"\x0a\x00\x00\x09\x00\x07servers\x0a\x00\x00\x00\x05", b"hello"):
            (self.dir / "servers.dat").write_bytes(junk)
            self.assertEqual(servers.add_to_game_list(self.dir, "X", "a.b", 25565), "unreadable")
            self.assertEqual((self.dir / "servers.dat").read_bytes(), junk)
            self.assertIsNone(servers.game_list(self.dir))
            self.assertFalse(servers.remove_from_game_list(self.dir, "X", "a.b", 25565))

    def test_emoji_and_nul_survive(self):
        servers.add_to_game_list(self.dir, "Світ 🌍 x", "mc.example.net", 25565)
        raw = (self.dir / "servers.dat").read_bytes()
        self.assertNotIn("🌍".encode("utf-8"), raw)  # у файлі модифікований UTF-8 (пара сурогатів), як пише сама гра
        self.assertIn(b"\xed\xa0\xbc\xed\xbc\x8d", raw)
        self.assertEqual(servers._mutf8("a\x00b"), b"a\xc0\x80b")

    def test_sync_adds_only_missing_java_servers(self):
        items = [{"name": "J1", "host": "a.example.net", "port": 25565, "edition": "java"},
                 {"name": "J2", "host": "b.example.net", "port": 25566, "edition": "java"},
                 {"name": "B1", "host": "c.example.net", "port": 19132, "edition": "bedrock"}]
        servers.add_to_game_list(self.dir, "J1", "a.example.net", 25565)
        self.assertEqual(servers.sync_to_game_list(self.dir, items), 1)
        self.assertEqual(servers.sync_to_game_list(self.dir, items), 0)
        self.assertEqual([e["ip"] for e in servers.game_list(self.dir)], ["a.example.net", "b.example.net:25566"])


def _client_jar(path: Path, faces=(0, 1, 3), size=64):
    with zipfile.ZipFile(path, "w") as z:
        for n in faces:
            buf = io.BytesIO()
            Image.new("RGB", (size, size), (n * 40 + 10, 50, 200 - n * 30)).save(buf, "PNG")
            z.writestr(panorama.FACE % n, buf.getvalue())


class Panorama(unittest.TestCase):
    def setUp(self):
        self.dir = Path(tempfile.mkdtemp())

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def test_heavy_range_edges(self):
        for v, heavy in (("1.21.10", False), ("1.21.11", True), ("26.1", True), ("26.4", True), ("26.4.2", True),
                         ("26.5", False), ("1.8.9", False), ("fabric-loader-0.17.2-26.1", True),
                         ("fabric-loader-0.16.0-1.21.1", False), ("", False)):
            self.assertEqual(panorama.is_heavy(v), heavy, v)

    def test_strip_is_built_from_the_installed_client(self):
        vdir = self.dir / "versions" / "1.21.1"
        vdir.mkdir(parents=True)
        faces = (0, 1, 2, 3)
        _client_jar(vdir / "1.21.1.jar", faces)
        strip = panorama.load_strip(self.dir, "1.21.1")
        self.assertEqual(strip.size, (64 * 3, 64))
        self.assertEqual(strip.getpixel((64 + 5, 5))[0], 10)  # середина стрічки: передня грань panorama_0
        self.assertEqual(strip.getpixel((5, 5))[0], 3 * 40 + 10)  # ліворуч: panorama_3
        img = panorama.fit(strip, 300, 200)
        self.assertEqual(img.size, (300, 200))

    def test_loader_builds_use_the_parent_client(self):
        (self.dir / "versions" / "1.21.1").mkdir(parents=True)
        _client_jar(self.dir / "versions" / "1.21.1" / "1.21.1.jar")
        mod = self.dir / "versions" / "fabric-loader-0.16.0-1.21.1"
        mod.mkdir(parents=True)
        (mod / "fabric-loader-0.16.0-1.21.1.json").write_text(json.dumps({"inheritsFrom": "1.21.1"}))
        self.assertIsNotNone(panorama.load_strip(self.dir, "fabric-loader-0.16.0-1.21.1"))

    def test_missing_or_hostile_inputs_give_none(self):
        self.assertIsNone(panorama.load_strip(self.dir, "1.99"))  # не встановлена
        self.assertIsNone(panorama.load_strip(self.dir, "../../etc"))  # шлях із виходом за межі
        (self.dir / "versions" / "1.2").mkdir(parents=True)
        (self.dir / "versions" / "1.2" / "1.2.jar").write_bytes(b"not a zip")
        self.assertIsNone(panorama.load_strip(self.dir, "1.2"))
        _client_jar(self.dir / "versions" / "1.2" / "1.2.jar", faces=(0, 1))  # нема грані 3
        self.assertIsNone(panorama.load_strip(self.dir, "1.2"))


if __name__ == "__main__":
    unittest.main()
