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

1. resizing the custom-frame main window from a physical outer edge or corner;
2. dragging `Manual Alpha` from the `Source` folder to `Target`;
3. dragging the `Manual Gamma` tab into first position;
4. dragging `Manual Beta` to the left, right, top, and bottom edges of the
   `Manual Gamma` pane, including the visible preview/drop;
5. physically resizing the resulting splitter;
6. middle-click close with **No**, retaining the session;
7. middle-click close with **Yes**, removing only the selected session;
8. a literal `Ctrl+F11` chord moving focus from the tree to the selected
   terminal;
9. moving, maximizing, and restoring the custom-frame window on another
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
  --package dist/nmtputty-portable-win-x64 `
  --putty "C:\Program Files\PuTTY\putty.exe" `
  --fixture artifacts/build/manual-acceptance/fixture/NmTputty.NativeAcceptanceFixture.exe `
  --output artifacts/manual-acceptance/physical-input-YYYYMMDD-HHMMSS `
  --expected-sha256 02AAAA1D758128B6AC6578224A1B1A9598DE99B237F76F54A78A3B7A5510395A `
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

## Current state

The recorder is built on demand with the commands above. Its current source
includes the physical main-window edge/corner resize step, and its verifier
self-test passes. The previous staged recorder and preflight outputs were
removed during the 2026-08-08 generated-artifact cleanup and do not apply to
the current resize-corrected package. Run a new attended session against the
portable hash shown above before claiming physical-input acceptance.
