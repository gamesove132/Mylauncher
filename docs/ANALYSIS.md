# Аналіз MyLauncher 2.3 і відповідність модулів

## Залежності Python

| Було | Де використовувалось | Стало в C# |
|---|---|---|
| minecraft-launcher-lib | встановлення версій, команда запуску, Forge/Fabric/Quilt, Java, вхід Microsoft | власний код: `VersionManager`, `Launcher/Command.cs`, `JavaManager`, `Authentication/MicrosoftAuth.cs` |
| requests | HTTP | `HttpClient` (`DownloadManager/Http.cs`) |
| Pillow | фони, панелі, іконки, 3D-скін | WPF (`Themes/Scenes.cs`, `UI/SkinView.cs`, `UI/Effects.cs`) |
| tkinter | інтерфейс | WPF + MVVM (`MyLauncher.App`, `MyLauncher.Presentation`) |
| json (stdlib) | усі файли даних | `Core/Json.cs` |
| ctypes (DPAPI, DWM) | токени, темна рамка | P/Invoke (`Authentication/Dpapi.cs`, `UI/DialogWindow.cs`) |
| PyInstaller | EXE | `dotnet publish` |

Сторонніх пакунків NuGet проєкт не використовує.

## Модулі

| Python | C# |
|---|---|
| launcher.py: налаштування | Core `Settings/Config.cs` |
| launcher.py: версії, перевірка «важких» версій | `VersionManager/VersionCatalog.cs` |
| launcher.py: build_command, JVM-профілі | `Launcher/Command.cs` |
| launcher.py: встановлення | `VersionManager/GameInstaller.cs`, `LoaderInstaller.cs`, `Libraries.cs`, `DownloadManager/Downloader.cs` |
| launcher.py: скін-пак | `Launcher/Skins.cs` |
| launcher.py: оптимізація, копії налаштувань; java_ext.py | `Settings/Optimizer.cs` |
| launcher.py: палітри та фони | App `Themes/Palette.cs`, `Themes/Scenes.cs` |
| launcher.py: головне вікно | App `MainWindow`, `UI/Shell.xaml`; Presentation `Main.cs`, `Home.cs` |
| ui_pages.py | Presentation `Content.cs`, `Accounts.cs`, `System.cs`; App `UI/Pages.xaml` |
| widgets.py | App `Themes/Styles.xaml`, `UI/VersionPicker.xaml`, `UI/DialogWindow.cs` |
| accounts.py | `Authentication/*` |
| friends.py | `Friends/Friends.cs` |
| storage.py | `Settings/Storage.cs` |
| servers.py | `Launcher/Servers.cs`, `ServerList.cs` |
| bedrock.py | `Launcher/Bedrock.cs` |
| panorama.py, tlauncher.py | `Launcher/Extras.cs` |
| skins.py | `Launcher/Skins.cs` (SkinModel) |
| i18n.py, locales | `Core/I18n.cs`, `App/Locales` |
| installer/MyLauncher.iss | `installer/MyLauncher.iss` (Legacy і Modern) |
| server/ (сервер друзів) | перенесено без змін: клієнт C# працює з ним |
| tests/ | `tests/MyLauncher.Tests` |

## Функції

| Функція | Сторінка |
|---|---|
| Вибір версії з пошуком і категоріями, снапшоти | Головна |
| Нікнейм, ОЗП, Java, JVM-профіль, пріоритет, закриття | Головна |
| Запуск, прогрес, журнал, перевірка файлів | Головна |
| Forge, Fabric, NeoForge, Quilt, список модів | Моди |
| Ресурспаки | Ресурспаки |
| 3D-перегляд, Classic/Slim, Ely.by, завантаження скіна в Microsoft | Скіни |
| Додавання, перевірка, підключення, servers.dat | Сервери |
| Офлайн, Microsoft, Ely.by, імпорт TLauncher, вихід | Акаунти |
| Код друга, статуси, запити, приєднання | Друзі |
| Оптимізація з відкатом, тема, мова, фон, копії, пам'ять | Налаштування |
| Перенесення файлів з перевіркою, розміри папок | Сховище |
| Запуск Bedrock, пакунки, папки даних | Bedrock |
| 6 тем (Зима, Рідке скло, Класичний, Аеро, Осінь, Майнкрафт), сніг/листя, переходи | усюди |

## Відмінності від 2.3

- Додано: поле додаткових параметрів JVM, повна перевірка SHA-1, перевірка оновлень лаунчера, скасування встановлення, перевірка сумісності вручну вказаної Java.
- Фони намальовані заново на WPF: композиція та кольори ті самі, розташування блоків і дерев інше.
- Не перенесено: показ реальної адреси папки Bedrock, якщо вона є з'єднанням (junction), і забарвлення заголовка вікна в колір теми на Windows 11 (рамка лише темна).
