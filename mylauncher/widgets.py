"""Темні випадаючі списки та діалоги замість стандартних білих елементів."""
import sys
import tkinter as tk

from .i18n import t

FONT = "Segoe UI" if sys.platform.startswith("win") else "TkDefaultFont"
KIND_COLORS = {"release": "#5fb83a", "snapshot": "#f2b134", "forge": "#7d8aa5", "fabric": "#d8c9a3",
               "neoforge": "#f08033", "quilt": "#a56ee0", "old": "#9a7b55", "installed": "#62c8ff"}
CHIP_NAMES = {"all": "Усі", "installed": "Встановлені", "release": "Release", "snapshot": "Snapshot",
              "forge": "Forge", "fabric": "Fabric", "neoforge": "NeoForge", "quilt": "Quilt", "old": "Старі"}


def _hex_colorref(color: str) -> int:
    c = color.lstrip("#")
    r, g, b = int(c[0:2], 16), int(c[2:4], 16), int(c[4:6], 16)
    return r | (g << 8) | (b << 16)


def _hwnd(win):
    import ctypes

    user32 = ctypes.windll.user32
    user32.GetParent.restype = ctypes.c_void_p
    user32.GetParent.argtypes = [ctypes.c_void_p]
    return user32.GetParent(win.winfo_id()) or win.winfo_id()


def dark_titlebar(win, caption: str = "#0c1424", text: str = "#e8eefc") -> None:
    """Темний заголовок вікна у Windows 10/11 (на Windows 11 ще й колір смуги) і примусове перемалювання рамки."""
    if not sys.platform.startswith("win"):
        return
    try:
        import ctypes

        win.update_idletasks()
        user32, dwm = ctypes.windll.user32, ctypes.windll.dwmapi
        hwnd = _hwnd(win)
        one = ctypes.c_int(1)
        for attr in (20, 19):  # DWMWA_USE_IMMERSIVE_DARK_MODE: Windows 10 2004+ / ранні збірки
            if dwm.DwmSetWindowAttribute(ctypes.c_void_p(hwnd), attr, ctypes.byref(one), 4) == 0:
                break
        for attr, color in ((35, caption), (36, text), (34, caption)):  # колір смуги, тексту, рамки (Windows 11)
            value = ctypes.c_int(_hex_colorref(color))
            dwm.DwmSetWindowAttribute(ctypes.c_void_p(hwnd), attr, ctypes.byref(value), 4)
        # NOMOVE | NOSIZE | NOZORDER | NOACTIVATE | FRAMECHANGED: без цього рамка лишається білою до перемальовування
        user32.SetWindowPos(ctypes.c_void_p(hwnd), None, 0, 0, 0, 0, 0x0002 | 0x0001 | 0x0004 | 0x0010 | 0x0020)
    except Exception:
        pass


def set_window_icon(win, ico_path) -> None:
    """Іконка в заголовку та на панелі завдань напряму через WM_SETICON (iconbitmap Tk часто дає стандартну)."""
    if not sys.platform.startswith("win"):
        return
    try:
        import ctypes

        user32 = ctypes.windll.user32
        user32.LoadImageW.restype = ctypes.c_void_p
        user32.LoadImageW.argtypes = [ctypes.c_void_p, ctypes.c_wchar_p, ctypes.c_uint, ctypes.c_int, ctypes.c_int,
                                      ctypes.c_uint]
        user32.SendMessageW.restype = ctypes.c_void_p
        user32.SendMessageW.argtypes = [ctypes.c_void_p, ctypes.c_uint, ctypes.c_void_p, ctypes.c_void_p]
        hwnd = _hwnd(win)
        for which, metric in ((0, 49), (1, 11)):  # ICON_SMALL / SM_CXSMICON, ICON_BIG / SM_CXICON
            size = user32.GetSystemMetrics(metric)
            handle = user32.LoadImageW(None, str(ico_path), 1, size, size, 0x0010)  # IMAGE_ICON, LR_LOADFROMFILE
            if handle:
                user32.SendMessageW(hwnd, 0x0080, which, handle)  # WM_SETICON
    except Exception:
        pass


def set_app_id(app_id: str = "MyLauncher.App") -> None:
    """Окрема група на панелі завдань зі своєю іконкою (не іконка Python/Tk)."""
    if sys.platform.startswith("win"):
        try:
            import ctypes

            ctypes.windll.shell32.SetCurrentProcessExplicitAppUserModelID(app_id)
        except Exception:
            pass


def fade(win, start: float, end: float, done=None, animate=True) -> None:
    steps = 6 if animate else 1

    def step(i):
        try:
            win.attributes("-alpha", start + (end - start) * i / steps)
        except tk.TclError:
            return
        if i < steps:
            win.after(18, step, i + 1)
        elif done:
            done()

    step(1)


