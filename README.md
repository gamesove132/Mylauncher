# MyLauncher 2.0

Лаунчер Minecraft Java та Bedrock Edition для Windows.

## Як отримати EXE та Setup

### Спосіб 1: на своєму комп'ютері
1. Встановіть [Python 3.12](https://www.python.org/downloads/) та [Inno Setup 6](https://jrsoftware.org/isdl.php).
2. Розпакуйте архів і двічі клацніть `build.bat`.
3. Результат: `dist\MyLauncher\MyLauncher.exe` та `release\MyLauncher Setup.exe`.

`MyLauncher.exe` працює разом із папкою `_internal` поруч із ним. Друзям давайте `MyLauncher Setup.exe`.
Python їм не потрібен.

### Спосіб 2: без встановлення програм (GitHub Actions)
Завантажте вміст папки в репозиторій GitHub (разом із `.github`). Вкладка Actions, потім "Build MyLauncher".
Готові файли будуть в артефакті `MyLauncher-Windows`.

## Запуск із коду
    pip install -r requirements.txt
    python launcher.py

## Вхід через Microsoft
Потрібен власний застосунок:
1. У [Azure Portal](https://portal.azure.com) створіть App registration (особисті акаунти Microsoft).
2. Додайте платформу "Mobile and desktop applications" з Redirect URI `http://localhost:28562/callback`.
3. Подайте Client ID на схвалення для Minecraft API (https://aka.ms/mce-reviewappid). Без схвалення вхід не спрацює.
4. Вставте Client ID на вкладці "Акаунти". Секрет (client secret) не потрібен.

## Ely.by
Вхід за документацією https://docs.ely.by/en/minecraft-auth.html. Для гри завантажується
[authlib-injector](https://github.com/yushijinhun/authlib-injector) з перевіркою SHA-256.
Завантаження скіна на Ely.by робиться на їхньому сайті.

## Обмеження
- Bedrock: тільки Release/Preview, встановлені через Microsoft Store або Xbox App. Старих версій нема.
- Локальний скін бачите лише ви.
- Вікна вибору файлів - стандартні вікна Windows.
- Збірка не підписана цифровим сертифікатом, тому Windows SmartScreen може показати попередження.

## Дані
Усе зберігається в `%APPDATA%\.mylauncher` і переживає оновлення та видалення.
Токени шифруються Windows DPAPI; паролі не зберігаються. Резервні копії не містять акаунтів.

## Структура
    launcher.py             вікно, теми, запуск Java
    mylauncher/java_ext.py  версії, RAM, копії
    mylauncher/bedrock.py   Bedrock
    mylauncher/accounts.py  Microsoft, Ely.by
    mylauncher/ui_pages.py  сторінки: скіни, акаунти, сервери, Bedrock
    mylauncher/widgets.py   списки та діалоги
    mylauncher/skins.py     3D-перегляд
    mylauncher/servers.py   сервери
    locales/                uk, en, ru, it
    installer/              Inno Setup

## Що перевірити вручну у Windows
- [ ] Вигляд трьох тем, відкриття та пошук у списках
- [ ] Запуск ванільної версії, Forge, Fabric, NeoForge, Quilt
- [ ] Виявлення та запуск Bedrock, імпорт .mcpack
- [ ] Вхід Microsoft та Ely.by, скін у грі
- [ ] Підключення до сервера
- [ ] Setup: ярлики, запуск після встановлення, оновлення, видалення
