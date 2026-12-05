"""Усі рядки інтерфейсу, які мають бути в перекладах."""
import ast
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
FILES = [ROOT / "launcher.py", *sorted((ROOT / "mylauncher").glob("*.py"))]
CYR = re.compile("[А-Яа-яІіЇїЄєҐґ]")


def strings() -> list[str]:
    found: list[str] = []

    def add(node):
        for n in ast.walk(node):
            if isinstance(n, ast.Constant) and isinstance(n.value, str) and CYR.search(n.value):
                if n.value not in found:
                    found.append(n.value)

    for path in FILES:
        for node in ast.walk(ast.parse(path.read_text(encoding="utf-8"))):
            if isinstance(node, ast.Call) and getattr(node.func, "id", "") == "t" and node.args:
                add(node.args[0])
            if isinstance(node, ast.Assign):
                names = {getattr(x, "id", "") for x in node.targets}
                if names & {"PAGES", "OPT_LEVELS", "JVM_PROFILES", "CHIP_NAMES", "THEMES", "FOLDER_LABELS", "SUBFOLDERS"}:
                    add(node.value)
            if isinstance(node, ast.For) and isinstance(node.iter, ast.Call):
                add(node.iter)
    return [s for s in found if s != "Українська"]


if __name__ == "__main__":
    for i, s in enumerate(strings()):
        print(i, repr(s))
