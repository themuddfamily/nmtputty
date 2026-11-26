# Building, testing, and packaging

Moved from the README. See also [CONTRIBUTING.md](../CONTRIBUTING.md) and
[RELEASING.md](RELEASING.md).

## Requirements

- Windows 10 or later
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
  for the framework-dependent package; the portable and installer packages are
  self-contained
- [PuTTY](https://www.chiark.greenend.org.uk/~sgtatham/putty/latest.html)
  installed separately

For development, install .NET SDK 9.0.316. `global.json` disables SDK roll
forward, and every project restores through its committed `packages.lock.json`
in locked mode while continuing to target `net8.0-windows`.

## Build and run

```powershell
dotnet build nmtputty.sln -c Release
dotnet run --project src/NmTputty.App/NmTputty.App.csproj
```

Portable mode stores `nmtputty.json` beside the application:

```powershell
dotnet run --project src/NmTputty.App/NmTputty.App.csproj -- --portable
```

Published portable builds include `portable.marker`, so they select local
storage automatically without arguments. Both binary variants include
`LICENSE.txt`.

Without `--portable` (or the MTPuTTY-compatible `/P` switch), configuration is
stored in:

```text
%LOCALAPPDATA%\NMT PuTTY\workspace.json
```

Run the dependency-free core checks with:

```powershell
dotnet run --project tests/NmTputty.Core.Tests/NmTputty.Core.Tests.csproj -c Release
```

The headless Docker gate can run without launching any Windows UI:

```text
docker build --tag nmtputty-gate:local .
docker run --rm nmtputty-gate:local
```

The image pins its .NET 8 SDK base and cross-compiles the complete Windows
solution, verifies formatting and forbidden-API/async safety scans, executes
all Core scenario groups and checks, then cross-publishes and validates the
three-file self-contained `win-x64` payload. Its default command reruns the Core
suite. Linux containers cannot execute the Windows adapter suite or validate
WPF, HWND hosting, PuTTY process ownership, focus, DPI, or visual behavior.

Run the Windows adapter checks (these create only a message-only HWND and a
temporary isolated current-user registry fixture, with no visible window or
input injection) with:

```powershell
dotnet run --project tests/NmTputty.App.Tests/NmTputty.App.Tests.csproj -c Release
```

The remaining literal pointer, physical-hotkey, and mixed-DPI checks use the
passive [physical-input acceptance recorder](MANUAL_ACCEPTANCE.md). Its
`--self-test` mode is headless; the attended mode never launches until the
operator explicitly types `START`.

Create a self-contained portable ZIP, a smaller framework-dependent folder,
and a per-user Windows Setup package:

```powershell
./scripts/package.ps1
```

The replaceable application-icon master is
`src/NmTputty.App/Assets/nmtputty-icon.png`. After replacing that square,
transparent PNG, regenerate its nine Windows icon sizes with:

```powershell
./scripts/build-icon.ps1
```

The application project embeds the resulting `nmtputty.ico`. The package
script supplies the same icon to Setup and rejects a candidate unless the
32-pixel icon extracted from every application publish and Setup matches that
source ICO.

Package output is written to `dist/`. The ready-to-run installer always has the
stable path `dist/NmTputty-win-Setup.exe`, so a successful build replaces the
previous distribution instead of accumulating version directories. Publishing
is staged in the system temporary directory, and the existing `dist/` remains
untouched unless the portable, framework-dependent, and pinned Velopack
installer variants all validate. `dist/SHA256SUMS.txt` covers every Setup,
update-index, package, ZIP, and application payload. The release-input identity
also includes the pinned SDK declaration and the application/Core dependency
locks, and packaging verifies the resolved SDK before publishing.

Installer candidates are unsigned by default. A release build can supply the
code-signing arguments without editing the script:

```powershell
$env:NMT_VELOPACK_SIGN_PARAMS = '<signtool arguments>'
./scripts/package.ps1
```

The installer creates a Start-menu shortcut and uses per-user installed
storage; it does not bundle PuTTY or copy the portable marker.

## PuTTY cursor focus in tabs

Stock PuTTY 0.85 checks whether its own window is in the foreground. In a tab,
NmTputty owns the foreground window and PuTTY can receive keystrokes while
showing a hollow cursor. The [embedded focus patch](../scripts/patches/putty-0.85-embedded-focus.patch)
makes PuTTY check which window receives keyboard input when embedded.

To build the patched backend, download and verify the
[PuTTY 0.85 source archive](https://the.earth.li/~sgtatham/putty/0.85/putty-0.85.tar.gz)
against the [upstream checksums](https://the.earth.li/~sgtatham/putty/0.85/sha256sums).
From the extracted PuTTY source directory, run the following with Visual Studio
2022 C++ Build Tools and CMake available.

```powershell
git apply C:/path/to/nmtputty/scripts/patches/putty-0.85-embedded-focus.patch
cmake -S . -B build -G 'Visual Studio 17 2022' -A x64
cmake --build build --config Release --target putty
```

Keep PuTTY's `LICENCE` with the executable if you copy it. In NmTputty, set
**Settings → PuTTY executable** to the patched `build/Release/putty.exe`
and reconnect the session to launch it.


## Repository layout

```text
src/NmTputty.Core/       Profiles, persistence, command and script parsing
src/NmTputty.App/        WPF UI and ITerminalHost-based Win32 PuTTY adapter
tests/                   Core checks, fixtures, isolated and manual acceptance
docs/                    Product scope, architecture, and decisions
```

