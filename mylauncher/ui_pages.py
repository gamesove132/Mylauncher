"""Нові сторінки інтерфейсу: скіни, акаунти, сервери, Bedrock, розташування файлів."""
import io
import json
import os
import subprocess
import sys
import threading
import webbrowser
from pathlib import Path
from tkinter import filedialog

from PIL import Image, ImageTk

from . import accounts, bedrock, friends, servers, skins, storage, tlauncher
from .i18n import resource, t
from .widgets import dialog

SKIN_MODELS = {"classic": "Classic (Steve)", "slim": "Slim (Alex)"}
EDITION_NAMES = {"release": "Minecraft for Windows", "preview": "Minecraft Preview"}


class PagesMixin:
    # ---- спільне ----
    def info(self, title, text):
        dialog(self, self.pal, title, text)

    def error(self, text, title=None):
        self._log(text)
        dialog(self, self.pal, title or t("Помилка"), text)

    def confirm(self, title, text) -> bool:
        return dialog(self, self.pal, title, text, [t("Так"), t("Скасувати")])[0] == 0

    def run_bg(self, work, done):
        """Виконує work() у потоці; done(result) викликається в потоці інтерфейсу."""
        def job():
            try:
                result = work()
            except Exception as e:  # noqa: BLE001
                self.msgs.put(("error", self.explain(e)))
                self.msgs.put(("call", lambda: done(None)))
                return
            self.msgs.put(("call", lambda: done(result)))

        threading.Thread(target=job, daemon=True).start()

    def explain(self, e: Exception) -> str:
        if isinstance(e, accounts.AuthError):
            text = {"2fa": t("Потрібен код двофакторної автентифікації."),
                    "credentials": t("Невірний логін, пароль або код."),
                    "cancelled": t("Вхід скасовано або час очікування минув."),
                    "no_client_id": t("Спершу вкажіть Azure Client ID."),
                    "not_permitted": t("Ваш Azure-застосунок ще не схвалений Mojang для Minecraft API."),
                    "no_game": t("На цьому акаунті нема профілю Minecraft."),
                    "expired": t("Сесія недійсна. Увійдіть в акаунт знову.")}.get(e.code)
            return text or t("Помилка авторизації: {detail}", detail=e.detail)
        if type(e).__module__.startswith(("requests", "urllib3")):
            return t("Немає з'єднання з сервером. Перевірте інтернет.")
        return str(e)

    # ---- Скіни ----
    def _skin_image(self):
        path = self.var_skin.get().strip()
        try:
            return skins.load_skin(path) if path else skins.default_skin()
        except (OSError, ValueError):
            return skins.default_skin()

    def _model_key(self) -> str:
        return next((k for k, v in SKIN_MODELS.items() if v == self.var_model.get()), "classic")

    def page_skins(self, x0, y0, W, H):
        c, pal = self.canvas, self.pal
        self.title_block(x0, y0, t("Скіни"), t("Перегляд і вибір скіна"))
        top, hh = y0 + 76, H - 76
        pw = int(W * 0.40)
        self.card(x0, top, pw, hh, t("3D-перегляд"))
        skin = self._skin_image()
        view_h = min(hh - 90, int((pw - 20) / 0.7))
        item = c.create_image(x0 + pw / 2, top + 48 + view_h / 2, tags=("ui", "skin3d"))
        c.tag_raise(item)

        def draw():
            self._skin_photo = ImageTk.PhotoImage(skins.render(skin, self.skin_yaw, self._model_key(), view_h))
            c.itemconfig(item, image=self._skin_photo)

        def press(e):
            self._drag_x = e.x

        def drag(e):
            self.skin_yaw = (self.skin_yaw + (e.x - self._drag_x) * 1.2) % 360
            self._drag_x = e.x
            draw()

        c.tag_bind("skin3d", "<Button-1>", press)
        c.tag_bind("skin3d", "<B1-Motion>", drag)
        draw()
        self.T(x0 + 18, top + hh - 30, t("Тягніть мишею, щоб повернути"), 9, False, pal["muted"])

        rx = x0 + pw + 14
        rw = W - pw - 14
        self.card(rx, top, rw, hh, t("Активний скін"))
        ix, iw = rx + 18, rw - 36
        path = self.var_skin.get().strip()
        self.T(ix, top + 44, Path(path).name if path else t("Стандартний (скін не обрано)"), 10, True, width=iw)
        self.field(self.ent_skin, ix, top + 70, iw)
        bw = (iw - 8) // 2
        self.button(ix, top + 118, bw, 38, t("Обрати PNG"), self._pick_skin, "primary", icon="image")
        self.button(ix + bw + 8, top + 118, bw, 38, t("Прибрати"), self._clear_skin, icon="undo")
        self.label(ix, top + 168, t("Модель рук"))
        self.field(self.cmb_model, ix, top + 184, iw)
        acc = self.accounts.get()
        y = top + 234
        if acc and acc["type"] == "ely":
            self.button(ix, y, bw, 38, t("Скін з Ely.by"), self._fetch_ely_skin, icon="undo")
            self.button(ix + bw + 8, y, bw, 38, t("Змінити на Ely.by"),
                        lambda: webbrowser.open(accounts.ELY_SKIN_PAGE), icon="image")
        elif acc and acc["type"] == "microsoft":
            self.button(ix, y, iw, 38, t("Завантажити скін в акаунт Microsoft"), self._upload_ms_skin, icon="image")
        note = t("Локальний скін бачите лише ви: гра отримує його ресурспаком. Щоб скін бачили інші, потрібен "
                 "акаунт Microsoft або Ely.by і сервер, сумісний із цією системою скінів. Вибір моделі впливає "
                 "на перегляд і завантаження в акаунт; в офлайн-грі модель визначає нікнейм.")
        self.T(ix, y + 50, note, 9, False, pal["muted"], width=iw)

    def _clear_skin(self):
        self.var_skin.set("")
        self._save_now()
        self._render_ui()

    def _store_skin(self, data: bytes, name: str) -> str:
        folder = self.game_dir / "skins"
        folder.mkdir(parents=True, exist_ok=True)
        out = folder / name
        out.write_bytes(data)
        return str(out)

    def _fetch_ely_skin(self):
        acc = self.accounts.get()

        def done(result):
            if result is None:
                return
            if result == ():
                self.info("Ely.by", t("На Ely.by для цього ніку нема скіна."))
                return
            data, model = result
            Image.open(io.BytesIO(data)).verify()
            self.var_skin.set(self._store_skin(data, f"ely-{acc['name']}.png"))
            self.var_model.set(SKIN_MODELS[model])
            self._save_now()
            self._render_ui()

        self.run_bg(lambda: accounts.ely_textures(acc["name"]) or (), done)

    def _upload_ms_skin(self):
        path, acc = self.var_skin.get().strip(), self.accounts.get()
        if not path:
            self.info(t("Скіни"), t("Спершу оберіть PNG-файл скіна."))
            return
        if not self.confirm(t("Скіни"), t("Замінити скін акаунта {name}?", name=acc["name"])):
            return
        model, cid = self._model_key(), self.var_client_id.get().strip()

        def work():
            accounts.ms_upload_skin(accounts.ms_session(self.accounts, acc, cid), Path(path), model)
            return True

        self.run_bg(work, lambda ok: ok and self.info(t("Скіни"), t("Скін змінено.")))

    # ---- Акаунти ----
    def _account_kind(self, acc: dict) -> str:
        return {"microsoft": "Microsoft", "ely": "Ely.by"}.get(acc["type"], t("Офлайн"))

    def _on_nick_edited(self):
        """Якщо нікнейм вручну змінили, коли активний офлайн-акаунт з іншим іменем, активним стає звичайний профіль."""
        acc = self.accounts.get()
        if acc and acc["type"] == "offline" and acc["name"] != self.var_name.get().strip():
            self.accounts.active = ""
            self.accounts.save()

    def page_accounts(self, x0, y0, W, H):
        pal = self.pal
        self.title_block(x0, y0, t("Акаунти"), t("Скільки завгодно акаунтів: офлайн, Microsoft, Ely.by"))
        top = y0 + 76
        lh = 206
        lw = int((W - 14) * 0.6)
        self.card(x0, top, lw, lh, t("Збережені акаунти"))
        lst = self.lst_accounts
        lst.delete(0, "end")
        rows = [("", t("Офлайн-профіль: {name}", name=self.var_name.get()))]
        rows += [(a["key"], f"{a['name']}  ·  {self._account_kind(a)}") for a in self.accounts.accounts]
        self._account_keys = [k for k, _ in rows]
        for key, text in rows:
            lst.insert("end", ("✓  " if key == self.accounts.active else "     ") + text)
        self.canvas.create_window(x0 + 18, top + 44, window=lst, anchor="nw", width=lw - 36, height=lh - 100, tags="ui")
        self.button(x0 + 18, top + lh - 48, 170, 36, t("Зробити активним"), self._activate_account, "primary", icon="check")
        self.button(x0 + 196, top + lh - 48, 130, 36, t("Видалити"), self._logout_account, icon="undo")

        rx, rw = x0 + lw + 14, W - lw - 14
        self.card(rx, top, rw, lh, t("Новий офлайн-акаунт"))
        self.label(rx + 18, top + 42, t("Нікнейм"))
        self.field(self.ent_new_nick, rx + 18, top + 58, rw - 36)
        self.button(rx + 18, top + 104, rw - 36, 36, t("Додати акаунт"), self._add_offline_account, "primary")
        self.button(rx + 18, top + 148, rw - 36, 36, t("Імпорт з TLauncher"), self._import_tlauncher, icon="folder")

        y = top + lh + 14
        h2 = H - 76 - lh - 14
        half = (W - 14) // 2
        self.card(x0, y, half, h2, "Microsoft")
        self.label(x0 + 18, y + 44, t("Azure Client ID вашого застосунку"))
        self.field(self.ent_client, x0 + 18, y + 60, half - 36)
        self.button(x0 + 18, y + 108, half - 36, 40, t("Увійти через Microsoft"), self._login_ms, "primary",
                    enabled=not self.login_busy)
        self.T(x0 + 18, y + 160, t("Вхід відкривається в браузері на сайті Microsoft; пароль лаунчер не бачить. "
                                   "Потрібен Client ID, схвалений Mojang (див. README). Redirect URI: {uri}",
                                   uri=accounts.MS_REDIRECT), 9, False, pal["muted"], width=half - 36)
        x = x0 + half + 14
        self.card(x, y, half, h2, "Ely.by")
        self.button(x + 18, y + 48, half - 36, 40, t("Увійти через Ely.by"), self._login_ely, "primary",
                    enabled=not self.login_busy)
        self.T(x + 18, y + 100, t("Пароль надсилається лише на authserver.ely.by і не зберігається: лишається токен, "
                                  "захищений Windows. Скіни Ely.by видно на сумісних серверах. Для гри лаунчер "
                                  "завантажує authlib-injector."), 9, False, pal["muted"], width=half - 36)

    def _selected_account(self):
        sel = self.lst_accounts.curselection()
        return self._account_keys[sel[0]] if sel else None

    def _activate_account(self):
        key = self._selected_account()
        if key is None:
            self.info(t("Акаунти"), t("Оберіть рядок у списку."))
            return
        acc = self.accounts.get(key)
        if acc and acc["type"] == "offline":
            self.var_name.set(acc["name"])  # нікнейм у грі збігається з акаунтом
        self.accounts.active = key
        self.accounts.save()
        self._render_ui()

    def _add_offline_account(self, name: str | None = None):
        name = (name or self.var_new_nick.get()).strip()
        if not accounts.valid_nick(name):
            self.error(t("Нікнейм має містити 3-16 символів: латиниця, цифри або _."))
            return
        acc, created = self.accounts.add_offline(name, accounts.offline_uuid(name), activate=True)
        self.var_name.set(name)
        self.var_new_nick.set("")
        self._render_ui()
        if not created:
            self.info(t("Акаунти"), t("Такий акаунт уже є: {name}", name=name))

    def _import_tlauncher(self):
        names = tlauncher.find_nicknames()
        if not names:
            appdata = os.environ.get("APPDATA") or str(Path.home())
            path = filedialog.askopenfilename(
                title=t("Оберіть файл TLauncher"), initialdir=appdata,
                filetypes=[("TLauncher", "*.json *.properties"), (t("Усі файли"), "*.*")])
            if not path:
                self.info(t("Акаунти"), t("TLauncher не знайдено. Можна вказати файл профілів вручну."))
                return
            names = tlauncher.parse_file(Path(path))
        if not names:
            self.info(t("Акаунти"), t("У цьому файлі нікнеймів не знайдено."))
            return
        added = sum(1 for n in names if self.accounts.add_offline(n, accounts.offline_uuid(n), "tlauncher")[1])
        self._render_ui()
        self.info(t("Акаунти"), t("Знайдено нікнеймів: {found}, додано нових: {added}. Паролі та скіни TLauncher "
                                  "не переносяться.", found=len(names), added=added))

    def _logout_account(self):
        acc = self.accounts.get(self._selected_account() or self.accounts.active)
        if acc is None:
            self.info(t("Акаунти"), t("Оберіть акаунт у списку."))
            return
        text = (t("Видалити офлайн-акаунт {name}?", name=acc["name"]) if acc["type"] == "offline"
                else t("Вийти з акаунта {name}?", name=acc["name"]))
        if not self.confirm(t("Акаунти"), text):
            return
        if acc["type"] == "ely":
            self.run_bg(lambda: accounts.ely_logout(self.accounts, acc), lambda _r: self._render_ui())
        else:
            self.accounts.remove(acc["key"])
            self._render_ui()

    def _login_finished(self, acc):
        self.login_busy = False
        self._render_ui()
        if acc:
            self.info(t("Акаунти"), t("Ви увійшли як {name}.", name=acc["name"]))

    def _login_ms(self):
        cid = self.var_client_id.get().strip()
        if not cid:
            self.error(t("Спершу вкажіть Azure Client ID."))
            return
        self._save_now()
        self.login_busy = True
        self._render_ui()
        self.run_bg(lambda: accounts.ms_login(self.accounts, cid, lambda: self.closing), self._login_finished)

    def _login_ely(self):
        choice, values = dialog(self, self.pal, "Ely.by", t("Дані вашого акаунта Ely.by"),
                                [t("Увійти"), t("Скасувати")],
                                ((t("Логін або e-mail"), False), (t("Пароль"), True),
                                 (t("Код 2FA (якщо увімкнено)"), False)))
        if choice != 0 or not values[0] or not values[1]:
            return
        self.login_busy = True
        self._render_ui()
        self.run_bg(lambda: accounts.ely_login(self.accounts, values[0].strip(), values[1], values[2].strip()),
                    self._login_finished)

    # ---- Сервери ----
    def _edition_of_server(self) -> str:
        return "bedrock" if self.var_srv_edition.get() == "Bedrock" else "java"

    def page_servers(self, x0, y0, W, H):
        pal = self.pal
        self.title_block(x0, y0, t("Сервери"), t("Збережені сервери Java та Bedrock"))
        top = y0 + 76
        self.card(x0, top, W, 150, t("Додати сервер"))
        w1 = int((W - 36 - 16) * 0.34)
        w2 = int((W - 36 - 16) * 0.42)
        w3 = W - 36 - 16 - w1 - w2
        x = x0 + 18
        for text, widget, width in ((t("Назва"), self.ent_srv_name, w1), (t("IP або IP:порт"), self.ent_srv_addr, w2),
                                    (t("Редакція"), self.cmb_srv_edition, w3)):
            self.label(x, top + 42, text)
            self.field(widget, x, top + 58, width)
            x += width + 8
        self.button(x0 + 18, top + 104, 180, 36, t("Додати"), self._add_server, "primary")
        y = top + 164
        h = H - 76 - 164
        self.card(x0, y, W, h, t("Мої сервери"))
        lst = self.lst_servers
        lst.delete(0, "end")
        for s in self.server_list:
            kind = "Bedrock" if s["edition"] == "bedrock" else "Java"
            lst.insert("end", f"{s['name']}  ·  {s['host']}:{s['port']}  ·  {kind}")
        self.canvas.create_window(x0 + 18, y + 44, window=lst, anchor="nw", width=W - 36, height=h - 130, tags="ui")
        self.dyn["srv"] = self.T(x0 + 18, y + h - 80, self.server_status or t("Оберіть сервер у списку."),
                                 9, False, pal["muted"], width=W - 36)
        self.button(x0 + 18, y + h - 48, 170, 36, t("Підключитися"), self._join_server, "primary", icon="play",
                    enabled=not self.busy)
        self.button(x0 + 196, y + h - 48, 170, 36, t("Перевірити"), self._ping_server, icon="undo")
        self.button(x0 + 374, y + h - 48, 140, 36, t("Видалити"), self._delete_server)

    def _add_server(self):
        edition = self._edition_of_server()
        try:
            host, port = servers.parse_address(self.var_srv_addr.get(), edition)
        except ValueError:
            self.error(t("Неправильна адреса. Приклад: play.example.net:25565"))
            return
        name = self.var_srv_name.get().strip() or host
        self.server_list.append({"name": name, "host": host, "port": port, "edition": edition})
        servers.save(self.game_dir, self.server_list)
        self.server_status = ""
        if edition == "java":  # сервер з'являється і в списку «Мультиплеєр» самої гри
            self.server_status = {
                "added": t("Сервер додано і в список самої гри (Мультиплеєр)."),
                "exists": t("Цей сервер уже є в списку гри."),
                "unreadable": t("Сервер збережено, але файл servers.dat гри не вдалося прочитати, тож у списку гри його не буде."),
            }[servers.add_to_game_list(self.game_dir, name, host, port)]
        self.var_srv_name.set("")
        self.var_srv_addr.set("")
        self._render_ui()

    def _selected_server(self):
        sel = self.lst_servers.curselection()
        if not sel:
            self.info(t("Сервери"), t("Оберіть сервер у списку."))
            return None
        return self.server_list[sel[0]]

    def _delete_server(self):
        s = self._selected_server()
        if s and self.confirm(t("Сервери"), t("Видалити сервер {name}?", name=s["name"])):
            self.server_list.remove(s)
            servers.save(self.game_dir, self.server_list)
            if s["edition"] == "java":
                servers.remove_from_game_list(self.game_dir, s["name"], s["host"], s["port"])
            self._render_ui()

    def _ping_server(self):
        s = self._selected_server()
        if not s:
            return

        def work():
            ping = servers.ping_bedrock if s["edition"] == "bedrock" else servers.ping_java
            try:
                r = ping(s["host"], s["port"])
            except (OSError, ValueError):
                return t("{name}: не відповідає (може бути вимкнений або блокує перевірку).", name=s["name"])
            return t("{name}: онлайн {online}/{max}, версія {version}, {ms} мс", name=s["name"], **r)

        def done(text):
            self.server_status = text or ""
            if self.page == "servers":
                self._render_ui()

        self.run_bg(work, done)

    def _join_server(self):
        s = self._selected_server()
        if not s:
            return
        if s["edition"] == "java":
            self.pending_server = (s["host"], s["port"])
            self._on_play()
            self.pending_server = None
        elif not bedrock.is_windows():
            self.error(t("Bedrock доступний лише у Windows."))
        else:
            try:
                bedrock.open_uri(servers.bedrock_add_uri(s["name"], s["host"], s["port"],
                                                         bedrock.SCHEMES[self._bedrock_key()]))
            except OSError as e:
                self.error(str(e))

    # ---- Bedrock ----
    def _bedrock_key(self) -> str:
        return next((k for k, v in EDITION_NAMES.items() if self.var_bedrock.get().startswith(v + " ")
                     or self.var_bedrock.get() == v), "release")

    def _detect_bedrock(self):
        self.bedrock_state = "checking"
        if self.page == "bhome":
            self._render_ui()

        def work():
            try:
                return "ok", bedrock.detect()
            except Exception as e:  # noqa: BLE001
                return "error", str(e)

        def done(result):
            state, data = result or ("error", "")
            self.bedrock_state = state
            self.bedrock_found = data if state == "ok" else {}
            labels = [f"{EDITION_NAMES[k]} {v}" for k, v in self.bedrock_found.items()]
            self.cmb_bedrock.set_items(labels)
            wanted = self.cfg.get("bedrock_edition", "release")
            pick = next((s for s, k in zip(labels, self.bedrock_found) if k == wanted), labels[0] if labels else "")
            self.var_bedrock.set(pick)
            self._log(f"Bedrock: {state} {data}")
            if self.page == "bhome":
                self._render_ui()

        self.run_bg(work, done)

    def page_bhome(self, x0, y0, W, H):
        pal = self.pal
        self.title_block(x0, y0, "Bedrock Edition", t("Запуск офіційно встановленої гри"))
        cg = 10
        ch = max(100, min(132, int(H * 0.19)))
        cw = (W - (len(self.theme_keys) - 1) * cg) // len(self.theme_keys)
        ty = y0 + 76
        for i, key in enumerate(self.theme_keys):
            self._theme_card(x0 + i * (cw + cg), ty, cw, ch, key)
        cy = ty + ch + 22
        h = H - (cy - y0) - 66
        self.card(x0, cy, W, h, "Minecraft Bedrock")
        ix, iw = x0 + 18, W - 36
        self.canvas.create_image(x0 + W - 90, cy + 14, image=self.picture("bedrock.png", 68), anchor="nw", tags="ui")
        found = self.bedrock_found
        if self.bedrock_state == "checking":
            status, col = t("Перевіряю встановлення..."), pal["muted"]
        elif self.bedrock_state == "error":
            status, col = t("Не вдалося перевірити встановлення (потрібні Windows і PowerShell)."), pal["warn"]
        elif found:
            status, col = t("Встановлено"), pal["ok"]
        else:
            status, col = t("Minecraft Bedrock не знайдено на цьому комп'ютері."), pal["warn"]
        self.T(ix, cy + 48, status, 11, True, col, width=iw - 90)
        y = cy + 92
        if found:
            self.label(ix, y, t("Встановлена версія"))
            self.field(self.cmb_bedrock, ix, y + 16, iw)
            y += 66
        self.T(ix, y, t("Старі версії Bedrock недоступні: Microsoft Store та Xbox App встановлюють лише актуальну "
                        "Release або Preview. Лаунчер не обходить ліцензійні перевірки."), 9, False, pal["muted"], width=iw)
        bw = (iw - 16) // 3
        by = cy + h - 52
        self.button(ix, by, bw, 38, "Microsoft Store", lambda: self._open_store(bedrock.STORE_URL), icon="packs")
        self.button(ix + bw + 8, by, bw, 38, "Xbox", lambda: webbrowser.open(bedrock.XBOX_URL), icon="packs")
        self.button(ix + 2 * (bw + 8), by, bw, 38, t("Перевірити ще раз"), self._detect_bedrock, icon="undo")
        self.button(x0, y0 + H - 52, W, 52, t("Запустити Bedrock"), self._launch_bedrock, "primary", icon="play",
                    enabled=bool(found), size=13)

    def _open_store(self, url):
        try:
            bedrock.open_uri(url) if bedrock.is_windows() else webbrowser.open(bedrock.XBOX_URL)
        except OSError as e:
            self.error(str(e))

    def _launch_bedrock(self):
        self._save_now()
        try:
            bedrock.launch(self._bedrock_key())
        except OSError as e:
            self.error(t("Не вдалося запустити Bedrock: {e}", e=e))
            return
        if self.var_bclose.get():
            self.after(1500, self._on_close)

    def page_bpacks(self, x0, y0, W, H):
        pal = self.pal
        self.title_block(x0, y0, t("Пакунки Bedrock"), t("Імпорт ресурспаків та доповнень"))
        top = y0 + 76
        self.card(x0, top, W, 190, t("Імпорт .mcpack / .mcaddon"))
        self.T(x0 + 18, top + 46, t("Лаунчер перевіряє файл і передає його Minecraft, а гра сама виконує імпорт."),
               10, False, pal["muted"], width=W - 36)
        self.button(x0 + 18, top + 92, 240, 42, t("Обрати файл"), self._import_pack, "primary", icon="packs")
        self.button(x0 + 270, top + 92, 240, 42, t("Папка даних гри"), self._open_bedrock_data, icon="folder")

    def _import_pack(self):
        path = filedialog.askopenfilename(title=t("Обрати файл"), filetypes=[("Bedrock", "*.mcpack *.mcaddon")])
        if not path:
            return
        try:
            names = bedrock.check_pack(Path(path))
        except (ValueError, OSError):
            self.error(t("Це не схоже на коректний .mcpack або .mcaddon."))
            return
        if not bedrock.is_windows() or not self.bedrock_found:
            self.error(t("Minecraft Bedrock не знайдено на цьому комп'ютері."))
            return
        try:
            bedrock.import_pack(Path(path))
        except OSError as e:
            self.error(str(e))
            return
        self.info("Bedrock", t("Передано в Minecraft: {names}. Результат імпорту покаже гра.", names=", ".join(names)))

    def _open_bedrock_data(self):
        folder = bedrock.data_dir(self._bedrock_key()) if bedrock.is_windows() else None
        if folder is None:
            self.error(t("Папку даних не знайдено. Запустіть Bedrock хоча б один раз."))
            return
        bedrock.open_uri(str(folder))

    def picture(self, name: str, size: int):
        key = ("pic", name, size)
        if key not in self._cache:
            with Image.open(resource("assets", name)) as im:
                self._cache[key] = ImageTk.PhotoImage(im.convert("RGBA").resize((size, size)))
        return self._cache[key]


    # ================================================================
    #  Розташування файлів (2.1)
    # ================================================================
    FOLDER_LABELS = (("versions", "Версії"), ("libraries", "Бібліотеки"), ("assets", "Ресурси гри"),
                     ("mods", "Моди"), ("resourcepacks", "Ресурспаки"), ("saves", "Світи"),
                     ("screenshots", "Скріншоти"), ("logs", "Журнали"), ("backups", "Копії"),
                     ("other", "Інше (акаунти, налаштування)"))

    def _open_path(self, path: Path):
        try:
            if sys.platform.startswith("win"):
                os.startfile(path)  # type: ignore[attr-defined]
            elif sys.platform == "darwin":
                subprocess.Popen(["open", str(path)])
            else:
                subprocess.Popen(["xdg-open", str(path)])
        except OSError as e:
            self.error(str(e))

    def _open_game_dir(self):
        d = self.game_dir
        if not storage.is_available(d):
            self.error(t("Диск з папкою гри зараз недоступний: {path}", path=d))
            return
        try:
            d.mkdir(parents=True, exist_ok=True)
        except OSError as e:
            self.error(str(e))
            return
        self._open_path(d)

    def _refresh_storage_stats(self):
        gd = self.game_dir
        self.storage_stats = {"path": str(gd), "loading": True}

        def work():
            sizes = storage.folder_sizes(gd)
            try:
                import shutil
                du = shutil.disk_usage(storage.nearest_existing(gd))
                total, free = du.total, du.free
            except OSError:
                total = free = 0
            return {"path": str(gd), "sizes": sizes, "used": sum(sizes.values()), "total": total, "free": free}

        def done(res):
            if res and res["path"] == str(self.game_dir):
                self.storage_stats = res
                if self.page == "storage":
                    self._render_ui()

        self.run_bg(work, done)

    def page_storage(self, x0, y0, W, H):
        if self.cfg.get("edition") == "bedrock":
            return self._page_storage_bedrock(x0, y0, W, H)
        pal = self.pal
        gd = self.game_dir
        self.title_block(x0, y0, t("Розташування файлів"), t("Де лаунчер зберігає версії, моди та світи"))
        if self.storage_stats.get("path") != str(gd):
            self._refresh_storage_stats()
        st = self.storage_stats
        top = y0 + 76
        ch = 222
        ix, iw = x0 + 18, W - 36
        self.card(x0, top, W, ch, t("Папка гри"))
        self.T(ix, top + 42, str(gd), 12, True, width=iw)
        if not storage.is_available(gd):
            self.T(ix, top + 68, t("Диск з цією папкою недоступний."), 9, True, pal["err"], width=iw)
        elif st.get("loading"):
            self.T(ix, top + 68, t("Рахую зайняте місце..."), 9, False, pal["muted"], width=iw)
        elif st.get("total"):
            self.T(ix, top + 68, t("Гра займає {used}. На диску вільно {free} з {total}.", used=storage.human(st["used"]),
                                   free=storage.human(st["free"]), total=storage.human(st["total"])), 9, False, pal["fg"], width=iw)
            by = top + 96
            self.canvas.create_rectangle(ix, by, ix + iw, by + 10, fill=pal["field"], outline="", tags="ui")
            others = max(0, st["total"] - st["free"] - st["used"])
            w_others = iw * others / st["total"]
            w_game = max(2, iw * st["used"] / st["total"]) if st["used"] else 0
            self.canvas.create_rectangle(ix, by, ix + w_others, by + 10, fill=pal["muted"], outline="", tags="ui")
            self.canvas.create_rectangle(ix + w_others, by, ix + w_others + w_game, by + 10, fill=pal["logo"][0],
                                         outline="", tags="ui")
            self.T(ix, by + 16, t("Колір теми: гра. Сірий: інші дані на цьому диску."), 8, False, pal["muted"], width=iw)
        busy = self.transfer_cancel is not None
        if busy:
            self.dyn["tr"] = self.T(ix, top + 142, self.transfer_text, 10, True, pal["fg"], width=iw)
            self.button(ix, top + ch - 56, iw, 40, t("Скасувати перенесення"), self.transfer_cancel.set, "secondary", icon="undo")
        else:
            bw = (iw - 8) // 2
            self.button(ix, top + ch - 56, bw, 40, t("Змінити розташування"), self._on_change_storage, "primary", icon="folder")
            self.button(ix + bw + 8, top + ch - 56, bw, 40, t("Відкрити папку"), self._open_game_dir, "secondary", icon="folder")
        c2 = top + ch + 14
        h2 = H - 76 - ch - 14
        self.card(x0, c2, W, h2, t("Що зберігається в цій папці"))
        sizes = st.get("sizes")
        half = (len(self.FOLDER_LABELS) + 1) // 2
        colw = iw // 2
        for i, (key, label) in enumerate(self.FOLDER_LABELS):
            cx = ix + (i // half) * colw
            cy = c2 + 44 + (i % half) * 26
            self.T(cx, cy, t(label), 9, False, pal["muted"], width=colw - 110)
            val = storage.human(sizes[key]) if sizes else "..."
            self.T(cx + colw - 24, cy, val, 9, True, pal["fg"], anchor="ne")
        self.T(ix, c2 + 44 + half * 26 + 6, t("Програма й ігрові дані незалежні: видалення чи оновлення лаунчера не торкається "
                                              "світів, модів, ресурспаків та акаунтів."), 9, False, pal["muted"], width=iw)

    # ---- зміна розташування ----
    def _storage_error_text(self, e: "storage.StorageError") -> str:
        return {"same": t("Це вже поточна папка гри."),
                "nested": t("Нова папка не може лежати всередині старої (і навпаки). Оберіть іншу."),
                "not_empty": t("Папка не порожня. Оберіть порожню або нову папку."),
                "not_writable": t("У цю папку не вдається записати файли. Оберіть іншу."),
                "no_space": t("На цьому диску замало вільного місця."),
                "copy": t("Не вдалося скопіювати файл: {detail}", detail=e.detail),
                "verify": t("Перевірка не пройшла, файл відрізняється від оригіналу: {detail}", detail=e.detail),
                "pointer": t("Не вдалося зберегти новий шлях: {detail}", detail=e.detail),
                "cancelled": t("Перенесення скасовано.")}.get(e.code, str(e))

    def _on_change_storage(self):
        if self.busy or self.transfer_cancel is not None:
            self.error(t("Дочекайтесь завершення поточної операції."))
            return
        if self.game_proc is not None and self.game_proc.poll() is None:
            self.error(t("Закрийте гру перед зміною розташування файлів."))
            return
        old = self.game_dir
        chosen = filedialog.askdirectory(title=t("Оберіть папку для даних гри"), mustexist=False,
                                         initialdir=str(storage.nearest_existing(old)))
        if not chosen:
            return
        new = storage.suggest_target(Path(chosen))
        if storage._same(new, old):
            self.info(t("Розташування файлів"), t("Це вже поточна папка гри."))
            return

        def work():
            return storage.used_space(old), storage.free_space(new)

        def done(res):
            if res:
                self._ask_storage_mode(old, new, *res)

        self.msgs.put(("status", t("Рахую розмір даних...")))
        self.run_bg(work, done)

    def _ask_storage_mode(self, old: Path, new: Path, used: int, free: int):
        self.msgs.put(("status", ""))
        text = t("Нова папка: {new}\n\nЗараз у папці гри {used}. На новому диску вільно {free}.\n\n"
                 "Перенести всі дані (світи, моди, ресурспаки, версії) чи почати з чистої папки? "
                 "Старі файли не видаляються, доки перенесення не перевірено.", new=new, used=storage.human(used),
                 free=storage.human(free))
        idx, _ = dialog(self, self.pal, t("Змінити розташування"), text,
                        [t("Перенести всі дані"), t("Почати з чистої папки"), t("Скасувати")])
        if idx not in (0, 1):
            return
        try:
            storage.check_target(new, old, used if idx == 0 else 0)
        except storage.StorageError as e:
            self.error(self._storage_error_text(e))
            return
        self._start_transfer(old, new, "move" if idx == 0 else "clean")

    def _set_transfer_text(self, text: str):
        self.transfer_text = text
        if "tr" in self.dyn:
            self.canvas.itemconfig(self.dyn["tr"], text=text)

    def _start_transfer(self, old: Path, new: Path, mode: str):
        self._save_now()
        self.transfer_cancel = cancel = threading.Event()
        self.transfer_text = t("Підготовка...")
        self.show_page("storage")
        self._set_busy(True)

        def progress(stage, frac):
            label = t("Копіювання файлів...") if stage == "copy" else t("Перевірка цілісності...")
            self.msgs.put(("progress", frac * 100))
            self.msgs.put(("call", lambda: self._set_transfer_text(f"{label} {frac * 100:.0f}%")))

        def job():
            try:
                res = storage.transfer(old, new, mode, progress, cancel)
            except storage.StorageError as e:
                self.msgs.put(("call", lambda e=e: self._transfer_failed(e)))
                return
            except Exception as e:  # noqa: BLE001
                err = storage.StorageError("copy", str(e))
                self.msgs.put(("call", lambda: self._transfer_failed(err)))
                return
            self.msgs.put(("call", lambda: self._transfer_done(old, new, mode, res)))

        threading.Thread(target=job, daemon=True).start()

    def _transfer_finish_ui(self):
        self.transfer_cancel = None
        self.transfer_text = ""
        self._set_progress(0)
        self._set_busy(False)

    def _transfer_failed(self, e: "storage.StorageError"):
        self._transfer_finish_ui()
        self.storage_stats = {}
        if e.code == "cancelled":
            self.info(t("Розташування файлів"), t("Перенесення скасовано. Лаунчер працює зі старою папкою, нічого не втрачено."))
        else:
            self.error(self._storage_error_text(e) + "\n\n" +
                       t("Старий шлях збережено, перенесені частини нової папки прибрано."))

    def _transfer_done(self, old: Path, new: Path, mode: str, res: dict):
        if mode == "move":  # шляхи до скіна, фону й Java, що лежали в старій папці
            for var in (self.var_skin, self.var_bg, self.var_java):
                var.set(storage.rebase_path(var.get().strip(), old, new))
        self._save_now()
        self.accounts = accounts.AccountStore(new)
        self.server_list = servers.load(new)
        self._friends_reload()
        self.storage_stats = {}
        self._transfer_finish_ui()
        self._reload_versions()
        self._refresh_lists()
        self._render_ui()
        if mode == "clean":
            self.info(t("Розташування файлів"), t("Готово. Лаунчер працює з новою порожньою папкою: {new}\n"
                                                  "Акаунти перенесено. Стара папка залишилась без змін: {old}", new=new, old=old))
            return
        idx, _ = dialog(self, self.pal, t("Перенесення завершено"),
                        t("Дані перенесено та перевірено. Тепер усе працює з {new}.\n\n"
                          "Видалити старі файли з {old}? Резервна копія налаштувань збережена в {backup}.",
                          new=new, old=old, backup=res["backup"]),
                        [t("Залишити старі файли"), t("Видалити старі файли")])
        if idx == 1:
            def work():
                return storage.delete_old(old, res["files"], new)

            def done(n):
                if n is not None:
                    self.info(t("Розташування файлів"), t("Видалено файлів зі старої папки: {n}", n=n))
            self.run_bg(work, done)

    def _check_storage_available(self):
        if storage.is_available():
            return
        idx, _ = dialog(self, self.pal, t("Диск з даними недоступний"),
                        t("Папка гри {path} зараз недоступна: диск відключений або шлях змінено. Підключіть диск і запустіть "
                          "лаунчер знову, або тимчасово працюйте зі стандартною папкою (збережений шлях не зміниться).",
                          path=self.game_dir),
                        [t("Стандартна папка тимчасово"), t("Закрити лаунчер")])
        if idx == 0:
            storage.use_temporarily(storage.default_location())
            self.accounts = accounts.AccountStore(self.game_dir)
            self.server_list = servers.load(self.game_dir)
            self._friends_reload()
            self.storage_stats = {}
            self._reload_versions()
            self._refresh_lists()
            self._render_ui()
        else:
            self._on_close()

    # ---- Bedrock: де лежать дані ----
    def _page_storage_bedrock(self, x0, y0, W, H):
        pal = self.pal
        key = self._bedrock_key()
        self.title_block(x0, y0, t("Дані Bedrock"), t("Де Windows зберігає світи та ресурспаки"))
        info = bedrock.data_info(key) if bedrock.is_windows() else {"root": None, "real": None, "folders": {}}
        top = y0 + 76
        ch = 262
        ix, iw = x0 + 18, W - 36
        self.card(x0, top, W, ch, t("Папка даних Bedrock"))
        root = info["root"]
        if root is None:
            self.T(ix, top + 42, t("Папку даних не знайдено. Запустіть Bedrock хоча б один раз."), 10, True, pal["warn"], width=iw)
        else:
            self.T(ix, top + 42, str(root), 11, True, width=iw)
            y = top + 70
            if info["real"]:
                self.T(ix, y, t("Це посилання на інше місце: {path}", path=info["real"]), 9, True, pal["ok"], width=iw)
                y += 24
            for name, label in bedrock.SUBFOLDERS:
                path = info["folders"][name]
                self.T(ix, y, t(label), 9, False, pal["muted"])
                self.T(ix + 130, y, str(path) if path.is_dir() else t("ще не створено"), 9, False, pal["fg"], width=iw - 130)
                y += 24
        bw = (iw - 16) // 3
        by = top + ch - 56
        on = root is not None
        self.button(ix, by, bw, 40, t("Папка даних гри"), self._open_bedrock_data, "primary", icon="folder", enabled=on)
        self.button(ix + bw + 8, by, bw, 40, t("Світи"), lambda: self._open_bedrock_sub("minecraftWorlds"),
                    "secondary", icon="folder", enabled=on)
        self.button(ix + 2 * (bw + 8), by, bw, 40, t("Ресурспаки"), lambda: self._open_bedrock_sub("resource_packs"),
                    "secondary", icon="folder", enabled=on)
        c2 = top + ch + 14
        self.card(x0, c2, W, H - 76 - ch - 14, t("Як це працює"))
        self.T(ix, c2 + 44, t("Bedrock Edition установлюють Microsoft Store або Xbox App, і саме Windows керує його даними: "
                              "світи, ресурспаки та доповнення лежать у папці com.mojang у вашому профілі (зазвичай на диску C:). "
                              "Лаунчер цю папку не переносить і не змінює, щоб нічого не зламати.\n\n"
                              "Куди встановлюється сама гра, обирають у Xbox App або Microsoft Store. Якщо у вашій версії "
                              "гри є параметр сховища, він у налаштуваннях гри: лаунчер лише покаже, де дані зараз."),
               9, False, pal["muted"], width=iw)

    def _open_bedrock_sub(self, name: str):
        info = bedrock.data_info(self._bedrock_key()) if bedrock.is_windows() else {"folders": {}}
        path = info["folders"].get(name)
        if path is None or not path.is_dir():
            self.error(t("Цієї папки ще нема. Запустіть Bedrock і створіть світ або імпортуйте пакунок."))
            return
        bedrock.open_uri(str(path))


    # ================================================================
    #  Друзі (2.2)
    # ================================================================
    def _friends_error_text(self, e: "friends.FriendsError") -> str:
        return {"no_server": t("Вкажіть адресу сервера статусів."),
                "network": t("Немає зв'язку із сервером статусів. Перевірте адресу та інтернет."),
                "unauthorized": t("Сервер не впізнав ваш акаунт. Підключіться до друзів заново."),
                "not_found": t("Такого коду не знайдено."), "already": t("Ця людина вже у ваших друзях."),
                "self": t("Це ваш власний код."), "rate": t("Забагато спроб. Спробуйте пізніше."),
                "limit": t("Досягнуто ліміт друзів."), "bad_name": t("Ім'я має містити 1-24 символи.")
                }.get(e.code, t("Помилка сервера друзів: {detail}", detail=e.detail or e.code))

    def _friend_text(self, f: dict) -> tuple[str, str]:
        level, key, p = friends.describe(f, self.friend_data.get("now", 0) or 0)
        texts = {"server": lambda: t("Грає {version} · сервер {server}", **p),
                 "server_hidden": lambda: t("Грає {version} · на сервері", **p),
                 "world": lambda: t("Грає {version} · у світі", **p),
                 "menu": lambda: t("Грає {version} · у меню", **p),
                 "online": lambda: t("У мережі"), "never": lambda: t("Ще не був у мережі"),
                 "minutes": lambda: t("Був у мережі {n} хв тому", **p),
                 "hours": lambda: t("Був у мережі {n} год тому", **p),
                 "days": lambda: t("Був у мережі {n} дн тому", **p)}
        text = texts[key]()
        return level, text

    def _friend_rows(self) -> list[tuple[str, dict]]:
        d = self.friend_data
        rows = [("in", x) for x in d.get("incoming", [])]
        rows += [("friend", x) for x in d.get("friends", [])]
        rows += [("out", x) for x in d.get("outgoing", [])]
        return rows

    def _on_friend_select(self, _e=None):
        sel = self.lst_friends.curselection()
        rows = getattr(self, "_friend_rows_cache", [])
        self._friend_sel_id = rows[sel[0]][1]["id"] if sel and sel[0] < len(rows) else None

    def page_friends(self, x0, y0, W, H):
        pal = self.pal
        fc = self.friends
        self.title_block(x0, y0, t("Друзі"), t("Хто в мережі, хто грає, і приєднання до сервера однією кнопкою"))
        top = y0 + 76
        ix = x0 + 18
        if not fc.enabled:
            self._page_friends_connect(x0, top, W, H - 76)
            return
        ch = 168
        half = (W - 14) // 2
        # мій код
        self.card(x0, top, half, ch, t("Мій код друга"))
        self.T(ix, top + 44, fc.data["code"], 17, True, pal["logo"][0])
        self.button(x0 + half - 18 - 130, top + 38, 130, 34, t("Копіювати"), self._friends_copy, icon="check")
        self.toggle(ix, top + 92, t("Показувати мій сервер друзям"), self.var_fr_share, self._friends_toggle_share, half - 36)
        self.T(ix, top + 124, t("Щоб друзі бачили вас у грі, лаунчер лишається відкритим під час гри."), 8, False,
               pal["muted"], width=half - 36)
        # додати друга
        bx = x0 + half + 14
        self.card(bx, top, W - half - 14, ch, t("Додати друга"))
        self.label(bx + 18, top + 42, t("Код друга"))
        self.field(self.ent_fr_code, bx + 18, top + 58, W - half - 14 - 36)
        bw = (W - half - 14 - 36 - 8) // 2
        self.button(bx + 18, top + 108, bw, 38, t("Додати"), self._friends_add, "primary")
        self.button(bx + 26 + bw, top + 108, bw, 38, t("Вимкнути"), self._friends_disable)
        # список
        y = top + ch + 14
        h = H - 76 - ch - 14
        self.card(x0, y, W, h, t("Друзі"))
        lst = self.lst_friends
        lst.delete(0, "end")
        rows = self._friend_rows()
        self._friend_rows_cache = rows
        sel_index = None
        for i, (kind, f) in enumerate(rows):
            if kind == "in":
                lst.insert("end", "✉  " + t("{name}  ·  хоче додати вас у друзі", name=f["name"]))
                color = pal["warn"]
            elif kind == "out":
                lst.insert("end", "…  " + t("{name}  ·  очікує підтвердження", name=f["name"]))
                color = pal["muted"]
            else:
                level, text = self._friend_text(f)
                lst.insert("end", f"●  {f['name']}  ·  {text}")
                color = {"playing": pal["logo"][0], "online": pal["ok"], "offline": pal["muted"]}[level]
            lst.itemconfig(i, fg=color)
            if f["id"] == getattr(self, "_friend_sel_id", None):
                sel_index = i
        if not rows:
            lst.insert("end", "     " + t("Поки нікого. Обміняйтесь кодами з другом і додайте один одного."))
        if sel_index is not None:
            lst.selection_set(sel_index)
        self.canvas.create_window(x0 + 18, y + 44, window=lst, anchor="nw", width=W - 36, height=h - 140, tags="ui")
        status = self.friend_error or self.friend_status or t("Оберіть друга у списку.")
        self.dyn["fr"] = self.T(ix, y + h - 86, status, 9, False, pal["err"] if self.friend_error else pal["muted"], width=W - 36)
        by = y + h - 50
        self.button(ix, by, 160, 36, t("Приєднатися"), self._friends_join, "primary", icon="play", enabled=not self.busy)
        self.button(ix + 168, by, 130, 36, t("Прийняти"), self._friends_accept, icon="check")
        self.button(ix + 306, by, 130, 36, t("Видалити"), self._friends_remove)
        self.button(ix + 444, by, 120, 36, t("Оновити"), self._friends_wake, icon="undo")

    def _page_friends_connect(self, x0, top, W, H):
        pal = self.pal
        fc = self.friends
        ix = x0 + 18
        h = min(H, 330)
        if fc.registered:  # акаунт є, але друзів вимкнено
            self.card(x0, top, W, 190, t("Друзі вимкнено"))
            self.T(ix, top + 44, t("Ваш акаунт друзів збережено. Увімкніть, щоб знову показувати статус і бачити друзів."),
                   10, False, pal["fg"], width=W - 36)
            self.button(ix, top + 112, 200, 40, t("Увімкнути друзів"), self._friends_enable, "primary")
            self.button(ix + 212, top + 112, 250, 40, t("Видалити акаунт друзів"), self._friends_delete)
            return
        self.card(x0, top, W, h, t("Підключення до друзів"))
        half = (W - 36 - 12) // 2
        self.label(ix, top + 42, t("Адреса сервера статусів"))
        self.field(self.ent_fr_server, ix, top + 58, half)
        self.label(ix + half + 12, top + 42, t("Ваше ім'я для друзів"))
        self.field(self.ent_fr_name, ix + half + 12, top + 58, half)
        self.button(ix, top + 112, 220, 40, t("Підключитися"), self._friends_register, "primary", enabled=not self.login_busy)
        self.T(ix, top + 172, t("Друзі працюють через невеликий сервер статусів: його запускаєте ви або хтось із друзів "
                                "(інструкція в папці server). Усі мають вказати ту саму адресу. Статус бачать лише "
                                "ті, кого ви додали й хто додав вас. Без входу в Microsoft це теж працює: достатньо будь-якого акаунта."),
               9, False, pal["muted"], width=W - 36)

    # ---- дії ----
    def _friends_call(self, fn, on_ok):
        def work():
            try:
                return "ok", fn()
            except friends.FriendsError as e:
                return "err", e

        def done(res):
            if res is None:
                return
            if res[0] == "err":
                self.error(self._friends_error_text(res[1]))
            else:
                on_ok(res[1])

        self.run_bg(work, done)

    def _friends_register(self):
        name = self.var_fr_name.get().strip() or self.var_name.get().strip()
        url = self.var_fr_server.get().strip()
        if not url:
            self.error(t("Вкажіть адресу сервера статусів."))
            return
        self.friends.set_server(url)

        def ok(_data):
            self.var_fr_share.set(bool(self.friends.data["share_server"]))
            self._friends_start()
            self._render_ui()

        self._friends_call(lambda: self.friends.register(name), ok)

    def _friends_add(self):
        code = self.var_fr_code.get().strip()
        if not code:
            self.error(t("Введіть код друга."))
            return

        def ok(res):
            self.var_fr_code.set("")
            if res.get("result") == "friends":
                self.friend_status = t("Тепер ви друзі: {name}", name=res.get("name", ""))
            else:
                self.friend_status = t("Запит надіслано: {name}. Друг має ввести ваш код або прийняти запит.",
                                       name=res.get("name", ""))
            self._friends_wake()
            self._render_ui()

        self._friends_call(lambda: self.friends.request(code), ok)

    def _selected_friend(self):
        sel = self.lst_friends.curselection()
        rows = getattr(self, "_friend_rows_cache", [])
        if not sel or sel[0] >= len(rows):
            self.info(t("Друзі"), t("Оберіть друга у списку."))
            return None
        return rows[sel[0]]

    def _friends_accept(self):
        row = self._selected_friend()
        if not row:
            return
        kind, f = row
        if kind != "in":
            self.info(t("Друзі"), t("Прийняти можна лише вхідний запит."))
            return
        self._friends_call(lambda: self.friends.accept(f["id"]), lambda _r: (self._friends_wake(), self._render_ui()))

    def _friends_remove(self):
        row = self._selected_friend()
        if not row:
            return
        kind, f = row
        text = t("Видалити {name} зі списку?", name=f["name"])
        if not self.confirm(t("Друзі"), text):
            return
        fn = self.friends.remove if kind == "friend" else self.friends.decline
        self._friends_call(lambda: fn(f["id"]), lambda _r: (self._friends_wake(), self._render_ui()))

    def _friends_join(self):
        row = self._selected_friend()
        if not row:
            return
        kind, f = row
        if kind != "friend":
            self.info(t("Друзі"), t("Оберіть друга зі списку, а не запит."))
            return
        if not f["online"] or f["where"] != "server":
            self.info(t("Друзі"), t("Друг зараз не на сервері. Приєднатися можна лише до серверів: до одиночних світів "
                                    "підключитися неможливо."))
            return
        if not f["server"]:
            self.info(t("Друзі"), t("Друг приховав адресу свого сервера."))
            return
        addr = friends.parse_server_address(f["server"])
        if addr is None:
            self.error(t("Адреса сервера друга некоректна: {server}", server=f["server"]))
            return
        if self.busy or (self.game_proc is not None and self.game_proc.poll() is None):
            self.error(t("Дочекайтесь завершення поточної операції."))
            return
        found = friends.resolve_join_version(f["version"], self._all_version_ids(), self.cmb_version.installed)
        if found is None:
            self.error(t("Версію друга ({version}) не знайдено в списку версій.", version=f["version"]))
            return
        version, how = found
        text = t("Приєднатися до {name}?\nСервер: {server}\nЛаунчер змінить версію на {version} і запустить гру.",
                 name=f["name"], server=f["server"], version=version)
        if how == "base":
            text += "\n\n" + t("Друг грає зі збіркою {version}: моди з неї потрібно встановити самому.", version=f["version"])
        if not self.confirm(t("Друзі"), text):
            return
        self.var_version.set(version)
        self.pending_server = addr
        self._on_play()
        self.pending_server = None

    def _friends_copy(self):
        self.clipboard_clear()
        self.clipboard_append(self.friends.data["code"])
        self.friend_status = t("Код скопійовано: {code}", code=self.friends.data["code"])
        self._render_ui()

    def _friends_toggle_share(self):
        self.friends.data["share_server"] = bool(self.var_fr_share.get())
        self.friends.save()
        self._friends_wake()

    def _friends_disable(self):
        self.friends.data["enabled"] = False
        self.friends.save()
        self._friends_stop(send_offline=True)
        self.friend_data, self.friend_error, self.friend_status = {}, "", ""
        self._render_ui()

    def _friends_enable(self):
        self.friends.data["enabled"] = True
        self.friends.save()
        self._friends_start()
        self._render_ui()

    def _friends_delete(self):
        if not self.confirm(t("Друзі"), t("Видалити акаунт друзів? Список друзів на сервері буде втрачено.")):
            return
        self._friends_stop()
        self._friends_call(self.friends.delete_account, lambda _r: self._render_ui())

    # ---- фонова служба ----
    def _friends_start(self):
        if not self.friends.enabled:
            return
        if self.friend_service is None:
            self.friend_service = friends.PresenceService(
                self.friends, lambda: self.game_state.payload(bool(self.friends.data["share_server"])),
                lambda data, err: self.msgs.put(("call", lambda: self._apply_friends(data, err))))
        self.friend_service.start()

    def _friends_stop(self, send_offline: bool = False):
        if self.friend_service is not None:
            self.friend_service.stop()
            self.friend_service = None
        if send_offline:
            threading.Thread(target=self.friends.offline, daemon=True).start()

    def _friends_wake(self):
        if self.friend_service is not None:
            self.friend_service.wake()

    def _friends_reload(self):
        """Після зміни папки гри: друзі беруться з нової папки."""
        self._friends_stop()
        self.friends = friends.FriendsClient(self.game_dir)
        self.var_fr_share.set(bool(self.friends.data["share_server"]))
        self.var_fr_server.set(self.friends.server)
        self._friends_start()

    def _apply_friends(self, data, err):
        if self.closing:
            return
        if err is not None:
            msg = self._friends_error_text(err)
            changed = msg != self.friend_error
            self.friend_error = msg
        else:
            changed = self.friend_error != "" or self._friend_signature(data) != self._friend_signature(self.friend_data)
            self.friend_error = ""
            self.friend_data = data
        if changed and self.page == "friends":
            self._render_ui()

    @staticmethod
    def _friend_signature(data: dict) -> str:
        return json.dumps({k: v for k, v in (data or {}).items() if k != "now"}, sort_keys=True)
