# MarkText Revive user guide

[简体中文](README.zh-CN.md)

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

## Unsaved text

Drafts are written while you type. After a crash, the next start brings back all tabs with their unsaved text.

## Build from source

Needs the .NET 10 SDK, and NSIS for the installer.

```powershell
dotnet test tests/MarkText.Revive.Tests
dotnet run --project src/MarkText.Revive
pwsh packaging/windows/build.ps1 -Arch x64     # writes to artifacts/
```
