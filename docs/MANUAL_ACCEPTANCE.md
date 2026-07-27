# Physical-input acceptance recorder

`NmTputty.ManualAcceptance` stages a disposable copy of one exact portable
package, starts the loopback fixture, opens three owned PuTTY terminals, and
passively records the state produced by literal pointer and keyboard actions.
It is intended for the short attended desktop session that cannot be replaced
by UI Automation.

The recorder:

- never calls `SendInput`, `SendKeys`, `SetForegroundWindow`, cursor APIs, raw
  input, keyboard hooks, or mouse hooks;
- never moves the pointer, types, activates a window, or switches desktops;
- validates the exact package inventory, length, and caller-supplied SHA-256
  before launch;
- uses a disposable portable workspace and loopback-only Raw connections;
- tracks and cleans only the application and fixture processes it created;
- records before/after workspace hashes, stable IDs, dock trees, ratios,
  prompt appearance, hosted HWNDs, focus, monitor identity, DPI, and cleanup;
- describes each required physical action in the console and advances only
  when the expected application state is observed.

State transitions plus an attended operator witness form the evidence. The
recorder deliberately does not install a global input hook, so it cannot and
does not claim to cryptographically identify the physical device that produced
an action.

## Covered sequence

The staged run observes:

1. dragging `Manual Alpha` from the `Source` folder to `Target`;
2. dragging the `Manual Gamma` tab into first position;
3. dragging `Manual Beta` to the left, right, top, and bottom edges of the
   `Manual Gamma` pane, including the visible preview/drop;
4. physically resizing the resulting splitter;
5. middle-click close with **No**, retaining the session;
6. middle-click close with **Yes**, removing only the selected session;
7. a literal `Ctrl+F11` chord moving focus from the tree to the selected
   terminal;
8. moving, maximizing, and restoring the custom-frame window on another
   monitor while recording both DPIs.

The mixed-DPI step is marked unproven when both observed displays report the
same DPI. Other successful physical steps remain independently recorded.

## Build without launching a GUI

```powershell
dotnet publish tests/NmTputty.ManualAcceptance/NmTputty.ManualAcceptance.csproj `
  -c Release -o artifacts/build/manual-acceptance/recorder
dotnet publish tests/NmTputty.NativeAcceptanceFixture/NmTputty.NativeAcceptanceFixture.csproj `
  -c Release -o artifacts/build/manual-acceptance/fixture
```

The verifier-only smoke check creates no window or process fixture:

```powershell
dotnet run --project tests/NmTputty.ManualAcceptance/NmTputty.ManualAcceptance.csproj `
  -c Release --no-build -- --self-test
```

## Attended exact-package command

Use a new absent or empty output directory for every run:

```powershell
artifacts/build/manual-acceptance/recorder/NmTputty.ManualAcceptance.exe `
  --package artifacts/packages/0.1.0-script-files-final/nmtputty-portable-win-x64 `
  --putty "C:\Program Files\PuTTY\putty.exe" `
  --fixture artifacts/build/manual-acceptance/fixture/NmTputty.NativeAcceptanceFixture.exe `
  --output artifacts/manual-acceptance/physical-input-YYYYMMDD-HHMMSS `
  --expected-sha256 01238B553DDD54BEDC11054695C221F2093EDCA046F9046D30AEA7878085B6EB `
  --operator-note "desktop owner"
```

The command first validates and stages the package, then waits for the operator
to type `START`. No GUI is launched before that explicit confirmation.
`manual-acceptance-summary.json` is written even after cancellation or failure.

## Evidence decision

A release claim requires:

- each physical pointer/hotkey step to have `passed: true`;
- a mixed-DPI run to contain two different non-zero DPI values;
- `globalInputUsed`, `foregroundActivationUsed`, and `inputInjectionUsed` to
  remain `false`;
- `cleanupPassed: true`, with empty `newNmtProcessIdsAfter` and
  `newPuttyProcessIdsAfter`;
- an operator note identifying who witnessed the physical actions and when.

Installer lifecycle and release signing remain separate VM/authority checks and
are not handled by this recorder.

## Prepared current state

The ready-to-run framework-dependent recorder and fixture are staged beneath
`artifacts/build/manual-acceptance-ready`. The current recorder DLL is
SHA-256
`F834F973291FED41325D8B29F8BD6D577C7769118856491299A659E5A626851A`;
the fixture DLL is
`91FC54E8EC6A7C8889FC086ABC6267E0CCBECD4997DDEA6884331B87B49268CC`.

The headless preflight at
`artifacts/manual-acceptance/preflight-20260726-180334` validated and staged the
exact `0.1.0-script-files-final` package, accepted cancellation before launch,
wrote its summary, and reported `cleanupPassed=true` with no new NMT or PuTTY
PID. Local full-solution build, formatting, 28 Core scenario groups, all 30
named checks, every Windows adapter check, the recorder self-test, passive-API
scan, and the Docker build/runtime gate pass. The container image is
`nmtputty:manual-acceptance-recorder`,
`sha256:1c8ce97337d2676f8cc625f7fb7de80e70f7363c074211120917a0a79f536030`.