class Dropdown(tk.Frame):
    """Поле вибору зі списком: пошук, категорії, кольорові іконки типів."""

    ROW = 30

    def __init__(self, master, variable, palette, animated=lambda: True):
        super().__init__(master, cursor="hand2")
        self.var, self.palette, self.animated = variable, palette, animated
        self.items: list = []
        self.kind_of = None  # функція: значення -> тип
        self.categories: tuple = ()
        self.installed: set = set()
        self.searchable = False
        self.popup = None
        self.label = tk.Label(self, textvariable=variable, anchor="w", font=(FONT, 11))
        self.arrow = tk.Label(self, text="▾", font=(FONT, 11))
        self.arrow.pack(side="right")
        self.label.pack(side="left", fill="both", expand=True)
        for w in (self, self.label, self.arrow):
            w.bind("<Button-1>", lambda _e: self.close() if self.popup else self.open())
        self.restyle()

    def restyle(self) -> None:
        p = self.palette()
        self.config(bg=p["field"])
        self.label.config(bg=p["field"], fg=p["fg"])
        self.arrow.config(bg=p["field"], fg=p["muted"])
        self.close()

    def set_items(self, items) -> None:
        self.items = list(items)

    def filtered(self, query: str, category: str) -> list:
        out = []
        for item in self.items:
            if query.lower() not in item.lower():
                continue
            if category == "installed" and item not in self.installed:
                continue
            if category not in ("all", "installed") and (not self.kind_of or self.kind_of(item) != category):
                continue
            out.append(item)
        return out

    def open(self) -> None:
        p = self.palette()
        top = self.popup = tk.Toplevel(self)
        top.overrideredirect(True)
        top.config(bg=p["muted"])
        body = tk.Frame(top, bg=p["field"])
        body.pack(fill="both", expand=True, padx=1, pady=1)
        self.query = tk.StringVar()
        self.category = "all"
        if self.searchable:
            tk.Label(body, text=t("Пошук"), bg=p["field"], fg=p["muted"], font=(FONT, 9)).pack(anchor="w", padx=8)
            ent = tk.Entry(body, textvariable=self.query, relief="flat", bg=p["field"], fg=p["fg"], font=(FONT, 11),
                           insertbackground=p["fg"], highlightthickness=1, highlightbackground=p["muted"],
                           highlightcolor=p["fg"])
            ent.pack(fill="x", padx=8, pady=(0, 6))
            self.query.trace_add("write", lambda *_: self._fill())
            ent.focus_force()
        self.chips = {}
        if self.categories:
            row_frame = None
            for i, cat in enumerate(self.categories):
                if i % 5 == 0:
                    row_frame = tk.Frame(body, bg=p["field"])
                    row_frame.pack(fill="x", padx=6)
                chip = tk.Label(row_frame, text=t(CHIP_NAMES[cat]), font=(FONT, 9), padx=6, pady=2, cursor="hand2")
                chip.pack(side="left", padx=2, pady=2)
                chip.bind("<Button-1>", lambda _e, c=cat: self._pick_category(c))
                self.chips[cat] = chip
        width = max(self.winfo_width() + 20, 360 if self.categories else 220)
        rows = 8 if self.searchable else min(8, max(1, len(self.items)))
        self.list = tk.Canvas(body, bg=p["field"], highlightthickness=0, width=width - 2, height=rows * self.ROW)
        self.list.pack(fill="both", expand=True)
        self.list.bind("<MouseWheel>", lambda e: self.list.yview_scroll(-1 if e.delta > 0 else 1, "units"))
        self.list.bind("<Button-4>", lambda _e: self.list.yview_scroll(-1, "units"))
        self.list.bind("<Button-5>", lambda _e: self.list.yview_scroll(1, "units"))
        self.list.bind("<Button-1>", self._click)
        self.list.bind("<Motion>", self._hover)
        self.list.config(yscrollincrement=self.ROW)
        self.width = width
        self._fill()
        top.update_idletasks()
        height = top.winfo_reqheight()
        x, y = self.winfo_rootx() - 10, self.winfo_rooty() + self.winfo_height() + 4
        if y + height > self.winfo_screenheight() - 40:
            y = self.winfo_rooty() - height - 4
        top.geometry(f"{width}x{height}+{x}+{max(0, y)}")
        top.bind("<Escape>", lambda _e: self.close())
        top.bind("<FocusOut>", lambda _e: self.after(80, self._check_focus))
        if not self.searchable:
            top.focus_force()
        fade(top, 0.0, 0.98, animate=self.animated())

    def _check_focus(self) -> None:
        if self.popup is None:
            return
        try:
            focus = self.focus_get()
        except (KeyError, tk.TclError):
            focus = None
        if focus is None or not str(focus).startswith(str(self.popup)):
            self.close()

    def _pick_category(self, cat: str) -> None:
        self.category = cat
        self._fill()

    def _fill(self) -> None:
        p = self.palette()
        for cat, chip in self.chips.items():
            on = cat == self.category
            chip.config(bg=p["logo"][0] if on else p["field"], fg=p["accent_fg"] if on else p["muted"])
        c = self.list
        c.delete("all")
        self.shown = self.filtered(self.query.get(), self.category)
        for i, item in enumerate(self.shown):
            y = i * self.ROW
            x = 10
            if self.kind_of:
                col = KIND_COLORS.get(self.kind_of(item), p["muted"])
                c.create_rectangle(10, y + 8, 24, y + 22, fill=col, outline="")
                c.create_rectangle(10, y + 8, 24, y + 12, fill="#ffffff", stipple="gray50", outline="")
                x = 34
            color = p["logo"][0] if item == self.var.get() else p["fg"]
            c.create_text(x, y + self.ROW / 2, text=item, anchor="w", fill=color, font=(FONT, 10))
            if item in self.installed:
                c.create_text(self.width - 16, y + self.ROW / 2, text="✓", fill=p["ok"], font=(FONT, 10, "bold"))
        if not self.shown:
            c.create_text(10, 15, text=t("Нічого не знайдено"), anchor="w", fill=p["muted"], font=(FONT, 10))
        c.config(scrollregion=(0, 0, self.width, max(1, len(self.shown)) * self.ROW))
        c.yview_moveto(0)

    def _row(self, event) -> int:
        return int(self.list.canvasy(event.y) // self.ROW)

    def _hover(self, event) -> None:
        self.list.delete("hover")
        i = self._row(event)
        if 0 <= i < len(self.shown):
            self.list.create_rectangle(2, i * self.ROW + 1, self.width - 4, (i + 1) * self.ROW - 1,
                                       outline=self.palette()["muted"], tags="hover")

    def _click(self, event) -> None:
        i = self._row(event)
        if 0 <= i < len(self.shown):
            self.var.set(self.shown[i])
            self.close()

    def close(self) -> None:
        top, self.popup = self.popup, None
        if top is not None:
            fade(top, 0.98, 0.0, top.destroy, animate=self.animated())


def dialog(parent, palette: dict, title: str, text: str, buttons=None, fields=()):
    """Темне вікно повідомлення. Повертає (індекс кнопки або None, значення полів)."""
    p = palette
    win = tk.Toplevel(parent)
    win.title(title)
    win.config(bg=p["field"], padx=22, pady=18)
    win.resizable(False, False)
    win.transient(parent)
    tk.Label(win, text=title, bg=p["field"], fg=p["fg"], font=(FONT, 13, "bold")).pack(anchor="w")
    tk.Label(win, text=text, bg=p["field"], fg=p["fg"], font=(FONT, 10), justify="left",
             wraplength=430).pack(anchor="w", pady=(8, 8))
    entries = []
    for label, secret in fields:
        tk.Label(win, text=label, bg=p["field"], fg=p["muted"], font=(FONT, 9)).pack(anchor="w")
        e = tk.Entry(win, show="•" if secret else "", width=44, relief="flat", bg=p["field"], fg=p["fg"],
                     insertbackground=p["fg"], highlightthickness=1, highlightbackground=p["muted"],
                     highlightcolor=p["fg"], font=(FONT, 11))
        e.pack(anchor="w", pady=(0, 8), ipady=3)
        entries.append(e)
    result: list = [None, []]
    row = tk.Frame(win, bg=p["field"])
    row.pack(anchor="e", pady=(8, 0))

    def choose(i):
        result[0], result[1] = i, [e.get() for e in entries]
        win.destroy()

    for i, name in enumerate(buttons or ["OK"]):
        b = tk.Label(row, text=name, font=(FONT, 10, "bold"), padx=18, pady=7, cursor="hand2",
                     bg=p["logo"][0] if i == 0 else p["field"], fg=p["accent_fg"] if i == 0 else p["muted"])
        b.pack(side="left", padx=(8, 0))
        b.bind("<Button-1>", lambda _e, i=i: choose(i))
    win.bind("<Return>", lambda _e: choose(0))
    win.bind("<Escape>", lambda _e: win.destroy())
    dark_titlebar(win)
    win.geometry(f"+{parent.winfo_rootx() + 260}+{parent.winfo_rooty() + 180}")
    win.wait_visibility()
    win.grab_set()
    (entries[0] if entries else win).focus_set()
    parent.wait_window(win)
    return result[0], result[1]
