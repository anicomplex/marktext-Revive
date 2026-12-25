# MarkText Revive user guide

[简体中文](README.zh-CN.md)

MarkText Revive is a native Markdown editor for Windows, written in C# and WPF, without Electron or a browser engine.

For Windows 11 x64, with packages for ARM64 as well. No separate .NET installation is needed.

## Install

**Installer** `MarkText-Revive-Setup-x64.exe`: installs without administrator rights, adds a Start menu shortcut and registers as a program for `.md`, `.markdown` and similar files. Run a newer installer to update. Neither updating nor uninstalling removes your settings.

**Portable** `MarkText-Revive-Portable-x64.zip`: unpack it and run `MarkTextRevive.exe`. Settings stay in the folder `marktext-user-data` next to the program.

Neither file is signed yet, so Windows SmartScreen may warn about an unknown publisher.

Builds are on GitHub under **Actions → MarkText Revive (Windows) → latest successful run → Artifacts**.

## Coming from MarkText

The first start takes over the settings, key bindings, image folder and image uploader of the Electron version without changing its files. Both can be installed side by side. Default shortcuts, menus and Markdown options are the same.

## What is different

- **Offline by default.** Remote images appear as placeholders that load on a click, or automatically once enabled under Preferences → Image. PlantUML diagrams also need a click, which sends their source to the configured server.
- Saving changes only what you edited.
- Export to Word, EPUB and other formats needs [Pandoc](https://pandoc.org).
- Features that are still missing are listed in the [parity table](../FEATURE_PARITY.md) (Chinese).

## Shortcuts

| Action | Keys |
| --- | --- |
| Command palette | `Ctrl+Shift+P` |
| Quick open | `Ctrl+P` |
| Source code mode | `Ctrl+E` |
| Focus / typewriter mode | `Ctrl+Shift+J` / `Ctrl+Shift+G` |
| Sidebar / outline / tab bar | `Ctrl+J` / `Ctrl+K` / `Ctrl+Shift+B` |
| Find / replace / find in folder | `Ctrl+F` / `Ctrl+R` / `Ctrl+Shift+F` |
| Paste as plain text | `Ctrl+Shift+V` |
| Table / code block / formula | `Ctrl+Shift+T` / `Ctrl+Shift+K` / `Ctrl+Alt+N` |
| Fold the current heading | `Ctrl+Shift+[` |

Type `/` in an empty line for the insert menu. All shortcuts can be changed under Preferences → Key bindings.

The pin at the right of the title bar keeps the window on top. Under Preferences → Appearance the title bar can show the full path, only the name of the file, or the path when there is room for it.

## Themes made for Typora

Choose **Theme → Typora Themes → Import Typora Theme…** and pick the `.css` file of the theme. A folder that belongs to it is copied as well. The theme is then in the Theme menu and under Preferences → Appearance. Fonts, sizes and widths that you have changed yourself go first. Margins between paragraphs, decorations and background pictures of a theme are not used.

## Version history

Each save keeps the old version of a document, on this computer only. **File → Version History** compares, shows and restores them. Restoring is an edit like any other: `Ctrl+Z` undoes it, and the file does not change until you save. Versions are thinned out with time, and dropped after 90 days or beyond 500 MB. Preferences → Files & saving changes these limits, turns the history off or deletes it.

## Contents and references

- `[TOC]` on a line of its own shows the table of contents. A click follows it.
- `\label{name}` in a formula gives it a name, and `$\eqref{name}$` in the text refers to its number.

## Export

**File → Export** writes HTML, PDF and long images. **Save as Preset…** keeps the settings, and the preset is then in the Export menu for one click. A preset replaces only files that it has written itself, and asks before it replaces any other.

## Unsaved text

Drafts are written while you type. After a crash, the next start brings back all tabs with their unsaved text.

## Build from source

Needs the .NET 10 SDK, and NSIS for the installer.

```powershell
dotnet test tests/MarkText.Revive.Tests
dotnet run --project src/MarkText.Revive
pwsh packaging/windows/build.ps1 -Arch x64     # writes to artifacts/
```
