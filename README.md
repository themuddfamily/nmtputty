# NMT PuTTY

NMT PuTTY is an independent, open-source Windows session manager that hosts
ordinary PuTTY (and KiTTY) windows as tabs in one workspace. PuTTY stays the
terminal engine, so your existing sessions, protocols, keys, Pageant setup,
and terminal settings keep working while you organise many servers in a single
window. It is inspired by [MTPuTTY](https://ttyplus.com/multi-tabbed-putty/)
and does not bundle PuTTY.

<!-- TODO: add docs/images/main-window.png screenshot -->

## Quick start

1. **Get it.** Run `NmTputty-win-Setup.exe` for a per-user install (Start-menu
   shortcut), or unzip the portable build
   (`nmtputty-<version>-portable-win-x64.zip`). The portable folder contains a
   `portable.marker`, so it keeps its settings beside the app in
   `nmtputty.json`. Installed builds store them in
   `%LOCALAPPDATA%\NMT PuTTY\workspace.json`.
2. **Point it at PuTTY.** Install
   [PuTTY](https://www.chiark.greenend.org.uk/~sgtatham/putty/latest.html)
   separately. If NMT PuTTY does not find it, set the PuTTY executable path in
   Settings (KiTTY is supported the same way).
3. **Connect.** Add a server (SSH, Telnet, Rlogin, Raw or Serial) and open it,
   or use Quick Connect for a one-off session. Already have PuTTY sessions?
   Import them from Server → Import / Export.

Requirements: Windows 10 or later and PuTTY. The portable and installer
packages are self-contained; the framework-dependent package needs the
[.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).

## Features

**Sessions and tabs**
- SSH, Telnet, Rlogin, Raw and Serial sessions in real PuTTY/KiTTY windows
- Quick connect without saving a profile
- Rename, duplicate, reorder, detach and reattach tabs
- Optional automatic reconnect and session restore on restart
- Attach already-running PuTTY/KiTTY windows as tabs

**Layouts and docking**
- Tabbed, grid, side-by-side and stacked layouts
- Drag a tab to any pane edge to split; resize with splitters
- One-click Reset Layout to even out panes

**Server tree**
- Folders, search, drag ordering and duplication
- Connect a whole folder or all checked servers at once
- Copy and paste servers and folders

**Automation and broadcast**
- Send scripts or text to the selected session, all sessions or a chosen set,
  with a visible broadcast banner and a Keys keypad in the Send bar
- `_SLEEP:ms` and `_KEY:name` directives, plus special keys (Enter, F1-F12, ...)
- Per-server startup scripts

**Credentials**
- Optional saved passwords in Windows Credential Manager, never in workspace files
- Optional automatic login, off by default

**Customisation**
- System, Light, Dark and custom colour themes
- One Settings window (Tools > Settings, `Ctrl+Shift+,`) for appearance, session
  behaviour, hotkeys, toolbar and terminal paths; a searchable command palette
  (`Ctrl+Shift+P`)
- Follows Windows High Contrast; per-folder colour tags
- Show or hide sidebar, toolbar, menu and Sessions navigator

**Import and migration**
- Import PuTTY/KiTTY registry sessions
- Migrate from MTPuTTY (`mtputty.xml`) with a merge preview
- Export and import your server tree as JSON

## Learn more

- [Architecture](docs/ARCHITECTURE.md) - how the app is put together
- [Docked layouts](docs/DOCKING.md) - split panes and layout persistence
- [Customization](docs/CUSTOMIZATION.md) - extension and configuration boundaries
- [Migrating from MTPuTTY](docs/MIGRATION.md)
- [Security](docs/SECURITY.md) - credential handling and trust model
- [MTPuTTY parity](docs/PARITY.md) - parity matrix and acceptance status
- [Acceptance](docs/ACCEPTANCE.md) - release evidence required for feature-complete status
- [Releasing](docs/RELEASING.md) - packaging and release process
- [Detailed feature inventory](docs/FEATURES.md) - verification-oriented feature list and project status
- [Building, testing and packaging](docs/BUILDING.md) - full build commands
- [Contributing](CONTRIBUTING.md)

## Building from source

Install the .NET SDK pinned in `global.json`, then:

```powershell
dotnet build nmtputty.sln -c Release
dotnet run --project src/NmTputty.App/NmTputty.App.csproj
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for the development loop and
[docs/BUILDING.md](docs/BUILDING.md) for tests, the Docker gate, and packaging
(`./scripts/package.ps1`).

## Security

NMT PuTTY never stores credentials in workspace files or on command lines.
Prefer key files, Pageant or interactive authentication where possible. See
[docs/SECURITY.md](docs/SECURITY.md) and [SECURITY.md](SECURITY.md).

## Status

This is an early working build, not a finished MTPuTTY replacement. See
[docs/FEATURES.md](docs/FEATURES.md) for detailed status and evidence.

## Licence and disclaimer

Released under the [MIT License](LICENSE). This repository is a greenfield
implementation: it contains no MTPuTTY source code, assets or binaries, is not
affiliated with MTPuTTY, and does not bundle PuTTY.
