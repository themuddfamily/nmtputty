# Releasing

Every stable candidate must satisfy the evidence contract in
[ACCEPTANCE.md](ACCEPTANCE.md). A successful build alone is not release
sign-off.

For releases that change terminal layout behavior, complete the isolated-desktop
docking checklist in [DOCKING.md](DOCKING.md) before publishing. At minimum,
exercise all four dock edges, nested splitter persistence, duplicate-profile
tabs, leaf closure at multiple depths, and cancellation recovery. Interactive
checks must not be run on a desktop that is currently in use.

## Preflight

Install the exact SDK named by `global.json` (currently 9.0.316). SDK roll
forward is disabled, NuGet restore is locked to each committed
`packages.lock.json`, and CI installs that same exact SDK.

The reproducible headless subset runs in the pinned .NET SDK container:

```text
docker build --tag nmtputty-gate:local .
docker run --rm nmtputty-gate:local
```

The image cross-builds the complete solution with warnings as errors, verifies
formatting and source-safety rules, runs every Core scenario group/check, and
cross-publishes the exact three-file self-contained Windows payload. It does not
execute Windows adapter or GUI/native-host behavior.

Complete the Windows-only remainder on a dedicated Windows environment:

```powershell
dotnet build nmtputty.sln -c Release
dotnet run --project tests/NmTputty.Core.Tests/NmTputty.Core.Tests.csproj -c Release --no-build
dotnet run --project tests/NmTputty.App.Tests/NmTputty.App.Tests.csproj -c Release --no-build
```

The App adapter checks create only invisible message-only HWNDs and unique,
temporary current-user registry/credential fixtures that are deleted in
`finally`. They never launch NMT PuTTY or PuTTY and never change focus.
Cross-process terminal focus is tested only by the packaged separate-desktop
harness.

The source safety scans must find no input-injection APIs or directly discarded
async operations:

```powershell
rg "SendInput|SendKeys|SetForegroundWindow|keybd_event|mouse_event|AppActivate|SwitchDesktop" src tests
Get-ChildItem src -Recurse -Filter *.cs |
  Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
  Select-String -Pattern '^\s*_\s*=(?!\s*await\b)\s*.*Async\s*\('
```

No matches is the expected result.

The Docker gate and CI both run `dotnet format --verify-no-changes` after the
Release build. The Docker gate validates the cross-published portable inventory;
CI additionally runs the Windows adapter executable and the complete Windows
packaging script. Its portable inventory check is recursive, so an unexpected
nested payload is a failure rather than being hidden beneath an allowed
top-level directory.

## Build packages

Set the semantic version once in `NmTputty.App.csproj`, then build the
candidate from that single source:

```powershell
./scripts/package.ps1
```

The script creates:

```text
dist/NmTputty-win-Setup.exe
dist/NmTputty-<version>-full.nupkg
dist/nmtputty-portable-win-x64/
dist/nmtputty-<version>-portable-win-x64.zip
dist/nmtputty-framework-dependent/
dist/assets.win.json
dist/RELEASES
dist/releases.win.json
dist/SHA256SUMS.txt
dist/BUILD-INPUTS.sha256
```

If the application icon changed, rebuild the Windows ICO before packaging:

```powershell
./scripts/build-icon.ps1
```

The portable folder must contain only `nmtputty.exe`, `portable.marker`, and
`LICENSE.txt`.
The framework-dependent folder requires the .NET 8 Desktop Runtime. PuTTY is a
separate dependency in both packages. `package.ps1` publishes into a unique
temporary staging directory, validates every required file and the complete
recursive portable inventory, writes SHA-256/length evidence for every
distributed payload, and only then replaces `dist/`. A failed publish removes
its staging directory and preserves the previous distribution. The installer
therefore always has the stable name `dist/NmTputty-win-Setup.exe`. The same
gate compares the icon embedded in every application publish and Setup with the
source ICO, preventing a generic or stale icon from entering one distribution
variant. `BUILD-INPUTS.sha256` permits an identical rebuild but rejects changed
release inputs under a version already present in `dist/`; increment the
project version before packaging changed binaries. Its inputs include
`global.json`, locked application/Core dependencies, the package tool manifest,
source, and build properties; the script also rejects a resolved SDK different
from the pinned version. CI invokes this same
packaging script, independently
recomputes every length and SHA-256 entry, requires exact manifest coverage, and
uploads the complete candidate directory. CI also fails if application or test
C# source references a global input/focus-injection API, and rejects production
async work that is discarded instead of awaited or routed through
`BackgroundTaskObserver`.

## Release evidence

Before publishing:

1. Verify product and file versions on both executables.
2. Inspect ZIP entries and ensure `portable.marker` is present.
3. Run the Windows integration suite on an isolated desktop.
4. Exercise SSH, Telnet, Raw, and Serial profiles against disposable targets.
5. Verify attach, resize, tile, reconnect, detach, restore, and process cleanup.
6. Confirm no user credentials, workspace files, or PuTTY binaries are present.
7. For a backend that advertises `NativeSettings`, open the direct action,
   apply a disposable font/colour change, reopen it, and verify a disposable
   saved session through a fresh application/backend restart. Remove the
   temporary backend settings in `finally`.

Do not perform GUI/input integration testing on a developer's active desktop.
