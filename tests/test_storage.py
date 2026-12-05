"""Тести розташування файлів (2.1): міграція, перенесення, відкат, єдиний шлях для всіх модулів."""
import json
import os
import shutil
import sys
import tempfile
import threading
import types
import unittest
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
try:
    import minecraft_launcher_lib  # noqa: F401
except ImportError:
    sys.modules["minecraft_launcher_lib"] = types.ModuleType("minecraft_launcher_lib")

from mylauncher import accounts, java_ext, servers, storage  # noqa: E402
import launcher  # noqa: E402


def make_game(root: Path) -> dict:
    """Схожа на справжню папку гри: версії, світ, мод, ресурспак, акаунти, скріншот, великий файл."""
    files = {
        "versions/1.21.1/1.21.1.json": json.dumps({"id": "1.21.1"}),
        "versions/1.21.1/1.21.1.jar": "JAR" * 1000,
        "libraries/a/b/c.jar": "LIB" * 500,
        "assets/indexes/17.json": "{}",
        "mods/cool-mod.jar": "MOD" * 700,
        "resourcepacks/pack.zip": "PACK" * 300,
        "saves/World1/level.dat": "LEVEL" * 900,
        "saves/World1/region/r.0.0.mca": "REGION" * 5000,
        "screenshots/a.png": "PNG",
        "logs/latest.log": "log",
        "backups/old.zip": "zip",
        "options.txt": "gamma:1.0",
        "accounts.json": json.dumps({"accounts": [{"key": "ely:1", "name": "Steve"}], "active": "ely:1"}),
        "servers.json": "[]",
    }
    for rel, text in files.items():
        p = root / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding="utf-8")
    (root / "empty_dir").mkdir(exist_ok=True)
    return files


def snapshot(root: Path) -> dict:
    return {str(p.relative_to(root)).replace("\\", "/"): p.read_bytes() for p in root.rglob("*") if p.is_file()}


