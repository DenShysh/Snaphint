# Snaphint

**English** · [Українська](#українська)

Lightweight screenshot tool for QA engineers on Windows: capture an area, mark it up with arrows, rectangles, blur and text bubbles, copy it straight into a bug report.

Formerly called BugShot. Updating from BugShot keeps your settings, screenshots and autostart.

## Features

- Lives in the system tray. Global hotkey **Ctrl+Shift+Q** (changeable from the tray menu).
- Freezes the screen and lets you select an area; works across multiple monitors and display scaling (captures in real pixels). A toolbar under the selection offers **Screenshot** (Enter), **Video** (R), select again, cancel (Esc). Drag a corner of the selection to resize it.
- **Video up to 8 s** for animations, scrolls, hovers and sequences: sharp H.264 MP4 at 30 fps (60 fps in the tray menu), with the mouse cursor, clicks and scrolling marked (a mouse with a pulsing wheel and an arrow in the scroll direction; the faster the scroll, the longer the arrow). A 3-second countdown in big digits, then a red frame and a timer with **Stop**, all kept out of the video; the hotkey stops it too. The finished video opens in the same window as a screenshot (playing in a loop, Space pauses) with Copy, Save as and Delete. Recorded with Windows' own Desktop Duplication and Media Foundation, so nothing extra is installed.
- Editor with **Rectangle** (R), **Arrow** (A), **Blur** (B) for sensitive data and **Text** (T) speech bubbles, **Numbered steps** (N): each click puts the next number, drag a circle to move it, the × on it (or Delete) removes it and renumbers the rest, and a see-through **Marker** (M) for highlighting text. Shift keeps arrows at 45° and rectangles square. Undo/redo with Ctrl+Z / Ctrl+Y.
- **Copy** (Ctrl+C) puts the image on the clipboard (PNG + bitmap) and closes the editor. **Save as…** (Ctrl+S), **Delete** (to the Recycle Bin).
- Every screenshot is saved automatically as PNG (`snaphint_dd-MM-yy_HH-mm.png`) in a `Screenshots` folder next to the app.
- **Gallery** with previews, search and sorting; click a screenshot to open it in the editor, a video to play it. Copying a video puts the file on the clipboard, so Ctrl+V attaches it in Jira, Slack or Teams.
- Start with Windows (optional).
- One small `Snaphint.exe` (~1 MB), no runtime to install: it uses .NET Framework 4.8, which is part of Windows 10 and 11.

## Install

Download `Snaphint-Setup-<version>.exe` from [Releases](../../releases) and run it. It installs for the current user into `%LOCALAPPDATA%\Programs\Snaphint`; no administrator rights are needed.

Or take the portable `Snaphint-Portable.exe` and just run it, no install. Screenshots go to a `Screenshots` folder next to the exe (or `Pictures\Snaphint` if that folder is read-only); settings are in `%APPDATA%\Snaphint`.

The installer and the portable exe aren't code-signed yet, so Windows SmartScreen may show "Windows protected your PC". Click **More info → Run anyway**.

Requirements: Windows 10 (1903 or later) or Windows 11; x64, x86 or ARM64.

To uninstall: Settings → Apps → Snaphint → Uninstall. It asks whether to delete your screenshots too (default: keep them).

## Privacy

Snaphint collects nothing and sends nothing over the network. See [PRIVACY.md](PRIVACY.md).

## Build

You need the [.NET SDK](https://dotnet.microsoft.com/download); the .NET Framework reference assemblies come from NuGet during the build.

```powershell
dotnet build src/Snaphint/Snaphint.csproj -c Release
```

The app is `src/Snaphint/bin/Release/net48/Snaphint.exe`. To build the installer, copy it to `publish\Snaphint.exe` and compile `installer\Snaphint.iss` with [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\Snaphint.iss
```

Releases are built by GitHub Actions: push a tag `v<version>` that matches `<Version>` in `src/Snaphint/Snaphint.csproj`, and the workflow builds the app and installer and publishes the release.

**Versioning:** the version lives only in `<Version>` in `Snaphint.csproj`; the installer reads it from the exe. Format `1.7.NNN`: every build with changes adds 1 to the last part (`1.7.000`, `1.7.001`…).

## License

[MIT](LICENSE)

---

## Українська

Легкий застосунок для QA-інженерів на Windows: виділити область екрана, позначити її стрілками, рамками, розмиттям і текстовими «хмарками» та одразу вставити в баг-репорт.

Раніше називався BugShot. Після оновлення з BugShot налаштування, знімки й автозапуск зберігаються.

### Можливості

- Живе в треї. Гаряча клавіша **Ctrl+Shift+Q** (змінюється в меню трею).
- Екран «заморожується», область виділяється мишкою; кілька моніторів і масштабування екрана підтримуються (знімок у реальних пікселях).
  Під виділенням з'являється панель: **Знімок** (Enter), **Відео** (R), виділити заново, скасувати (Esc). Розмір виділення можна змінити, потягнувши за кут.
- **Відео до 8 с** для анімацій, скролів, ховерів і послідовностей дій: чітке H.264 MP4, 30 кадрів/с (60 вмикається в меню трею), курсор, кліки й прокрутку видно (миша з коліщатком, що пульсує, і стрілка в напрямку прокрутки; що швидша прокрутка, то довша стрілка). Спочатку відлік 3 с великими цифрами, далі червона рамка й таймер із кнопкою **Стоп**, і нічого з цього у відео не потрапляє; зупинити можна й гарячою клавішею. Готове відео відкривається в такому ж вікні, як знімок (грає по колу, пробіл ставить на паузу), з кнопками Копіювати, Зберегти як і Видалити. Запис іде вбудованими засобами Windows (Desktop Duplication і Media Foundation), нічого додатково не встановлюється.
- Редактор: **Прямокутник** (R), **Стрілка** (A), **Розмиття** (B) для чутливих даних, **Текст** (T) у «хмарці», **Нумеровані кроки** (N): кожен клік ставить наступний номер, кружечок можна перетягнути, × на ньому (або Delete) видаляє його, а решта перенумеровується, і напівпрозорий **Маркер** (M) для виділення тексту. Shift тримає стрілку під кутом 45°, а прямокутник робить квадратом. Скасувати / повернути: Ctrl+Z / Ctrl+Y.
- **Копіювати** (Ctrl+C) кладе зображення в буфер обміну (PNG + звичайне зображення) і закриває редактор. **Зберегти як…** (Ctrl+S), **Видалити** (у Кошик).
- Кожен знімок автоматично зберігається як PNG (`snaphint_dd-MM-yy_HH-mm.png`) у папку `Screenshots` поруч із програмою.
- **Галерея** з прев'ю, пошуком і сортуванням; клік по знімку відкриває редактор, по відео вмикає програвач. «Скопіювати» для відео кладе файл у буфер, і Ctrl+V прикріплює його в Jira, Slack чи Teams.
- Запуск разом із Windows (за бажанням).
- Один невеликий `Snaphint.exe` (~1 МБ) без встановлення додаткових компонентів: використовує .NET Framework 4.8, який входить до Windows 10 і 11.

### Встановлення

Завантажте `Snaphint-Setup-<версія>.exe` з [Releases](../../releases) і запустіть. Програма ставиться для поточного користувача в `%LOCALAPPDATA%\Programs\Snaphint`, права адміністратора не потрібні.

Або візьміть портативну `Snaphint-Portable.exe` і просто запустіть, без встановлення. Знімки зберігаються в папці `Screenshots` поруч з exe (або в `Зображення\Snaphint`, якщо туди не можна писати); налаштування в `%APPDATA%\Snaphint`.

Інсталятор і портативна версія поки не підписані, тому Windows SmartScreen може показати «Windows захистив ваш ПК». Натисніть **Докладніше → Усе одно запустити**.

Вимоги: Windows 10 (1903 або новіша) чи Windows 11; x64, x86 або ARM64.

Видалення: Параметри → Програми → Snaphint → Видалити. Деінсталятор спитає, чи видаляти також знімки (за замовчуванням вони лишаються).

### Конфіденційність

Snaphint нічого не збирає і нічого не надсилає в мережу. Див. [PRIVACY.md](PRIVACY.md).

### Збірка

Потрібен [.NET SDK](https://dotnet.microsoft.com/download); довідкові збірки .NET Framework підтягуються з NuGet під час збірки.

```powershell
dotnet build src/Snaphint/Snaphint.csproj -c Release
```

Готова програма: `src/Snaphint/bin/Release/net48/Snaphint.exe`. Для інсталятора скопіюйте її в `publish\Snaphint.exe` і скомпілюйте `installer\Snaphint.iss` в [Inno Setup 6](https://jrsoftware.org/isinfo.php).

Релізи збирає GitHub Actions: достатньо запушити тег `v<версія>`, що збігається з `<Version>` у `src/Snaphint/Snaphint.csproj`.

**Версія** задається лише в `<Version>` у `Snaphint.csproj`, інсталятор бере її з exe. Формат `1.7.NNN`: кожна збірка зі змінами додає 1 до останньої частини (`1.7.000`, `1.7.001`…).

### Ліцензія

[MIT](LICENSE)
