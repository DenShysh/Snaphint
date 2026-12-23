# Snaphint for macOS

Native macOS version of [Snaphint](../README.md), a screenshot tool for QA engineers. Swift, AppKit and ScreenCaptureKit; macOS 13 or newer, Intel and Apple Silicon.

Works now: menu bar icon, ⇧⌘2 (can be changed), frozen screen with area selection (across several displays too; video stays within one) that can be resized by its corners, PNG saved to `~/Pictures/Snaphint`, and an editor with rectangles, ovals, arrows, lines, text bubbles, blur, undo, copy, save as and delete. The gallery has previews, search by name, app, window title and page address, and sorting by date. Video up to 8 s (H.264 MP4, 30 or 60 fps) with the cursor and with clicks and scrolling marked in the video (not on the screen), a countdown, and a player.

Installed from a DMG; settings are in the menu: hotkey, language, start at login, 60 fps, and page address in browser screenshots (off by default, needs the Accessibility permission).

## Build

Needs Xcode. Run in this folder:

```bash
swift test
scripts/build.sh
```

The result is `dist/Snaphint.app` and `dist/Snaphint-mac-<version>.dmg`. The version lives only in `VERSION`: a fix adds 1 to the last part, a small feature 10, a big one 100.