class StorageBase(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.settings, self.legacy = self.tmp / "settings", self.tmp / "legacy"
        env = mock.patch.dict(os.environ, {"MYLAUNCHER_SETTINGS": str(self.settings), "MYLAUNCHER_LEGACY": str(self.legacy)})
        env.start()
        self.addCleanup(env.stop)
        storage._current = None
        self.addCleanup(setattr, storage, "_current", None)


class MigrationTests(StorageBase):
    def test_fresh_install_uses_default_and_writes_nothing(self):
        self.assertEqual(storage.init(), self.legacy)
        self.assertFalse(storage.pointer_path().exists())

    def test_upgrade_from_2_0_keeps_data_in_place(self):
        files = make_game(self.legacy)
        (self.legacy / "launcher_config.json").write_text(json.dumps({"theme": "glass", "language": "it"}))
        before = snapshot(self.legacy)
        self.assertEqual(storage.init(), self.legacy)
        self.assertEqual(storage.read_pointer(), self.legacy)
        self.assertEqual(json.loads(storage.config_path().read_text())["theme"], "glass")
        self.assertEqual(snapshot(self.legacy), before)  # нічого не змінено й не видалено
        self.assertTrue(files)
        # повторний запуск не перезаписує нові налаштування
        storage.config_path().write_text(json.dumps({"theme": "classic"}))
        storage._current = None
        storage.init()
        self.assertEqual(json.loads(storage.config_path().read_text())["theme"], "classic")

    def test_config_survives_via_launcher_load(self):
        self.legacy.mkdir()
        (self.legacy / "launcher_config.json").write_text(json.dumps({"theme": "glass", "language": "ru", "ui_v2": True}))
        storage.init()
        with mock.patch.object(launcher, "CONFIG_PATH", storage.config_path()):
            cfg = launcher.load_config()
        self.assertEqual((cfg["theme"], cfg["language"]), ("glass", "ru"))


class TransferTests(StorageBase):
    def setUp(self):
        super().setUp()
        self.old, self.new = self.tmp / "C_data", self.tmp / "D" / "MyLauncher" / "GameData"
        self.files = make_game(self.old)
        storage.set_game_dir(self.old)
        storage.config_path().write_text(json.dumps({"theme": "glass"}))

    def test_move_copies_verifies_and_switches(self):
        stages = []
        res = storage.transfer(self.old, self.new, "move", lambda s, f: stages.append(s))
        self.assertEqual(storage.game_dir(), self.new)
        self.assertEqual(storage.read_pointer(), self.new)
        self.assertEqual(snapshot(self.new), snapshot(self.old))
        self.assertIn("verify", stages)
        for rel in ("saves/World1/level.dat", "mods/cool-mod.jar", "resourcepacks/pack.zip", "accounts.json"):
            self.assertTrue((self.new / rel).is_file(), rel)
        self.assertTrue((res["backup"] / "launcher_config.json").is_file())  # копія конфігурації
        self.assertTrue((res["backup"] / "accounts.json").is_file())
        self.assertTrue((self.old / "saves/World1/level.dat").is_file())  # оригінал на місці

    def test_all_modules_follow_new_path(self):
        storage.transfer(self.old, self.new, "move")
        self.assertEqual(launcher.default_game_dir(), self.new)
        self.assertTrue(launcher.is_installed("1.21.1"))
        self.assertEqual(launcher.opt_backup(), self.new / "optimizer_backup.json")
        store = accounts.AccountStore(self.new)
        self.assertEqual(store.accounts[0]["name"], "Steve")
        self.assertEqual(servers.load(self.new), [])
        out = java_ext.create_backup(self.new)
        self.assertEqual(out.parent, self.new / "backups")
        self.assertFalse((self.old / "backups" / out.name).exists())

    def test_launch_command_uses_only_new_path(self):
        """Команда запуску не містить старого шляху: версії, бібліотеки, assets і gameDir на новому місці."""
        for rel in ("versions/1.21.1/1.21.1.json",):
            (self.old / rel).write_text(json.dumps({
                "id": "1.21.1", "type": "release", "mainClass": "net.minecraft.client.main.Main",
                "minecraftArguments": "--username ${auth_player_name} --gameDir ${game_directory} --assetsDir ${assets_root}",
                "assets": "17", "libraries": [], "downloads": {}}))
        storage.transfer(self.old, self.new, "move")
        try:
            import minecraft_launcher_lib as mll
            mll.command.get_minecraft_command
        except AttributeError:
            self.skipTest("minecraft-launcher-lib не встановлено")
        cfg = dict(launcher.DEFAULT_CONFIG, version="1.21.1", username="Steve")
        cmd = launcher.build_command(cfg)
        joined = " ".join(cmd)
        self.assertIn(str(self.new), joined)
        self.assertNotIn(str(self.old), joined)
        self.assertEqual(launcher.base_mc_version("1.21.1"), "1.21.1")

    def test_cancel_rolls_back(self):
        cancel = threading.Event()
        calls = []

        def progress(stage, frac):
            calls.append(stage)
            if len(calls) == 2:
                cancel.set()

        before = snapshot(self.old)
        with self.assertRaises(storage.StorageError) as cm:
            storage.transfer(self.old, self.new, "move", progress, cancel)
        self.assertEqual(cm.exception.code, "cancelled")
        self.assertFalse(self.new.exists())  # створені папки прибрано
        self.assertEqual(storage.read_pointer(), self.old)
        self.assertEqual(storage.game_dir(), self.old)
        self.assertEqual(snapshot(self.old), before)

    def test_copy_failure_restores_old_path(self):
        real = shutil.copy2
        n = {"i": 0}

        def flaky(src, dst, *a, **k):
            n["i"] += 1
            if n["i"] == 5:
                raise OSError("disk full")
            return real(src, dst, *a, **k)

        before = snapshot(self.old)
        with mock.patch.object(shutil, "copy2", flaky):
            with self.assertRaises(storage.StorageError) as cm:
                storage.transfer(self.old, self.new, "move")
        self.assertEqual(cm.exception.code, "copy")
        self.assertFalse(self.new.exists())
        self.assertEqual(storage.game_dir(), self.old)
        self.assertEqual(storage.read_pointer(), self.old)
        self.assertEqual(snapshot(self.old), before)

    def test_corrupted_copy_detected(self):
        real = shutil.copy2

        def corrupt(src, dst, *a, **k):
            out = real(src, dst, *a, **k)
            if str(src).endswith("level.dat"):
                data = bytearray(Path(dst).read_bytes())
                data[10] ^= 0xFF  # той самий розмір, інший вміст
                Path(dst).write_bytes(bytes(data))
            return out

        with mock.patch.object(shutil, "copy2", corrupt):
            with self.assertRaises(storage.StorageError) as cm:
                storage.transfer(self.old, self.new, "move")
        self.assertEqual(cm.exception.code, "verify")
        self.assertFalse(self.new.exists())
        self.assertEqual(storage.game_dir(), self.old)
        self.assertTrue((self.old / "saves/World1/level.dat").is_file())

    def test_large_file_edge_check(self):
        big = self.old / "libraries" / "big.bin"
        with mock.patch.object(storage, "SMALL_FILE", 1000), mock.patch.object(storage, "EDGE", 64):
            big.write_bytes(os.urandom(5000))
            storage.transfer(self.old, self.new, "move")
        self.assertEqual((self.new / "libraries/big.bin").read_bytes(), big.read_bytes())

    def test_rejections(self):
        for bad, code in ((self.old, "same"), (self.old / "inner", "nested"), (self.tmp, "nested")):
            with self.assertRaises(storage.StorageError) as cm:
                storage.transfer(self.old, bad, "move")
            self.assertEqual(cm.exception.code, code)
        full = self.tmp / "full"
        full.mkdir()
        (full / "x.txt").write_text("x")
        with self.assertRaises(storage.StorageError) as cm:
            storage.transfer(self.old, full, "move")
        self.assertEqual(cm.exception.code, "not_empty")
        self.assertEqual((full / "x.txt").read_text(), "x")
        with mock.patch.object(storage, "free_space", lambda _p: 10):
            with self.assertRaises(storage.StorageError) as cm:
                storage.transfer(self.old, self.new, "move")
        self.assertEqual(cm.exception.code, "no_space")
        self.assertEqual(storage.game_dir(), self.old)

    def test_clean_mode_keeps_accounts_only(self):
        storage.transfer(self.old, self.new, "clean")
        self.assertEqual(sorted(snapshot(self.new)), ["accounts.json"])
        self.assertEqual(storage.game_dir(), self.new)
        self.assertTrue((self.old / "saves/World1/level.dat").is_file())

    def test_delete_old_only_after_switch_and_only_moved_files(self):
        res = storage.transfer(self.old, self.new, "move")
        (self.old / "foreign.txt").write_text("not ours")  # з'явився вже після перенесення
        removed = storage.delete_old(self.old, res["files"], self.new)
        self.assertEqual(removed, len(self.files))
        self.assertTrue((self.old / "foreign.txt").exists())
        self.assertFalse((self.old / "saves/World1/level.dat").exists())
        self.assertTrue((self.new / "saves/World1/level.dat").is_file())

    def test_delete_old_refused_when_pointer_not_on_new(self):
        files = [str(p) for p, _s in storage.list_files(self.old)]
        self.assertEqual(storage.delete_old(self.old, files, self.new), 0)
        self.assertTrue((self.old / "saves/World1/level.dat").is_file())

    def test_rebase_and_suggest(self):
        self.assertEqual(storage.rebase_path(str(self.old / "skins" / "a.png"), self.old, self.new),
                         str(self.new / "skins" / "a.png"))
        self.assertEqual(storage.rebase_path("/elsewhere/a.png", self.old, self.new), "/elsewhere/a.png")
        self.assertEqual(storage.rebase_path("", self.old, self.new), "")
        full = self.tmp / "full2"
        full.mkdir()
        (full / "x").write_text("x")
        self.assertEqual(storage.suggest_target(full), full / "MyLauncher" / "GameData")
        self.assertEqual(storage.suggest_target(self.tmp / "fresh"), self.tmp / "fresh")

    def test_sizes(self):
        sizes = storage.folder_sizes(self.old)
        self.assertEqual(sizes["saves"], len("LEVEL") * 900 + len("REGION") * 5000)
        self.assertEqual(sum(sizes.values()), storage.used_space(self.old))


if __name__ == "__main__":
    unittest.main()
