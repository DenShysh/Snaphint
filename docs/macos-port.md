# Snaphint for macOS: what to build

Reference: the Windows app in `src/Snaphint` (WPF, .NET Framework 4.8). The Mac version should behave the same, rebuilt natively in Swift (SwiftUI + AppKit, ScreenCaptureKit). Numbers below are in points unless noted; drawing coordinates are always image pixels.

## Target

- macOS 13 or newer, Apple Silicon and Intel (universal build).
- Menu bar app (`LSUIElement = YES`): no Dock icon, a menu bar icon instead of the Windows tray icon.
- No Apple Developer account for now: ad-hoc signed builds for testing. Users open it once via System Settings → Privacy & Security → Open Anyway. Screen Recording permission may need re-granting after updates until the app is properly signed.

## Menu bar

Icon: the Snaphint icon (red rounded square, white corner brackets, white up-right arrow), template version for the menu bar. Click opens the menu:

- «Зробити знімок (⌃⇧Q)», shows the current hotkey
- «Галерея»
- separator
- «Гаряча клавіша…»
- «Запускати при вході» (checkmark, via `SMAppService.mainApp`)
- separator
- «Вихід»

## Hotkey

- Default: **Control+Shift+Q** (not ⌘⇧Q: on macOS that is "Log Out").
- Global, via Carbon `RegisterEventHotKey` (no Accessibility permission needed).
- «Гаряча клавіша…» opens a small window: press a new combination (needs ⌃, ⌥ or ⌘ plus a normal key), «За замовчуванням», «Зберегти», «Скасувати», Esc cancels. If the combination is taken, say so and keep the old one.
- Settings stored in `~/Library/Application Support/Snaphint/settings.json` (HotkeyModifiers, HotkeyKey).

## Capture

1. Hotkey or menu → freeze all displays (ScreenCaptureKit, full resolution in physical pixels), show a dark overlay on every display.
2. The user drags a rectangle; show the size in pixels. Esc or right-click cancels.
3. On release the crop is **saved immediately** as PNG, then opened in the editor (capture mode).

First capture triggers the macOS Screen Recording permission. If it's not granted, explain how to enable it.

## Files and gallery

