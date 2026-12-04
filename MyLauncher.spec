# -*- mode: python ; coding: utf-8 -*-
from PyInstaller.utils.hooks import collect_data_files, collect_submodules, copy_metadata

a = Analysis(
    ["launcher.py"],
    datas=[("assets", "assets"), ("locales", "locales")]
    + collect_data_files("minecraft_launcher_lib") + copy_metadata("minecraft-launcher-lib"),
    hiddenimports=collect_submodules("minecraft_launcher_lib") + collect_submodules("mylauncher"),
)
pyz = PYZ(a.pure)
exe = EXE(pyz, a.scripts, [], exclude_binaries=True, name="MyLauncher", console=False,
          icon="assets/mylauncher.ico", version="installer/version_info.txt", upx=False)
coll = COLLECT(exe, a.binaries, a.datas, name="MyLauncher", upx=False)
