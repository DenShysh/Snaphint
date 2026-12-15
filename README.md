# BugShot

**English** · [Українська](#українська)

Lightweight screenshot tool for QA engineers on Windows: capture an area, mark it up with arrows, rectangles, blur and text bubbles, copy it straight into a bug report.

## Features

- Lives in the system tray. Global hotkey **Ctrl+Shift+Q** (changeable from the tray menu).
- Freezes the screen and lets you select an area; works across multiple monitors and display scaling (captures in real pixels). A toolbar under the selection offers **Screenshot** (Enter), **Video** (R), select again, cancel (Esc).
- **Video up to 8 s** for animations, scrolls, hovers and sequences: sharp H.264 MP4 at 30 fps (60 fps in the tray menu), with the mouse cursor and clicks marked. A 3-second countdown in big digits, then a red frame and a timer with **Stop**, all kept out of the video; the hotkey stops it too. The finished video opens in the same window as a screenshot (playing in a loop, Space pauses) with Copy, Save as and Delete. Recorded with Windows' own Desktop Duplication and Media Foundation, so nothing extra is installed.
- Editor with **Rectangle** (R), **Arrow** (A), **Blur** (B) for sensitive data and **Text** (T) speech bubbles. Shift keeps arrows at 45° and rectangles square. Undo/redo with Ctrl+Z / Ctrl+Y.
- **Copy** (Ctrl+C) puts the image on the clipboard (PNG + bitmap) and closes the editor. **Save as…** (Ctrl+S), **Delete** (to the Recycle Bin).
- Every screenshot is saved automatically as PNG (`bugshot_dd-MM-yy_HH-mm.png`) in a `Screenshots` folder next to the app.
- **Gallery** with previews, search and sorting; click a screenshot to open it in the editor, a video to play it. Copying a video puts the file on the clipboard, so Ctrl+V attaches it in Jira, Slack or Teams.
- Start with Windows (optional).
- One small `BugShot.exe` (~1 MB), no runtime to install: it uses .NET Framework 4.8, which is part of Windows 10 and 11.

## Install

Download `BugShot-Setup-<version>.exe` from [Releases](../../releases) and run it. It installs for the current user into `%LOCALAPPDATA%\Programs\BugShot`; no administrator rights are needed.

The installer isn't code-signed yet, so Windows SmartScreen may show "Windows protected your PC". Click **More info → Run anyway**.

Requirements: Windows 10 (1903 or later) or Windows 11; x64, x86 or ARM64.

To uninstall: Settings → Apps → BugShot → Uninstall. It asks whether to delete your screenshots too (default: keep them).

## Privacy

BugShot collects nothing and sends nothing over the network. See [PRIVACY.md](PRIVACY.md).

## Build

You need the [.NET SDK](https://dotnet.microsoft.com/download); the .NET Framework reference assemblies come from NuGet during the build.

```powershell
dotnet build src/BugShot/BugShot.csproj -c Release
```

The app is `src/BugShot/bin/Release/net48/BugShot.exe`. To build the installer, copy it to `publish\BugShot.exe` and compile `installer\BugShot.iss` with [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\BugShot.iss
```

Releases are built by GitHub Actions: push a tag `v<version>` that matches `<Version>` in `src/BugShot/BugShot.csproj`, and the workflow builds the app and installer and publishes the release.

**Versioning:** the version lives only in `<Version>` in `BugShot.csproj`; the installer reads it from the exe. Bump it for every build with changes: fixes `1.0.x`, new features `1.x.0`.

## License

[MIT](LICENSE)

---

## Українська

Легкий застосунок для QA-інженерів на Windows: виділити область екрана, позначити її стрілками, рамками, розмиттям і текстовими «хмарками» та одразу вставити в баг-репорт.

### Можливості

- Живе в треї. Гаряча клавіша **Ctrl+Shift+Q** (змінюється в меню трею).
- Екран «заморожується», область виділяється мишкою; кілька моніторів і масштабування екрана підтримуються (знімок у реальних пікселях).
  Під виділенням з'являється панель: **Знімок** (Enter), **Відео** (R), виділити заново, скасувати (Esc).
- **Відео до 8 с** для анімацій, скролів, ховерів і послідовностей дій: чітке H.264 MP4, 30 кадрів/с (60 вмикається в меню трею), курсор і кліки видно. Спочатку відлік 3 с великими цифрами, далі червона рамка й таймер із кнопкою **Стоп**, і нічого з цього у відео не потрапляє; зупинити можна й гарячою клавішею. Готове відео відкривається в такому ж вікні, як знімок (грає по колу, пробіл ставить на паузу), з кнопками Копіювати, Зберегти як і Видалити. Запис іде вбудованими засобами Windows (Desktop Duplication і Media Foundation), нічого додатково не встановлюється.
- Редактор: **Прямокутник** (R), **Стрілка** (A), **Розмиття** (B) для чутливих даних, **Текст** (T) у «хмарці». Shift тримає стрілку під кутом 45°, а прямокутник робить квадратом. Скасувати / повернути: Ctrl+Z / Ctrl+Y.
- **Копіювати** (Ctrl+C) кладе зображення в буфер обміну (PNG + звичайне зображення) і закриває редактор. **Зберегти як…** (Ctrl+S), **Видалити** (у Кошик).
- Кожен знімок автоматично зберігається як PNG (`bugshot_dd-MM-yy_HH-mm.png`) у папку `Screenshots` поруч із програмою.
- **Галерея** з прев'ю, пошуком і сортуванням; клік по знімку відкриває редактор, по відео вмикає програвач. «Скопіювати» для відео кладе файл у буфер, і Ctrl+V прикріплює його в Jira, Slack чи Teams.
- Запуск разом із Windows (за бажанням).
- Один невеликий `BugShot.exe` (~1 МБ) без встановлення додаткових компонентів: використовує .NET Framework 4.8, який входить до Windows 10 і 11.

### Встановлення

Завантажте `BugShot-Setup-<версія>.exe` з [Releases](../../releases) і запустіть. Програма ставиться для поточного користувача в `%LOCALAPPDATA%\Programs\BugShot`, права адміністратора не потрібні.

Інсталятор поки не підписаний, тому Windows SmartScreen може показати «Windows захистив ваш ПК». Натисніть **Докладніше → Усе одно запустити**.

Вимоги: Windows 10 (1903 або новіша) чи Windows 11; x64, x86 або ARM64.

Видалення: Параметри → Програми → BugShot → Видалити. Деінсталятор спитає, чи видаляти також знімки (за замовчуванням вони лишаються).

### Конфіденційність

BugShot нічого не збирає і нічого не надсилає в мережу. Див. [PRIVACY.md](PRIVACY.md).

### Збірка

Потрібен [.NET SDK](https://dotnet.microsoft.com/download); довідкові збірки .NET Framework підтягуються з NuGet під час збірки.

```powershell
dotnet build src/BugShot/BugShot.csproj -c Release
```

Готова програма: `src/BugShot/bin/Release/net48/BugShot.exe`. Для інсталятора скопіюйте її в `publish\BugShot.exe` і скомпілюйте `installer\BugShot.iss` в [Inno Setup 6](https://jrsoftware.org/isinfo.php).

Релізи збирає GitHub Actions: достатньо запушити тег `v<версія>`, що збігається з `<Version>` у `src/BugShot/BugShot.csproj`.

**Версія** задається лише в `<Version>` у `BugShot.csproj`, інсталятор бере її з exe. Піднімайте її в кожній збірці зі змінами: виправлення — `1.0.x`, нові можливості — `1.x.0`.

### Ліцензія

[MIT](LICENSE)