- Folder: `~/Pictures/Snaphint` (the app bundle can't be written to).
- Name: `snaphint_dd-MM-yy_HH-mm.png`, then `_2`, `_3`… within the same minute.
- Sort by the time parsed from the name (also accept `snaphint_dd-MM-yy_HH-mm-ss`, `snaphint_dd.MM.yy_HH-mm-ss`, `yyyy-MM-dd_HH-mm-ss`), then by the `_N` suffix; otherwise file creation time. Newest first by default.
- Edits are written back into the same PNG (flattened) when the user copies, moves to another item, or closes the editor, only if something changed.

## Editor window

Title «Snaphint · <file name>». Opens sized so the image is 100 % if it fits in 90 % of the screen under the mouse, otherwise scaled down to fit (drawing stays in image pixels). Recompute the fit on resize. Dark background `#262626`. Appears and closes with a 0.5 s fade (ease-out in, ease-in out). Show it only once it has its final size, with no jump.

**Tool palette**: a separate white card (rounded 10, soft shadow) **outside the editor's left edge**, top = window top + 50. If there's no room on the left, put it on the right; if the window is full screen, put it inside. It follows the window, never takes focus, and fades with it. Buttons are 40×40 icons, active one highlighted (background `#FDE6E6`, icon coral `#E83E3E`):

1. Прямокутник (R)
2. Стрілка (A), default
3. Розмиття (B)
4. Текст (T), speech-bubble icon with a «T» inside
5. separator
6. Скасувати / Повернути (⌘Z / ⌘⇧Z), small, side by side

The last tool used is remembered for the session.

**Bottom bar**: white, full width, same 40×40 icon buttons with thin light-grey dividers:

- left: Копіювати (⌘C), Зберегти як… (⌘S)
- right: in gallery mode only, round «‹» «N з M» «›» (also ← →); at the far right, the red trash Видалити (Delete, confirm, move to Trash). Trash icon stroke 1.25.
- under the bar, small grey text: «W × H px · NN%» on the left, the file name on the right.

**Copy**: save first, put the image on the clipboard, **close the editor**, then show the notification «Знімок скопійовано» for **2 s** (bottom centre of that screen, 24 pt above the Dock, dark rounded card `#E6202020`, white text, red check, click-through, fades out in 200 ms). If the editor came from the gallery, close the gallery too.

A new capture while the editor is open reuses the window (no fade) and switches to capture mode.

## Marks (all red `#E83E3E`, no colour or thickness options)

- **Rectangle**: outline 3 px, square corners. Shift makes a square. Drags under 3 px are discarded.
- **Arrow**: one filled shape, from tail T to tip P. With len = |P−T|, unit u, normal n:
  - headLen = min(clamp(len·0.28, 14, 44), len·0.7); headHalfW = headLen·0.55; notch = headLen·0.30
  - shaft half-width: 0.5 at the tail, clamp(headLen·0.18, 2.5, 7) at the joint
  - B = P − u·headLen; N = B + u·notch
  - polygon: T+n·0.5, N+n·shaftHalfW, B+n·headHalfW, P, B−n·headHalfW, N−n·shaftHalfW, T−n·0.5
  - Shift snaps to 45°. Arrows shorter than 6 px are discarded.
- **Blur**: the area of the original screenshot is pixelated with block = max(12, max(w, h) / 25) px, block average colour. Always drawn under arrows, rectangles and text.
- **Text bubble**: white fill, 2 px red border, corner radius 10, padding 12×8, system font 16 (`#1F1F1F`), wraps at 320 px text width. The tail is a 14 px-wide triangle from the body edge facing the tip to the tip, merged with the body into one outline. Soft shadow (black 19 % alpha, offset 0,2).
  - Press = tail tip, release = bubble top-left. A plain click (< 6 px) puts it 40 px right and above the click (below if no room).
  - Typing in place: Return = new line; ⌘Return, Esc or a click outside = done; an empty bubble is removed.
  - Double-click a bubble (any tool) = edit text. Dragging a bubble with the Text tool moves it (the tip stays).
  - While typing, shortcuts are disabled.
- Drawing order: blur, then arrows/rectangles in creation order, then bubbles on top.
- Undo/redo uses snapshots of the whole mark list: covers add, edit text, move and delete.
- `render()` returns the image at its original pixel size with all marks; that's what is copied and saved.

## Gallery window

Title «Snaphint · Галерея». Light grey `#F4F4F4`. Opens with as many 300 pt cards as fit in 92 % of the screen width (5, else 4, else 3), exactly that wide, 85 % of the screen high, centred, with no jump and a 0.5 s fade. On resize, cards stretch to fill the row (min 260 pt), so there's no empty band.

- Top bar (white): search «Пошук за назвою» (filters by name as you type), «Знімків: N», on the right «Сортування: Дата» with an arrow toggling newest/oldest first.
- Card: white, radius 6, soft shadow, red border on hover. Thumbnail 300×168 (keeps that aspect when stretched), aligned to the top. Below it the name, centred and bold. On hover the name is replaced by three actions (icon above small text): «Скопіювати» (copy + notification + close the gallery), «Редагувати» (open in the editor, gallery mode), «Показати» (reveal in Finder).
- Click on the thumbnail = open in the editor. Right-click: «Копіювати», «Видалити». Delete removes the card under the mouse (confirm, to Trash).
- Thumbnails load in the background, only for visible cards, and are cached. The folder is watched, so new captures, edits and deletions appear by themselves.
- Empty: «Тут з'являться ваші знімки. Натисніть ⌃⇧Q» (current hotkey).

## Icon

Same design as `src/Snaphint/Assets/Snaphint.ico`: coral red rounded square, four thin white corner brackets at the edges, a white arrow pointing up-right. Provide an `AppIcon.icns` (16…1024) and a monochrome template image for the menu bar.
