"""
Перевірка інтерфейсу там, де нема Tk: підмінює tkinter мінімальною імітацією,
проходить усі сторінки, теми й мови та (необов'язково) малює наближені знімки.
Це НЕ заміна перевірки у Windows.  python tests/gui_preview.py [папка_для_png]
"""
import itertools
import os
import sys
import tempfile
import types
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
os.environ["HOME"] = tempfile.mkdtemp()
FONTS = "/usr/share/fonts/truetype/dejavu/DejaVuSans{}.ttf"


class Var:
    def __init__(self, value=None):
        self.value, self.traces = ("" if value is None else value), []

    def get(self):
        return self.value

    def set(self, v):
        self.value = v
        for f in self.traces:
            f()

    def trace_add(self, _mode, f):
        self.traces.append(f)


class Widget:
    def __init__(self, master=None, **kw):
        self.opts, self.rows = dict(kw), []

    def config(self, **kw):
        self.opts.update(kw)

    configure = config

    def insert(self, _pos, text):
        self.rows.append(text)

    def delete(self, *_a):
        self.rows.clear()

    def curselection(self):
        return ()

    def winfo_rootx(self):
        return 0

    winfo_rooty = winfo_rootx

    def winfo_width(self):
        return 200

    winfo_height = winfo_reqheight = winfo_screenheight = winfo_width

    def __getattr__(self, name):
        if name.startswith("__"):
            raise AttributeError(name)
        return lambda *a, **k: None


class Canvas(Widget):
    def __init__(self, *a, **kw):
        super().__init__(*a, **kw)
        self.items, self.order, self.ids = {}, [], itertools.count(1)

    def _new(self, kind, coords, kw):
        i = next(self.ids)
        tags = kw.get("tags", ())
        self.items[i] = [kind, list(coords), kw, (tags,) if isinstance(tags, str) else tuple(tags)]
        self.order.append(i)
        return i

    def create_image(self, *c, **kw): return self._new("image", c, kw)
    def create_text(self, *c, **kw): return self._new("text", c, kw)
    def create_line(self, *c, **kw): return self._new("line", c, kw)
    def create_oval(self, *c, **kw): return self._new("oval", c, kw)
    def create_rectangle(self, *c, **kw): return self._new("rect", c, kw)
    def create_window(self, *c, **kw): return self._new("window", c, kw)

    def _find(self, key):
        if isinstance(key, int):
            return [key] if key in self.items else []
        return [i for i in self.order if key in self.items[i][3]]

    def delete(self, key):
        for i in self._find(key):
            del self.items[i]
            self.order.remove(i)

    def itemconfig(self, key, **kw):
        for i in self._find(key):
            self.items[i][2].update(kw)

    def coords(self, key, *new):
        found = self._find(key)
        if new and found:
            self.items[found[0]][1] = list(new)
        return self.items[found[0]][1] if found else [0, 0, 0, 0]

    def move(self, key, dx, dy):
        for i in self._find(key):
            c = self.items[i][1]
            self.items[i][1] = [v + (dy if n % 2 else dx) for n, v in enumerate(c)]

    def tag_raise(self, key, *_a):
        if isinstance(key, int) and key in self.items:
            self.order.remove(key)
            self.order.append(key)

    def winfo_width(self): return SIZE[0]
    def winfo_height(self): return SIZE[1]


class Tk(Widget):
    def update(self):
        pass

    def after(self, _ms, f=None, *a):
        return "job"


SIZE = [1000, 720]  # найменший дозволений розмір вікна
tk = types.ModuleType("tkinter")
tk.Tk, tk.Canvas, tk.TclError = Tk, Canvas, type("TclError", (Exception,), {})
tk.StringVar = tk.BooleanVar = tk.IntVar = Var
for n in ("Frame", "Label", "Entry", "Text", "Listbox", "Toplevel"):
    setattr(tk, n, type(n, (Widget,), {}))
font = types.ModuleType("tkinter.font")


def pil_font(spec):
    bold = len(spec) > 2 and "bold" in spec
    return ImageFont.truetype(FONTS.format("-Bold" if bold else ""), round(spec[1] * 1.25))


font.Font = lambda font: types.SimpleNamespace(measure=lambda s: pil_font(font).getlength(s))
fd = types.ModuleType("tkinter.filedialog")
fd.askopenfilename = lambda **_k: ""
tk.font, tk.filedialog = font, fd
tk.messagebox = types.ModuleType("tkinter.messagebox")
sys.modules.update({"tkinter": tk, "tkinter.font": font, "tkinter.filedialog": fd})
import PIL  # noqa: E402

imagetk = types.ModuleType("PIL.ImageTk")
imagetk.PhotoImage = lambda im: im.convert("RGBA")
sys.modules["PIL.ImageTk"] = PIL.ImageTk = imagetk
try:
    import minecraft_launcher_lib  # noqa: F401
except ImportError:
    mll = types.ModuleType("minecraft_launcher_lib")
    mll.utils = types.SimpleNamespace(get_version_list=lambda: [], get_installed_versions=lambda _d: [])
    mll.runtime = types.SimpleNamespace(get_version_runtime_information=lambda *_a: None)
    sys.modules["minecraft_launcher_lib"] = mll

import launcher  # noqa: E402


def wrap(text, f, width):
    out = []
    for para in str(text).split("\n"):
        line = ""
        for word in para.split(" "):
            test = (line + " " + word).strip() if line else word
            if width and line and f.getlength(test) > width:
                out.append(line)
                line = word
            else:
                line = test
        out.append(line)
    return out


def snapshot(app, path):
    c = app.canvas
    img = Image.new("RGBA", tuple(SIZE), (0, 0, 0, 255))
    bottom = [i for i in c.order if "bg" in c.items[i][3]]
    img.alpha_composite(app._bg_photo)
    d = ImageDraw.Draw(img)
    for i in c.order:
        if i in bottom or i not in c.items:
            continue
        kind, co, o, _tags = c.items[i]
        if o.get("state") == "hidden":
            continue
        if kind == "image" and o.get("image") is not None:
            p = o["image"]
            x, y = co
            if o.get("anchor") != "nw":
                x, y = x - p.width / 2, y - p.height / 2
            img.alpha_composite(p, (max(0, int(x)), max(0, int(y))))
        elif kind == "text":
            f = pil_font(o["font"])
            lines = wrap(o.get("text", ""), f, o.get("width", 0))
            lh = o["font"][1] * 1.65
            x, y = co
            a = o.get("anchor", "center")
            h = lh * len(lines)
            y -= h if a.startswith("s") else (0 if a.startswith("n") else h / 2)
            for ln in lines:
                lx = x - f.getlength(ln) if a.endswith("e") else x
                d.text((lx, y), ln, font=f, fill=o.get("fill", "#fff"))
                y += lh
        elif kind == "line":
            d.line(co, fill=o.get("fill", "#fff"), width=int(o.get("width", 1)))
        elif kind in ("oval", "rect"):
            if co[2] > co[0]:
                (d.ellipse if kind == "oval" else d.rectangle)(co, fill=o.get("fill") or None)
        elif kind == "window":
            x, y = co
            w, h = int(o["width"]), int(o["height"])
            wdg = o["window"]
            pal = app.pal
            d.rectangle([x, y, x + w, y + h], fill=pal["field"])
            if "var" in wdg.__dict__:
                rows, arrow = [wdg.var.get() or ""], True
            elif "textvariable" in wdg.opts:
                rows, arrow = [wdg.opts["textvariable"].get()], False
            else:
                rows, arrow = wdg.rows, False
            f = pil_font(("x", 10))
            ty = y + 5
            for r in rows:
                if ty + 16 <= y + h:
                    s = str(r)
                    while s and f.getlength(s) > w - 24:
                        s = s[:-1]
                    d.text((x + 4, ty), s, font=f, fill=pal["fg"])
                ty += 19
            if arrow:
                d.text((x + w - 14, y + 5), "▾", font=f, fill=pal["muted"])
    img.convert("RGB").save(path)


def overflow(app):
    """Тексти, що виходять за праву чи нижню межу вікна."""
    bad = []
    for kind, co, o, _t in app.canvas.items.values():
        if kind == "text":
            f = pil_font(o["font"])
            lines = wrap(o.get("text", ""), f, o.get("width", 0))
            right = co[0] if o.get("anchor", "").endswith("e") else co[0] + max(f.getlength(x) for x in lines)
            if right > SIZE[0] - 16 or co[1] + (len(lines) - 1) * o["font"][1] * 1.65 > SIZE[1] - 16:
                bad.append(str(o.get("text"))[:60])
    return bad


def main(out: str | None) -> int:
    tk_app = None
    # дістаємо клас App, не запускаючи цикл подій
    Tk.mainloop = lambda self: globals().__setitem__("APP", self)
    launcher.run_gui()
    app = tk_app or globals()["APP"]
    app._relayout()
    rendered, problems = 0, set()
    for edition in ("java", "bedrock"):
        app._set_edition(edition) if app.cfg["edition"] != edition else None
        for lang, name in launcher.LANGUAGES.items():
            app.var_lang.set(name)
            app._on_language()
            for theme in launcher.THEMES:
                app._set_theme(theme)
                app._bg_pil = app._compose_bg(theme, *SIZE)
                app._show_bg(app._bg_pil)
                for page, _title, _icon in app.PAGES[edition]:
                    app.page = page
                    app._render_ui()
                    rendered += 1
                    problems.update(f"{edition}/{lang}/{page}: {x}" for x in overflow(app))
                    if out and (lang == "uk" or (theme == "winter" and page in ("home", "settings", "accounts"))):
                        snapshot(app, Path(out) / f"{edition}-{lang}-{theme}-{page}.png")
    # вкладка «Друзі» у підключеному стані з прикладами всіх статусів
    app._set_edition("java") if app.cfg["edition"] != "java" else None
    app.friends._token = "x"
    app.friends.data.update(server="https://friends.example", enabled=True, code="ABCD-EFGH", name="Steve")
    now = 1_000_000.0
    base = {"online": False, "state": "offline", "where": "menu", "version": "", "server": "", "last_seen": 0}
    app.friend_data = {"now": now, "me": {"id": "m", "name": "Steve", "code": "ABCD-EFGH"}, "incoming": [{"id": "i", "name": "Alex_2000"}],
                       "outgoing": [{"id": "o", "name": "Kate"}],
                       "friends": [dict(base, id="1", name="Dmytro", online=True, state="playing", where="server",
                                        version="1.21.1", server="play.example.net:25565", last_seen=now),
                                   dict(base, id="2", name="Olena", online=True, state="playing", where="world", version="1.20.4", last_seen=now),
                                   dict(base, id="3", name="Max", online=True, state="online", last_seen=now),
                                   dict(base, id="4", name="Ihor", last_seen=now - 3 * 3600)]}
    for lang, name in launcher.LANGUAGES.items():
        app.var_lang.set(name)
        app._on_language()
        for theme in launcher.THEMES:
            app._set_theme(theme)
            app._bg_pil = app._compose_bg(theme, *SIZE)
            app._show_bg(app._bg_pil)
            app.page = "friends"
            app._render_ui()
            rendered += 1
            problems.update(f"java/{lang}/friends-on: {x}" for x in overflow(app))
            if out and (lang == "uk" or theme == "winter"):
                snapshot(app, Path(out) / f"java-{lang}-{theme}-friends-on.png")
    print(f"rendered {rendered} screens, overflow warnings: {len(problems)}")
    for p in sorted(problems):
        print("  ", p)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else None))
