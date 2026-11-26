# Native development acceptance

This document records repeatable development evidence for the Windows
PuTTY-hosting path. It supplements, but does not replace, the dedicated-desktop
release matrix in [ACCEPTANCE.md](ACCEPTANCE.md).

## Design-pass status

A UI design pass changed the controls several of the runs below drove through
UI Automation. Sections that cite a removed or moved control carry a
**UI changed in design pass; re-verification pending** note under their
heading. Their evidence text is historical and has not been re-run against the
new UI, and the original artifacts remain valid for the build they were
captured from. Summary of what moved:

- one Settings window (General, Appearance, Sessions & reconnect, Hotkeys,
  Toolbar, Terminal) replaced the separate Appearance, Hotkeys and Toolbar
  actions dialogs; the status-bar Appearance button is gone;
- the toolbar is one row (configured actions plus a Quick connect button that
  opens a flyout); the toolbar Start and Sessions… buttons are gone;
- Rename, PuTTY menu, Terminal settings and Detach are in the per-tab actions
  menu (right-click, Shift+F10, or the header More tab actions button) and the
  Session menu rather than header buttons;
- special keys are typed or chosen from the Send bar Keys keypad, and Send to
  all became a Quick Send target picker with a broadcast banner;
- Import and Export are under Server > Import / Export; the sidebar Move…
  button is gone (Move to folder… remains in menus and the palette).

## Loopback fixture

`NmTputty.NativeAcceptanceFixture` is a bounded, loopback-only Raw TCP endpoint.
It chooses an ephemeral port by default, writes that port to a ready file,
announces a terminal title with an OSC sequence, echoes received bytes, and
writes a transcript capped at 1 MiB. Its accept wait is bounded and configurable
from 1 to 600 seconds. `--connections N` accepts from one to ten sequential
clients in the same fixture process, which lets reconnect tests prove that a
new terminal generation reaches the same endpoint.

Build and start it from the repository root:

```powershell
dotnet build tests\NmTputty.NativeAcceptanceFixture\NmTputty.NativeAcceptanceFixture.csproj -c Release

$run = Join-Path $PWD "artifacts\native-acceptance\$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $run | Out-Null

dotnet run --project tests\NmTputty.NativeAcceptanceFixture -c Release --no-build -- `
  --ready-file "$run\ready.txt" `
  --transcript-file "$run\transcript.bin" `
  --connections 2
```

After `ready.txt` appears, use Quick connect with protocol **Raw**, host
`127.0.0.1`, and the port in that file. When inspecting the transcript while
the fixture is connected, readers must open it with read/write sharing because
the fixture still owns the write handle.

For a multi-connection run, stdout records `CONNECTED n`, `CLOSED n bytes`, and
the final `COMPLETE count totalBytes`. A deliberate PuTTY process termination
can close a Windows TCP connection with a reset instead of EOF. The fixture
treats only the connection-aborted/reset/shutdown socket errors as the end of
that client, then continues to the next bounded accept; unrelated transport,
file, and protocol failures still fail the run.

The procedure must use only the PuTTY process created for that run. Record the
PID before interacting with or closing it, and prove unrelated PuTTY processes
remain alive afterward.

## Development run: 2026-07-25

This run was explicitly authorized on the user's interactive desktop. It is
valuable implementation evidence, but it is not formal release sign-off because
the release contract requires a dedicated desktop or virtual machine.

Environment:

- NMT PuTTY candidate:
  `artifacts/verified-ui-preview/nmtputty.exe`
  (`69F81A70D32F460B5F40DECE0CC8DEA5B715009CDAFCB62DB5FC973DB2B4003A`,
  SHA-256)
- Windows 11 Pro 64-bit, build 26200, `en-GB`
- PuTTY 0.84 from `C:\Program Files\PuTTY\putty.exe`
  (`4119BEC97BCF2A736F7769D22DC745D8A398A278BD403E53EC2DD2DD0217A6AE`,
  SHA-256)
- Two 2560×1440 monitors, each with a 2560×1392 work area
- Portable, self-contained candidate

Observed results:

- Quick connect created one ephemeral Raw session to `127.0.0.1:11129`.
- NMT PuTTY launched PuTTY PID 63504 and hosted HWND `0x1311BA`, class
  `PuTTY`, beneath its own window. The terminal had `WS_CHILD`, was visible,
  and had no independent top-level frame.
- Hosted client bounds changed from 970×620 to 2292×1234 when the custom
  application window was maximized, while the shell respected the
  2560×1392 monitor work area.
- PuTTY accepted the fixture's `NMT Acceptance Terminal` title. Enabling the
  terminal-title preference changed the tab title, and disabling it restored
  the original preference.
- Targeted script delivery produced the exact bytes
  `targeted-native-check<CR><LF>`. Targeted Enter, Escape, and Left-key
  commands also appeared in the fixture transcript. No global keyboard
  injection was used.
- Closing the tab through NMT PuTTY's confirmation ended owned PuTTY PID 63504
  and the fixture process. NMT PuTTY remained responsive at
  `No open sessions`; two PuTTY processes that predated the run remained alive.

Evidence:

- [Hosted terminal](../artifacts/native-acceptance/hosted-raw-terminal.png)
- [Targeted text echo](../artifacts/native-acceptance/targeted-text-echo.png)
- [Remote title in the tab](../artifacts/native-acceptance/remote-title-tab.png)
- [Clean last-session closure](../artifacts/native-acceptance/clean-session-closure.png)
- Transcript:
  `artifacts/native-acceptance/7e964e43c09048beb9b8a3bc94fd1696/transcript.bin`
  (41 bytes,
  `3668450D4C4BD0F24ADE1BE2691ACFC0E05B0C2937D1C63CCA53231F621C45CD`,
  SHA-256)

The transcript's complete escaped form was:

```text
targeted-native-check<CR><LF><CR><LF><ESC><ESC>[D<ESC>[Dabc<ESC>[DX<CR><LF>
```

This initial single-session run did not cover SSH authentication, KiTTY,
attaching or detaching an external process, reconnect and failure paths,
multi-tab visibility, docking, mixed-DPI movement, restart persistence, or
process/handle soak testing. Later sections record development evidence for
several of those paths.

## Borderless host regression: 2026-07-25

PuTTY 0.84 reapplies part of its non-client state shortly after reparenting.
Cropping from the first measurement left a 2–5 px `#F0F0F0` frame visible
around the terminal. The host now performs a second child-style application
and non-client frame refresh after PuTTY settles, then repaints after every
successful native resize.

The corrected self-contained build was tested from a fresh process against the
loopback fixture in normal, maximized, and restored states. The hosted client
changed from 937×581 to 2259×1195 and back. Pixel samples at the top, left,
right, bottom, and center of the terminal were `#000000` in every state.

- [Normal borderless host](../artifacts/native-acceptance/borderless-v2-normal.png)
- [Maximized borderless host](../artifacts/native-acceptance/borderless-v2-maximized.png)
- [Restored borderless host](../artifacts/native-acceptance/borderless-v2-restored.png)

## Frameless application chrome regression: 2026-07-25

The shared WPF window template previously drew its own one-pixel outline, and
Windows 11 could add a second DWM border even though the standard caption was
disabled. The template now draws no outer border and
`WindowChromeBoundsManager` requests `DWMWA_COLOR_NONE` for
`DWMWA_BORDER_COLOR`. A follow-up hardening pass also selects
`DWMNCRP_DISABLED` through `DWMWA_NCRENDERING_POLICY`; this removes the
remaining system-rendered resize-frame outline on supported Windows versions
without deleting the native resize style. The existing six-pixel
`WindowChrome` hit area is unchanged.

The exact 71,833,519-byte portable executable from
`0.1.0-system-border-hidden-final`
(`506DD6CB2D7D2BC9C33101E01F6E2DD2032A8C5A34CBD22AC4EA6AA04A07408B`,
SHA-256) opened as PID 73880 / HWND `0x140514` with visible bounds 1240×780.
`DWMWA_NCRENDERING_ENABLED` returned `FALSE` with `S_OK`. Native
`WM_NCHITTEST` probes still returned:

| Probe | Result |
| --- | ---: |
| Two pixels inside left edge | `HTLEFT` (10) |
| Two pixels inside right edge | `HTRIGHT` (11) |
| Two pixels inside top edge | `HTTOP` (12) |
| Two pixels inside bottom edge | `HTBOTTOM` (15) |
| Custom caption | `HTCAPTION` (2) |
| Window centre | `HTCLIENT` (1) |

The custom maximize button then produced exact 0,0 2560×1392 work-area bounds,
and restore returned to exact 660,306 1240×780 bounds.
`DWMWA_NCRENDERING_ENABLED` remained `FALSE` after both state changes. This
proves the visible outline can be removed without sacrificing edge resizing,
caption dragging, or maximize/restore. The screenshot includes a ten-pixel
strip outside every window edge so the frameless boundary can be inspected
directly:

[System-border-hidden application shell](../artifacts/system-border-hidden-preview-20260725.png)

## Multi-session layout and ownership: 2026-07-25

Three independent loopback fixtures were opened in the corrected portable
build. Their PuTTY process/HWND pairs were:

- PID 79108 / HWND `0x2D11BE`
- PID 47248 / HWND `0x4103E6`
- PID 52444 / HWND `0xF41136`

Selecting each tab made exactly its own HWND visible and hid the other two.
The same PIDs and HWNDs then survived transitions through Tabbed, Grid,
Columns, Rows, Docked panes, Reset docked layout, maximize, and restore. Grid,
Columns, Rows, and Docked modes made all three HWNDs visible with distinct
non-overlapping bounds. The maximized docked shell used the exact 2560×1392
monitor work area.

Reset docked layout produced a two-level three-session tree. The two left panes
had 617×284 client hosts and the right pane had a 307×577 host. Top, left,
right, and bottom samples for all three terminals were `#000000`.

[Three-session docked evidence](../artifacts/native-acceptance/three-session-docked-borderless.png)

The selected PID 52444 session was then detached:

- the tab count changed from three to two;
- the same HWND `0xF41136` became a visible top-level PuTTY window;
- its loopback fixture and connection remained alive;
- the attach chooser exposed that exact PID/HWND as its only eligible orphan;
- attachment returned the same process and HWND to NMT PuTTY without a network
  reconnect.

Closing the reattached tab presented:

```text
Close 'NMT Acceptance Terminal' and detach its external terminal window?
```

After confirmation, the tab was removed while PID 52444 and its fixture
remained connected as a standalone external window. The acceptance harness
then closed that controlled orphan through PuTTY's own confirmation. The two
remaining NMT-owned sessions closed through their tab confirmations, both
fixtures exited, NMT PuTTY returned to `No open sessions`, and the two PuTTY
processes that predated the run remained alive.

## Reconnect and unexpected-exit recovery: 2026-07-25

Both reconnect paths were exercised in the manifest-verified portable candidate
`artifacts/layout-verified-preview/nmtputty.exe`
(`42E2BBED9F0FE1238A4CBFEB81C0175BE3E2811C7BD7E2DCC747183F13744A0F`,
SHA-256). Each run used one loopback fixture configured for exactly two
sequential connections and continuously sampled the controlled PuTTY process
set. PIDs 71360 and 73992 predated the runs and were explicitly excluded from
all actions.

### Manual reconnect

Quick connect opened fixture connection 1 through PuTTY PID 29024. Invoking
**Session → Reconnect** produced this process timeline:

| Elapsed | Controlled PuTTY PID | Fixture state |
| ---: | ---: | --- |
| 28 ms | 29024 | connection 1 active |
| 2121 ms | 16656 | connection 2 active |

The first PID exited before the replacement appeared; the sampled controlled
process count never exceeded one. The replacement window was reparented as
HWND `0x5C116C`, remained in the original single tab, and exposed no independent
top-level window. The fixture recorded:

```text
READY 51523
CONNECTED 1
CLOSED 1 0
CONNECTED 2
CLOSED 2 0
COMPLETE 2 0
```

- [Second manual-reconnect generation](../artifacts/native-acceptance/manual-reconnect-v2-2582d12c09854669a389e8836f1d60bf/manual-reconnect-second-generation.png)
- [Manual process timeline](../artifacts/native-acceptance/manual-reconnect-v2-2582d12c09854669a389e8836f1d60bf/manual-reconnect-timeline.csv)

Closing the tab ended PID 16656, completed the fixture with exit code 0, and
left the application responsive with no open sessions.

### Automatic recovery

A saved Raw profile enabled **Auto reconnect** and used the persisted defaults
of three maximum attempts and a two-second initial delay. After fixture
connection 1 was established, only the controlled
`C:\Program Files\PuTTY\putty.exe` PID 55432 was forcibly ended. The application
retained one tab and reported:

| Elapsed | Controlled PuTTY PID | Application status |
| ---: | ---: | --- |
| 39 ms | none | Waiting to reconnect (attempt 1) |
| 2121 ms | 49084 | Hosting terminal window |
| 2272 ms | 49084 | Connected |

Fixture connection 2 was active by the hosting stage. The controlled process
count never exceeded one, and the terminal returned to the connected visual
state without user interaction. Normal tab closure then ended PID 49084 and
completed the fixture:

```text
READY 8482
CONNECTED 1
CLOSED 1 0
CONNECTED 2
CLOSED 2 0
COMPLETE 2 0
```

- [Recovered automatic-reconnect generation](../artifacts/native-acceptance/auto-reconnect-f06f8961e9fd413bb8b49036f90d7192/auto-reconnect-second-generation.png)
- [Automatic recovery timeline](../artifacts/native-acceptance/auto-reconnect-f06f8961e9fd413bb8b49036f90d7192/auto-reconnect-timeline.csv)

The temporary saved profile was removed after the run. Both pre-existing PuTTY
processes remained alive after the manual and automatic tests.

## Dark server-tree selection regression: 2026-07-25

The stock WPF `TreeViewItem` template still used the Windows light selection
surface inside the otherwise dark shell. The server tree now has an explicit
resource-driven template with dark hover/selection surfaces, an accent
selection rail, and themed expander glyphs. The selected item also exposes its
bound server name and endpoint as its automation name and help text instead of
the view-model CLR type.

Live inspection selected `Dark selection check` and confirmed:

- no white selection surface;
- readable primary and muted endpoint text;
- automation name `Dark selection check`;
- automation help text `example.invalid`.

[Dark server-tree selection](../artifacts/native-acceptance/tree-selection-dark.png)

A separate portable run then created `Style Folder` with the nested
`Nested style check` profile. Automation collapse reduced the visible tree from
two items to one; expansion restored both items, preserved indentation, and
allowed the child to be selected with help text `nested.example.invalid`.

[Nested dark server tree](../artifacts/native-acceptance/nested-tree-selection-dark.png)

## Mixed-ownership application quit: 2026-07-25

The exact packaged executable from `0.1.0-reconnect-theme-test`
(`4FDB5EC37A32BB6BC2603EEB4A3429D1D738FB44913F18815448D3399E8C0E1D`,
SHA-256) opened two owned Raw sessions and explicitly attached one separately
launched Raw PuTTY window:

| Ownership | Fixture port | PuTTY PID | Hosted HWND |
| --- | ---: | ---: | --- |
| Owned | 46744 | 70200 | `0x8C0F56` |
| Owned | 46745 | 53144 | `0x5D1316` |
| External | 46746 | 73564 | `0x9E0FE0` |

Before quit, all three HWNDs were children of the application. The selected
external window was visible, both inactive owned windows were hidden, and all
three fixtures had established connections.

The custom quit prompt stated:

```text
Close NMT PuTTY with 3 session tab(s) open?

2 owned terminal process(es) will be ended.

1 externally attached terminal window(s) will be detached and left running.
```

[Mixed-ownership quit confirmation](../artifacts/native-acceptance/mixed-quit-5bd8ca9c5782475aad62cf01c0f98b5b/mixed-quit-confirmation.png)

Choosing **No** preserved all three tabs, PIDs, hosted windows, and TCP
connections. Choosing **Yes** on the repeated prompt produced:

| Elapsed | Application | PID 70200 | PID 53144 | External PID 73564 |
| ---: | --- | --- | --- | --- |
| 9 ms | alive | alive | alive | alive, hosted |
| 2161 ms | alive | exited | alive | alive, hosted |
| 4184 ms | alive | exited | exited | alive, top-level `0x9E0FE0` |
| 4247 ms | exited | exited | exited | alive, top-level `0x9E0FE0` |

Both owned fixtures recorded `CLOSED 0` and exited. External PID 73564 retained
the same HWND, returned to parent `0x0` as a visible 937×581 top-level PuTTY
window, and kept fixture port 46746 connected.

- [Surviving external PuTTY](../artifacts/native-acceptance/mixed-quit-5bd8ca9c5782475aad62cf01c0f98b5b/mixed-quit-external-survives.png)
- [Ownership cleanup timeline](../artifacts/native-acceptance/mixed-quit-5bd8ca9c5782475aad62cf01c0f98b5b/mixed-quit-timeline.csv)

The acceptance harness then closed only PID 73564 through PuTTY's own exit
confirmation; its fixture recorded `CLOSED 0` and exited. PIDs 71360 and 73992,
which predated the run, remained alive throughout.

The portable quit created a 2123-byte schema-3 workspace with zero folders,
profiles, open profile IDs, and open sessions. This proves the two Quick
Connect tabs and the attached tab remained ephemeral. There were no abandoned
temporary files. Restarting the same packaged executable loaded that portable
workspace and returned to `No open sessions`.

## Session restore and active identity: 2026-07-25

The schema-4 candidate
`artifacts/session-restore-preview/nmtputty.exe`
(`F31D31FA3FBBAAC2C3F956418AA39F8DBA4D209F95173C5863634195F20E9EE2`,
SHA-256) was exercised with two saved Raw profiles and two loopback fixtures,
each bounded to exactly two sequential connections:

| Session | Profile ID | Fixture port | First PuTTY PID | Restored PuTTY PID |
| --- | --- | ---: | ---: | ---: |
| Restore Alpha | `bf7dbb6d-2f63-4d45-9bbc-aa64d0508b90` | 17216 | 68724 | 17184 |
| Restore Beta | `d174187d-c352-472c-879f-79aa41b8fe19` | 17217 | 69448 | 72444 |

Before shutdown, the first tab was renamed to `Alpha Renamed`, Columns layout
was selected, and the first tab was deliberately left active even though the
second tab was last in collection order. The two visible native clients were
495×616 at `(948,445)` and `(1419,445)`.

The first application process, PID 51452, exited with both owned PuTTY
processes. Its persisted document contained:

- schema version 4 and restore enabled;
- stable open-session IDs
  `007e0370-700d-475d-b897-5529aa9450d5` then
  `68f565df-210c-4bb4-aa83-a4f2af375e5b`;
- titles `Alpha Renamed` then `Restore Beta`;
- the first session ID as `activeSessionId`; and
- Columns layout.

Restarting the exact executable created application PID 79308 and fresh PuTTY
PIDs 17184/72444. Both fixtures reached `CONNECTED 2` by 1280 ms. By 1795 ms,
UI Automation observed two tabs in the original title order with tab index 0
selected, both native clients visible in the same Columns geometry, and the
workspace still naming the first stable session ID as active.

- [Before restart](../artifacts/native-acceptance/session-restore-e3baa3f0feb74ba68b6c3d8358c40969/before-restart.png)
- [After restart](../artifacts/native-acceptance/session-restore-e3baa3f0feb74ba68b6c3d8358c40969/after-restart.png)
- [Restore launch timeline](../artifacts/native-acceptance/session-restore-e3baa3f0feb74ba68b6c3d8358c40969/restore-launch-timeline.csv)
- [First-shutdown workspace](../artifacts/native-acceptance/session-restore-e3baa3f0feb74ba68b6c3d8358c40969/workspace-after-first-shutdown.json)
- [Second-shutdown workspace](../artifacts/native-acceptance/session-restore-e3baa3f0feb74ba68b6c3d8358c40969/workspace-after-second-shutdown.json)

The two workspace snapshots contain the same session IDs, profile IDs, titles,
active-session ID, and layout. After the second clean shutdown both fixtures
reported:

```text
CONNECTED 1
CLOSED 1 0
CONNECTED 2
CLOSED 2 0
COMPLETE 2 0
```

All controlled application, PuTTY, and fixture processes exited. PuTTY PIDs
71360 and 73992, which predated the run, remained alive.

The accessibility-only follow-up was then validated against the exact portable
executable from `0.1.0-frameless-accessible-test`
(`8C69F442B9593EA0D172C1F8C15F44B6DF2842FAB317CBA02718FFF1FED0F70F`,
SHA-256). Loading the second-shutdown snapshot exposed two UI Automation
`ListItem` elements named `Alpha Renamed` and `Restore Beta`, each with
`Connected` help text; the first item exposed the selected state. This replaces
the previous CLR-type automation names without changing the visible tab
content. The controlled smoke application and its two PuTTY children were
closed afterward, while PIDs 71360 and 73992 remained alive.

## PuTTY and KiTTY registry import: 2026-07-25

> **UI changed in design pass; re-verification pending**: import commands now live under Server > Import / Export; the top-level Import menu was removed. The evidence below is historical and was not re-run.

The exact portable executable from `0.1.0-kitty-import-test`
(`DE203E717E700441E8131D03C744FE7BC2D6D9ABD9B429999DE457C8F4DB8BB5`,
SHA-256) opened as PID 42356. UI Automation expanded the live Server menu and
found distinct `Import PuTTY sessions` and `Import KiTTY sessions` commands.
The real current-user KiTTY registry source was absent, so the command was not
invoked against user state.

[Backend-specific import commands](../artifacts/native-acceptance/kitty-import-menu-20260725.png)

The Windows adapter suite instead created a unique temporary HKCU session tree
and read it through both source configurations. In both cases it:

- decoded and bounded saved-session names and endpoint fields;
- ignored `Default Settings`;
- repaired invalid protocol/port metadata;
- skipped malformed entries;
- never read or returned a password canary; and
- assigned the canonical `kitty` backend only to the KiTTY result.

Core refresh scenarios additionally used the same saved-session name for a
default PuTTY profile and a KiTTY profile. Refreshing KiTTY changed only the
KiTTY endpoint, left the PuTTY endpoint untouched, and placed a new KiTTY
session in the separate `KiTTY sessions` root folder. The temporary registry
tree was removed by the fixture.

## Explicit PuTTY/KiTTY reload workflow: 2026-07-25

> **UI changed in design pass; re-verification pending**: import and reload commands now live under Server > Import / Export. The evidence below is historical and was not re-run.

The final portable candidate
`artifacts/session-reload-final-preview-20260725/nmtputty.exe`
(`4C1075D2C9494407310DD659DD6650062C4E3BDFB9A9EBA7E1CE46EF86EBAA5B`,
SHA-256; 71,832,611 bytes) opened as PID 80540. UI Automation found the
enabled empty-workspace `Import or reload PuTTY sessions` button, then expanded
the live Server menu and found enabled, distinct `Import or reload PuTTY
sessions` and `Import or reload KiTTY sessions` commands. None was invoked
against the user's real registry sessions.

[Borderless reload-workflow preview](../artifacts/native-acceptance/session-reload-final-borderless-20260725.png)

The isolated Windows adapter fixture instead composed the registry reader,
Core refresh policy, workspace commit boundary, and a recording store. Its
first synchronization added two sessions and saved once. After one endpoint
changed and a third registry session appeared, the second synchronization
reported one add, one refresh, and one unchanged profile, then saved exactly
once. It preserved the refreshed profile's stable ID, custom display name,
startup script, and batch-connect exclusion. A missing source returned zero
profiles and performed no additional save, while a password canary never
entered the serialized workspace.

The same live window had no `WS_CAPTION`, accepted
`DWMWA_BORDER_COLOR=DWMWA_COLOR_NONE`, and returned `HTLEFT`, `HTRIGHT`,
`HTTOP`, and `HTBOTTOM` at its invisible resize edges. This confirms the white
Windows perimeter remains suppressed in the reload candidate without losing
resizing. The initially narrow empty-state action was widened from 210 to 250
device-independent pixels and rechecked with its full accessible label.

## MTPuTTY XML migration UI: 2026-07-25

> **UI changed in design pass; re-verification pending**: MTPuTTY import is now Server > Import / Export > MTPuTTY saved sessions. The evidence below is historical and was not re-run.

A disposable portable build at
`artifacts/mtputty-import-fixed-preview-20260725/nmtputty.exe`
(`434C39A744486308D1EC50AF7EE1984E74E075E0CE01A332B382813DAA4B8A98`,
SHA-256; 71,832,419 bytes) was kept separate from the user's live preview and
workspace. UI Automation opened `Import server tree…`, set the native file
dialog to the repository's sanitized `mtputty-exported-tree.xml` fixture, and
activated that dialog's own Open HWND with a targeted `BM_CLICK`. No global
keyboard or pointer input was generated.

The first preview exposed an integration defect: the selected merge mode showed
the private record's generated `ToString()` output rather than its friendly
label. `ImportModeOption` now returns its label explicitly. The rebuilt dialog
exposed `Merge and remap collisions (recommended)` as the selected accessible
item, an enabled Apply action, the automatic-login safety notice, and these
counts:

```text
Folders   Add 1, replace 0, skip 0, remove 0
Profiles  Add 2, replace 0, skip 0, remove 0
```

[Corrected MTPuTTY merge preview](../artifacts/native-acceptance/mtputty-import-preview-fixed-20260725.png)

Applying the preview produced visible `Lab`, `Serial console`, and
`Saved-session endpoint` tree items plus the status
`Imported 1 folder(s) and 2 server(s); replaced 0, skipped 0.` The portable
schema-4 JSON contained exactly one folder and two profiles, kept automatic
login disabled, and contained no startup script or extra arguments. After a
full process close and restart, UI Automation found the same three items and
the `Lab` folder remained expanded. The disposable application was then closed;
the user's PID 80540 preview and unrelated PuTTY PIDs 71360 and 73992 remained
alive throughout this acceptance run. After the final package was created and
its replacement window passed the caption/border/resize audit, PID 80540 was
closed gracefully and replaced by the newer PID 66320 preview. The two
unrelated PuTTY processes remained alive.

## Native JSON server-tree round trip: 2026-07-25

> **UI changed in design pass; re-verification pending**: tree import and export are now under Server > Import / Export. The evidence below is historical and was not re-run.

The sanitized tree from the MTPuTTY migration run was copied into a separate
portable source using the final packaged executable. UI Automation found
`Lab`, `Serial console`, and `Saved-session endpoint`, invoked `Export server
tree…`, and activated the native Save dialog's own button HWND with a targeted
`BM_CLICK`. The dialog retained its last fixture directory and accepted the
application's default `servers.nmtptree.json` name. The newly created file was
identified by its fresh timestamp and exact expected content, then moved within
the workspace to the acceptance-artifact directory.

[Sanitized version-1 server-tree transfer](../artifacts/native-acceptance/server-tree-roundtrip-20260725.nmtptree.json)

Independent parsing of the 1,413-byte artifact
(`A0E8B4900EFE27F6C53410D2D34E5422F742A2804EAE88937C0FB9BCDECD88E7`,
SHA-256) proved:

- format `NmTputty.ServerTree`, version 1;
- one folder and two profiles with three unique IDs;
- `Serial console` and `Saved-session endpoint` endpoint metadata;
- automatic login disabled and empty scripts/extra arguments; and
- no password, credential reference, workspace settings, or open-session data.

A second empty portable copy then opened the exact artifact through the native
Open dialog. Its friendly `Merge and remap collisions (recommended)` preview
reported 1 folder and 2 profiles to add. Apply produced the expected visible
tree and status, while the saved schema-4 workspace retained all three source
IDs. After a full process close and restart, the same three tree items returned
and `Lab` remained expanded. Both disposable copies were closed afterward;
the user's final PID 66320 preview and unrelated PuTTY PIDs 71360 and 73992
remained alive.

## Server-tree sorting and sidebar persistence: 2026-07-25

> **UI changed in design pass; re-verification pending**: the Appearance dialog was merged into Settings > Appearance. The evidence below is historical and was not re-run.

The new secret-free
`tests/fixtures/server-tree/sort-and-sidebar.nmtptree.json` contains three
folders and five profiles whose hosts use the reserved `.invalid` domain. A
Core fixture check validates its hierarchy and safety defaults; no profile was
connected during UI acceptance.

A disposable portable run first showed the default ascending, folders-first
sequence:

```text
Alpha Team
  Delta Team
  Aardvark alpha
  Gamma alpha
Zeta Team
Beta root
Omega root
```

The Appearance dialog exposed `NameAscending`, an implementation token, as its
sort label. The sidebar placement and sort selectors now use explicit labelled
options instead of raw enum values. UI Automation rechecked the accessible
`Name (A to Z)` default, selected `Right`, width `360`, `Name (Z to A)`, and
disabled folders-first grouping. The resulting visible sequence was exactly:

```text
Zeta Team
Omega root
Beta root
Alpha Team
  Gamma alpha
  Delta Team
  Aardvark alpha
```

[Friendly server-tree appearance settings](../artifacts/native-acceptance/server-tree-appearance-fixed-20260725.png)

The schema-4 workspace stored `right`, `360`, `nameDescending`, `false`, and
the expanded `Alpha Team` ID. The View command then hid the sidebar; a complete
process restart returned no server-tree automation element while retaining the
360-DIP width. Reopening the sidebar restored it on the right with a measured
333-DIP inner tree surface. `Alpha Team` was collapsed, the process was closed
again, and a second restart returned only the four root nodes in descending
mixed-type order with `Alpha Team` still collapsed.

[Sorted right-side server tree after restart](../artifacts/native-acceptance/server-tree-sorted-right-20260725.png)

The final `0.1.0-server-tree-preferences-final` portable executable is
71,833,391 bytes with SHA-256
`F0F550E28CFF2B913A96A2A4DE7ECD5C33F526FCFEB80070D57E11BF4546510C`.
It opened as PID 80104, exposed the friendly default sort label, had no standard
caption, accepted the DWM no-border value, and retained left/right resize hit
targets. PID 66320 was then closed gracefully; unrelated PuTTY PIDs 71360 and
73992 remained alive.

## Minimal shell recovery and window placement: 2026-07-25

> **UI changed in design pass; re-verification pending**: the status-bar `Application appearance` gear was removed (Tools > Settings, `Ctrl+Shift+,` and the command palette remain) and Quick connect is now a flyout. The evidence below is historical and was not re-run.

Hiding the main menu and toolbar previously left only the documented
`Ctrl+Shift+,` recovery shortcut. The status bar now includes a 28×22
theme-aware gear button with automation name `Application appearance`,
explicit help text, and the same settings action. It remains outside all four
optional shell surfaces.

In a disposable portable run, UI Automation used that button to disable the
start page, toolbar, main menu, and sidebar. The workspace stored four false
preferences. The resulting minimal shell retained only the custom caption,
terminal surface, status information, and recovery gear:

[Minimal shell with always-visible recovery](../artifacts/native-acceptance/minimal-shell-recovery-20260725.png)

After a complete close and restart, concrete UI probes found no `Server` menu,
`QuickProtocol` toolbar selector, `ServerTree`, or `Add a server` start-page
action, while the recovery button remained visible and enabled. Invoking it
opened Appearance without global keyboard or pointer input. Re-enabling the
four checkboxes restored all four concrete probes and persisted four true
preferences. The hide/restart/recover cycle was repeated after replacing
container-level probes with these visible child controls.

The same process then passed two placement cycles on a 96-DPI monitor whose
work area was `0,0 2560×1392`:

1. A targeted `SetWindowPos` placed the normal custom window at
   `180,120 1100×700`. Close wrote those exact values with maximized `false`;
   restart returned the exact same rectangle.
2. Maximizing produced `0,0 2560×1392`. Close retained the normal rectangle as
   restore bounds and wrote maximized `true`; restart returned `Maximized` at
   the exact work area, still without `WS_CAPTION`; Restore returned exactly
   to `180,120 1100×700`.

The final `0.1.0-shell-customization-final` portable executable is 71,833,438
bytes with SHA-256
`8C23BED2A97C6D4A5B5BD7610B9B10C9805A935262AAFEEC756FE2424750C2F0`.
It opened as PID 65720, exposed the accessible recovery button, accepted the
DWM no-border value, and retained left/right resize hit targets. PID 80104 was
closed gracefully afterward; unrelated PuTTY PIDs 71360 and 73992 remained
alive.

## Batch connect and multi-session script delivery: 2026-07-25

The exact portable executable
`artifacts/borderless-final-preview-ff8c4827a2164b9499a02fdca86fd6bb/nmtputty.exe`
(`5B84E64351E9A6234953B9ED3B20AFB969788F8A78805F0D285B3D1E44DF73F9`,
SHA-256; 71,831,379 bytes) was exercised with two checked saved profiles and
independent loopback fixtures:

| Session | Fixture port | PuTTY PID |
| --- | ---: | ---: |
| Batch Alpha | 62498 | 55276 |
| Batch Beta | 62499 | 74072 |

Checking the parent `Broadcast Fleet` folder and invoking `Connect checked`
opened both profiles. UI Automation then selected both connected sessions and
ran:

```text
BROADCAST-A
_SLEEP:150
BROADCAST-B
_KEY:Escape
```

The acceptance-only PuTTY saved sessions set `LocalEdit=1`, PuTTY's registry
encoding for `Force off`. This matters because the Raw backend reports local
editing support, so PuTTY's default `Auto` setting intentionally buffers
Escape and unfinished text until Enter. With editing forced off, each fixture
immediately captured these exact 25 bytes:

```text
42 52 4F 41 44 43 41 53 54 2D 41 0D
42 52 4F 41 44 43 41 53 54 2D 42 0D 1B
```

A second script containing only `FINAL-Q`, with no final line ending, extended
both transcripts to 32 bytes. Their common final eight bytes were:

```text
1B 46 49 4E 41 4C 2D 51
```

This proves the last Escape and every character of an unsubmitted final line
reached both intended HWNDs immediately, in order, without a synthetic Enter,
foreground switching, or global keyboard input.

The acceptance application then closed through its own confirmation. Both
owned PuTTY processes and both fixtures exited, and the two unique saved-session
registry keys were removed. PuTTY PIDs 71360 and 73992, which predated the run,
remained alive.

## Same-profile tabs and wrapper duplication: 2026-07-25

The exact 71,833,606-byte portable executable from
`0.1.0-duplicate-session-final`
(`3CD90AC3586E2F7617CCBA2FF257E4C437843B700FCB730198237BCE4C75E660`,
SHA-256) imported the deterministic `Duplicate Loopback` Raw profile through
the native file picker. The import produced one saved profile with stable ID
`31000000-0000-0000-0000-000000000001`, port 62530, automatic login disabled,
and a delayed `DUPLICATE-STARTUP` script.

Opening that one saved tree item twice produced `Duplicate Loopback` and
`Duplicate Loopback (2)`. Invoking the wrapper's `Duplicate tab` command from
the selected second tab produced `Duplicate Loopback (3)`. The concurrent
fixture logged all three connections before any closed. PID/HWND inspection
under application PID 77812 / HWND `0x541158` found:

| Tab generation | PuTTY PID | PuTTY HWND | Native title |
| --- | ---: | --- | --- |
| Saved profile open 1 | 23692 | `0x1321012` | `NMT Acceptance Terminal 1` |
| Saved profile open 2 | 79312 | `0x1B61110` | `NMT Acceptance Terminal 2` |
| Wrapper duplicate | 64052 | `0x1407E2` | `NMT Acceptance Terminal 3` |

All three HWNDs had `WS_CHILD`, distinct parents, and the application HWND as
their `GA_ROOT`; only the selected third HWND was visible in Tabbed mode. All
three processes had the same structured command:

```text
"C:\Program Files\PuTTY\putty.exe" -raw 127.0.0.1 -P 62530
```

The run exposed and corrected a generation-domain bug in post-connect
automation: one-shot deduplication uses the lifecycle generation, but delivery
must use the view model's separately advanced session automation generation.
The corrected package produced this exact 57-byte transcript:

```text
DUPLICATE-STARTUP\r\n
DUPLICATE-STARTUP\r\n
DUPLICATE-STARTUP\r\n
```

This is one inherited script execution per original/duplicate connection.
Selecting and closing only the third tab ended PID 64052 and logged
`CLOSED 3 19`; PIDs 23692 and 79312 and their first two tabs remained
connected. Confirmed application quit then logged `CLOSED 1 19`,
`CLOSED 2 19`, and `COMPLETE 3 57`.

The saved schema-4 workspace contained two open-session objects with distinct
IDs `8649c52b-ab47-491c-9ed9-6e6e0c383b98` and
`2b58c645-eff1-49ab-937b-b2703688d3d3`, titles `Duplicate Loopback` and
`Duplicate Loopback (2)`, and the same profile ID above. Because
`CredentialReference` derives its target solely from that stable profile ID,
the tabs share one vault reference without copying or serializing a secret.

A fresh two-connection fixture and full application restart restored both
titles and selected the second stable session. New owned PuTTY PIDs 48144 and
73516 connected concurrently, and the new 38-byte transcript contained the
startup line exactly twice. Confirmed quit produced `COMPLETE 2 38` with empty
fixture stderr.

The acceptance-only fixture was also hardened to service configured clients
concurrently. A separate smoke run logged `CONNECTED 1`, `2`, and `3` before
any client closed, echoed ten bytes per client, and completed with
`COMPLETE 3 30`.

The package's 10-entry manifest and three-file portable inventory were
independently rechecked with zero mismatches. The ZIP is 66,432,834 bytes with
SHA-256
`902898B4240A8E0AB0921DFA43AAACB49BC1F8749AF69AFC9597999BBB24E289`.
Every controlled process was closed afterward; the user preview and unrelated
PuTTY PIDs 71360 and 73992 remained alive.

[Machine-readable duplication acceptance summary](../artifacts/native-acceptance/duplicate-session-final-v4-20260725/acceptance-summary.json)

## Optional terminal-title mirroring: 2026-07-25

The exact 71,833,972-byte portable executable from
`0.1.0-title-mirroring-final-v2`
(`982BDBB8B49ED9326955272B818769727F69B115ADAF56DDD71039410F67DAD0`,
SHA-256) restored two tabs for the same `Duplicate Loopback` profile against a
three-client concurrent fixture. Enabling `Use the terminal window title as
the tab name` changed them to `NMT Acceptance Terminal 1` and `2`. Duplicating
the selected tab opened the third fixture connection and displayed
`NMT Acceptance Terminal 3`.

Targeted `SetWindowText` calls then changed only the three controlled embedded
PuTTY HWNDs to the same `Shared terminal title`. The wrapper retained three
unique tab names by applying `(2)` and `(3)` suffixes. Disabling the preference
immediately restored `Duplicate Loopback`, `Duplicate Loopback (2)`, and
`Duplicate Loopback (3)`. Re-enabling it republished the three distinct
collision-safe terminal titles.

This run exposed and corrected two fallback-state defects: title tracking had
previously overwritten the only tab-title property, and a new duplicate created
while tracking was active compared its fallback against transient titles.
`TerminalSessionViewModel` now retains a separate persistent title, and
persistent-title uniqueness considers both the fallback and displayed title
domains. The first clean shutdown saved exactly the three profile-derived
fallback titles while title tracking remained enabled; no `Shared terminal
title` value entered the schema-4 workspace.

A fresh three-client fixture and complete application restart produced new
owned PuTTY PID/HWND pairs and automatically displayed `NMT Acceptance
Terminal 1`, `2`, and `3` because the preference had persisted. Disabling the
preference after restart again restored the same three profile-derived titles.
The second clean shutdown retained those titles and the disabled preference.
Both fixtures logged all three clients concurrently and completed with exact
57-byte transcripts containing `DUPLICATE-STARTUP\r\n` three times.

The package's 10-entry manifest and exact three-file portable ZIP inventory
were independently rechecked with zero mismatches. The ZIP is 66,433,384 bytes
with SHA-256
`3626D8234B7AA5EDBD14604376ADE8BA98878D2E71D661BAAEA060E81DBC1BB1`.
All controlled processes were closed after acceptance; unrelated PuTTY PIDs
71360 and 73992 remained alive.

[Machine-readable title-mirroring acceptance summary](../artifacts/native-acceptance/title-mirroring-final-v2-20260725/acceptance-summary.json)

## Windows credential storage and automatic delivery: 2026-07-25

The exact 71,833,972-byte portable executable from
`0.1.0-title-mirroring-final-v2`
(`982BDBB8B49ED9326955272B818769727F69B115ADAF56DDD71039410F67DAD0`,
SHA-256) restored one disposable `Credential Loopback` Raw profile with
automatic login enabled, a 0.2-second readiness delay, and a post-login
`AUTO-SCRIPT` line. Its fixed profile ID derived the isolated Windows generic
credential target
`NmTputty/Profile/32000000-0000-0000-0000-000000000001`.

The target was deleted before the run. On the first connection the application
reported `automatic login skipped; no stored credential`, and the fixture
remained at zero bytes: critically, the configured startup script was withheld.
The native credential prompt then accepted a synthetic canary through its
password control with storage and Enter selected. The application reported
successful delivery, a target-only Credential Manager probe found the new
entry, and the fixture received one exact 32-byte line. Invoking `Send stored
credential` produced a second exact line. The first connection therefore
closed at 64 bytes.

After clean application shutdown, the same portable workspace restarted
against the fixture's second connection. The saved credential was delivered
once after the configured delay, followed by the 13-byte startup-script line.
The second connection closed at exactly 45 bytes. The complete ordered
transcript was 109 bytes with SHA-256
`73ECD23ED4C345E50A6286E1A2FDEC374930FD604858A12972393F602268BCB3`.
Its three credential deliveries use only the disposable loopback transcript as
evidence; the machine-readable summary records the synthetic payload by digest
rather than plaintext.

Four workspace snapshots contained no canary. The application and owned PuTTY
process command lines also contained no canary. `Forget stored credential`
reported success, a following `Send stored credential` displayed the expected
missing-entry warning without adding transcript bytes, and the final
target-only vault probe returned absent.

The Windows adapter executable now also creates a random target, verifies
absent/store/exist/retrieve/delete/delete-absent behavior, compares the
retrieved disposable buffer, clears its copy, and performs final deletion in
`finally`. Both local test suites pass with this regression. The fixture
completed `COMPLETE 2 109` with empty stderr; every controlled process closed,
the disposable vault entry was absent, and unrelated PuTTY PIDs 71360 and
73992 remained alive.

[Machine-readable credential acceptance summary](../artifacts/native-acceptance/credential-automation-20260725/acceptance-summary.json)

## Checked-server bulk credential replacement: 2026-07-25

The exact packaged executable used for the single-profile credential run was
copied into a second disposable portable directory containing two saved Raw
profiles: `Bulk Alpha` and `Bulk Beta`. Each had a fixed, distinct profile ID,
automatic login enabled with a 0.2-second delay, its own loopback port, and a
profile-specific startup-script marker. Both derived Windows generic-credential
targets were confirmed absent before the run.

UI Automation selected the concrete checkbox inside each server-tree item.
`Set credential for checked servers…` became enabled and opened a preview that
listed exactly `Bulk Alpha (127.0.0.1)` and `Bulk Beta (127.0.0.1)`. The
password control accepted one synthetic canary, and the explicit
`Store for 2 servers` action reported `Stored the credential for 2 server(s).`
Target-only vault probes then found both independent entries.

`Connect checked` opened both profiles as owned tabs and PuTTY PIDs
34504/36680. The separate Alpha transcript contained exactly 51 bytes:
the 37-byte credential line followed by the 14-byte `ALPHA-SCRIPT` line. The
Beta transcript contained exactly 50 bytes: the same credential line followed
by the 13-byte `BETA-SCRIPT` line. Their SHA-256 values were respectively
`142F3CAD62EEF42DEA3712387DB1AF690F192F6B73EDC3BC96CCC878874D32FF`
and
`2218A9CE2EA1FE46C3616D65F535A465AC70A18016D54FD0C320350FF66B4685`.
The evidence summary records the synthetic canary only by digest.

Three workspace snapshots and the application/PuTTY process command lines
contained no canary. Both fixed vault targets were deleted and confirmed
absent before application shutdown. The fixtures then closed at 51 and 50
bytes with empty stderr, every controlled app/PuTTY/fixture process exited,
and unrelated PuTTY PIDs 71360 and 73992 remained alive.

Core fault-injection scenarios continue to prove complete replacement,
pre-read failure with no mutation, reverse-order rollback after partial writes,
incomplete rollback reporting, cancellation rollback, and target bounds. The
Windows adapter executable now additionally writes a pre-existing value to one
random target, bulk-replaces that target and one absent target, retrieves and
compares both disposable buffers, clears its copy after every comparison, and
deletes both targets in `finally`.

[Machine-readable bulk-credential acceptance summary](../artifacts/native-acceptance/bulk-credential-automation-20260725/acceptance-summary.json)

## Independent normal and unexpected exit policies: 2026-07-25

The exact packaged executable from `0.1.0-title-mirroring-final-v2` was copied
into a disposable portable directory containing `Exit Alpha` and `Exit Beta`
Raw profiles. Four one-client fixtures provided independent endpoints, and
both profiles had automatic reconnect disabled so the configured exit action
was authoritative.

In run A, the Settings window saved `Close a tab after a normal PuTTY exit`
off and `Close a tab after an unexpected exit when reconnect is off` on. Both
tree items were checked and `Connect checked` opened owned PuTTY PIDs
20932/16580. After revalidating each PID's application parent and structured
port argument, the acceptance harness ended Alpha with exit code 0. The app
retained both tabs and rendered Alpha as `Disconnected` while Beta remained
`Connected`. Ending Beta with exit code 23 then removed only the Beta tab;
the disconnected Alpha tab survived.

Run B used fresh fixture ports and saved the exact inverse settings through the
same UI. Owned PuTTY PIDs 20452/8904 connected. Ending Alpha with exit code 0
removed only its tab and preserved connected Beta. Ending Beta with exit code
23 retained the Beta tab as `Disconnected`. This completes all four
normal/unexpected × retain/close branches while also proving that a close
action does not remove the unrelated sibling.

The second application closed cleanly, and a settings-only process restart
showed the normal checkbox still on, the unexpected checkbox still off, and
zero restored sessions as configured. Each fixture logged `CLOSED 0`; all four
transcripts and stderr files were empty. Every controlled application,
terminal, and fixture process exited, while unrelated PuTTY PIDs 71360 and
73992 remained alive.

The controlled exit-code injection directly exercises the application adapter's
documented classification boundary: code 0 is normal and any nonzero code is
unexpected. Core lifecycle scenarios independently cover the same policy
matrix, reconnect precedence, unavailable reconnect degradation, and
reconnect cancellation.

[Machine-readable exit-policy acceptance summary](../artifacts/native-acceptance/exit-policy-20260725/acceptance-summary.json)

## Startup, discovery, and hosting failure isolation: 2026-07-25

The exact portable executable from `0.1.0-failure-isolation-final` was copied
to a disposable portable workspace. Its 71,836,248-byte EXE had SHA-256
`9ea143cefbbddd74c1fa5b304f871b9bad1c4e5b5715957ae15c7b77b130a8d7`.
The package manifest contained 10 independently rechecked entries with zero
mismatches.

A Raw loopback fixture on port 44160 kept PuTTY PID 44796 connected while three
deterministic native-host faults ran beside it:

| Fault | Fixture PID | Result |
| --- | ---: | --- |
| Exit before exposing a window | 58376 | Exit code 23; tab showed `The terminal window could not be found.` |
| Stay alive without a window | 17952 | The 15-second discovery bound ended and cleaned the process; tab showed `The terminal window could not be found.` |
| Expose an incompatible `HwndWrapper` window | 75816 | The built-in PuTTY backend rejected the wrong native class; tab showed `The terminal window could not be hosted.` |
| Retry the incompatible window | 68488 | Retry created a fresh process, rejected it independently, and cleaned it |

The healthy native window remained a class `PuTTY`, `WS_CHILD` HWND
`0x1551012` under host `0x5B05C2`, with style `0x54E40000`. It stayed connected
through every fault and the Retry generation. All four failure processes were
gone afterward.

The discovery host now uses a process-local dark Win32 class instead of the
system `STATIC` brush. Failed/exited sessions hide that native surface and
render a responsive themed state pane. In the exact-package Columns capture,
the application uses its custom caption, the white Windows outline and native
host surfaces are absent, and every narrow pane keeps its `Retry` and `Close`
actions visible:

[Exact-package failure-isolation columns](../artifacts/native-acceptance/failure-isolation-final-package-20260725/failure-columns-exact-package.png)

Closing the application through its accessible custom caption ended application
PID 32256, healthy PuTTY PID 44796, and fixture PID 53960. The fixture reported
`READY 44160` followed by `CLOSED 0`; transcript and stderr remained empty.
Unrelated PuTTY PIDs 71360 and 73992 remained alive. A simultaneously running
preview of the byte-identical EXE also reported no standard caption style and
`DWMWA_NCRENDERING_ENABLED=FALSE`.

[Machine-readable failure-isolation acceptance summary](../artifacts/native-acceptance/failure-isolation-final-package-20260725/acceptance-summary.json)

## KiTTY launch, embed, detach, and reattach: 2026-07-25

The exact `0.1.0-kitty-compatibility-final` portable EXE was copied into a
disposable portable workspace. The 71,836,568-byte executable had SHA-256
`906b1679724f5ba8164b2438ec591f3d41bd775e314d6911acff2d548c98ee94`;
all 10 package-manifest entries independently matched.

KiTTY 0.76.1.13 came from its
[official GitHub release](https://github.com/cyd01/KiTTY/releases/tag/v0.76.1.13).
The 5,990,117-byte release archive matched the published SHA-256
`768d93e616c0dd8918c08d317da3857d37a5328daff5c7115b40700913773965`.
The disposable `kitty_portable.exe` was 784,896 bytes with SHA-256
`5b51a46c1d7bb81fbe2a0f8d2911db2e5c3cc2fb6edae8d2de2ee1f687ac5b88`.

The packaged application launched KiTTY PID 14504 with structured arguments
`-raw 127.0.0.1 -P 45361`. Its real class-`KiTTY` HWND `0x1E0514` became a
`WS_CHILD` with style `0x54E40000` beneath application HWND `0x2905C6` and
reported `Connected`. A direct native-surface capture showed the loopback
fixture banner and prompt:

[Exact-package KiTTY terminal surface](../artifacts/native-acceptance/kitty-compatibility-final-package-20260725/kitty-exact-package-terminal.png)

Detaching removed the wrapper tab while preserving the same PID, HWND, and TCP
connection. The native window returned to parent `0x0`, restored style
`0x14EF0000`, and remained visible. The themed Attach dialog then exposed one
row with `14504 · KiTTY`, handle `0x1E0514`, canonical
`TerminalBackendId = kitty`, and display name `KiTTY`:

[Backend-aware KiTTY attach dialog](../artifacts/native-acceptance/kitty-compatibility-final-package-20260725/kitty-attach-dialog.png)

Attaching that row restored the same HWND as `WS_CHILD` beneath the same
application root, kept status `Connected`, and did not create another fixture
connection. Closing the application detached rather than ended the now-external
KiTTY process. The acceptance harness then closed only that controlled KiTTY
through its own confirmation; the fixture reported `READY 45361` and
`CLOSED 0`, with empty transcript and stderr. Unrelated PuTTY PIDs 71360 and
73992 remained alive.

The regression found during this run was metadata rather than native hosting:
an adopted KiTTY window previously inherited the default PuTTY backend ID.
Discovery now resolves the native class through the backend catalog and carries
that identity into the ephemeral attached profile. The Windows adapter suite
locks the case-insensitive class mapping, unknown-class rejection, and
backend-aware chooser metadata.

[Machine-readable KiTTY acceptance summary](../artifacts/native-acceptance/kitty-compatibility-final-package-20260725/acceptance-summary.json)

## Recursive selected-folder multi-connect: 2026-07-25

The exact `0.1.0-nested-folder-connect-final` portable EXE was copied into a
disposable portable workspace. Its 71,836,583-byte executable had SHA-256
`df98de27685802df4ba59a598f985fd8e88d3a40b0ef596ea51e35828696cccc`;
all 10 package-manifest entries independently matched.

The server tree contained three folder levels:
`Production / London / Core`. `Root Gateway`, `London Edge`, and `Core Router`
were enabled at the root, child, and grandchild levels respectively.
`Core Standby` shared the deepest folder but had
`Include in checked and folder multi-connect` disabled.

UI Automation selected only the `Production` folder and invoked the normal
toolbar Connect button. It did not check individual profiles or use
`Connect checked`. The application opened tabs `Core Router`, `London Edge`,
and `Root Gateway`, each at `Connected`, and showed the exact result
`Opened 3 session(s); 1 disabled.` No tab or process existed for
`Core Standby`.

Three distinct PuTTY processes (PIDs 76856, 74228, and 45284) connected to the
same three-client Raw fixture. Their class-`PuTTY` HWNDs `0x2A07E8`,
`0x70137A`, and `0x4904F6` were visible `WS_CHILD` descendants of application
HWND `0x4E1140`. The three 339×592 host panes were non-overlapping columns,
and the native fixture titles proved three independent accepted connections:

[Recursive folder Connect in Columns layout](../artifacts/native-acceptance/nested-folder-connect-final-package-20260725/nested-folder-connect-columns.png)

The fixture logged `CONNECTED 1`, `CONNECTED 2`, and `CONNECTED 3`. Closing the
application through its custom caption ended all three owned PuTTY processes
and the fixture. It then reported three zero-byte closures and
`COMPLETE 3 0`; transcript and stderr were empty. Unrelated PuTTY PIDs 71360
and 73992 remained alive.

The Core planner now has a dedicated three-level regression as well as the
native run. It proves selecting the root includes every enabled descendant,
selecting the child excludes the root profile, deep disabled profiles are
reported but omitted, and ordering remains deterministic.

[Machine-readable nested-folder acceptance summary](../artifacts/native-acceptance/nested-folder-connect-final-package-20260725/acceptance-summary.json)

## Edge docking and mixed-tree restore: 2026-07-25

The exact `0.1.0-dock-targeting-final-v3` portable executable was 71,840,822
bytes with SHA-256
`31c01aba1f99f0c8328c308b381c6587fd8b604f749089a137813789fc408bba`.
All 10 package-manifest entries independently matched, and the fresh
container build/runtime, 22 Core scenario groups, 27 named Core checks,
Windows adapter executable, formatting, and source-safety gates passed.

Three saved Raw sessions connected as independent embedded PuTTY processes.
UI Automation selected `Core Router` and invoked the final package's direct
**Left of**, **Right of**, **Above**, and **Below** commands relative to
`Root Gateway`. Each command persisted and exposed its exact status:

- `Docked Core Router left of Root Gateway.`
- `Docked Core Router right of Root Gateway.`
- `Docked Core Router top of Root Gateway.`
- `Docked Core Router bottom of Root Gateway.`

No global input was injected. The pointer path uses the same dock/save/rollback
transaction, while its pure targeting regression covers all four edges, nested
leaf rectangles, splitter gaps, the dragged pane, invalid coordinates, and the
single-pane fallback.

A diagnostic restart initially exposed a separate defect: rendering the first
restored terminal normalized the saved tree against only that one session and
discarded leaves that had not launched yet. Progressive restore now renders a
transient current-session tree without committing it. A Windows adapter
regression locks that behavior.

The final exact package then restored the original three stable session IDs,
active tab, row root, nested column branch, and both saved 0.5 ratios. Fresh
PuTTY PIDs 55364, 16580, and 74208 were all visible native child windows with
geometry:

- 1068×331 at 527,258;
- 546×330 at 527,559; and
- 546×330 at 1049,559.

This proves the mixed tree survived complete process replacement rather than
falling back to columns. All controlled applications, fixtures, and terminal
processes closed afterward; unrelated PuTTY PIDs 71360 and 73992 remained
alive. Literal pointer preview/drop capture and asymmetric splitter resizing
remain in the visual matrix.

[Restored mixed dock tree](../artifacts/native-acceptance/dock-targeting-final-v3-package-20260725/dock-mixed-nested-restored.png)

[Machine-readable docking acceptance summary](../artifacts/native-acceptance/dock-targeting-final-v3-package-20260725/acceptance-summary.json)

## Direct Sessions navigation and visibility persistence: 2026-07-26

> **UI changed in design pass; re-verification pending**: the toolbar Start and Sessions… buttons, the navigator's Sessions… button and the status-bar Appearance control were removed; the options are in Settings > Appearance. The evidence below is historical and was not re-run.

The exact `0.1.0-session-navigator-final-v2` portable executable was
71,841,534 bytes with SHA-256
`8ca746b7ec86fa3841814753f68697359673abd2a40d305180fbbbd589a855c1`.
All 10 package-manifest entries independently matched. The pinned Docker gate,
warning-free Release build, 22 Core scenario groups, 27 named Core checks,
Windows adapter executable, formatting, and source-safety scan all passed.

The first immutable candidate was deliberately retained after acceptance found
that its ComboBox option containers announced a view-model type. The `v2`
candidate binds each container's automation name to its session title and its
help text to current status. The exact package exposed `Open sessions` with
three ordered, enabled options:

- `Core Router` — `Connected`;
- `London Edge` — `Connected`;
- `Root Gateway` — `Connected`.

UI Automation expanded the box and selected each title without global input.
In Single layout, the corresponding tab became the only selected tab and
exactly one distinct class-`PuTTY` native child became visible:

- `Core Router`: PID 31756 / HWND `0x6604F6`;
- `Root Gateway`: PID 67748 / HWND `0x470814`;
- `London Edge`: PID 78832 / HWND `0x6913DE`.

The Appearance dialog then saved `showSessionNavigator=false`. After a complete
application/PuTTY restart, the three sessions reconnected and the navigator
remained absent. The always-visible status-bar Appearance control restored the
preference to `true`; after another complete restart, all three accessible
options reappeared and `London Edge` remained selected. A nine-connection Raw
fixture proves that all three generations used fresh terminal processes.

The final exact preview uses application PID 73404 / HWND `0x88137A` with
PuTTY PIDs 36680, 76740, and 77764. Its custom caption has no standard Windows
caption style. A full-window capture found zero white-ish pixels among all
4,476 perimeter pixels, while unrelated PuTTY PIDs 71360 and 73992 remained
alive:

[Restored themed Sessions navigator](../artifacts/native-acceptance/session-navigator-final-v2-package-20260726/session-navigator-restored.png)

[Machine-readable Sessions navigator acceptance summary](../artifacts/native-acceptance/session-navigator-final-v2-package-20260726/acceptance-summary.json)

## Dedicated PuTTY system menu and current border audit: 2026-07-26

> **UI changed in design pass; re-verification pending**: the header `PuTTY system menu` and Detach buttons were removed; both are items of the per-tab actions menu. The evidence below is historical and was not re-run.

The exact `0.1.0-winmenu-final-v4` portable executable was 71,842,230 bytes
with SHA-256
`0b03847acf43f020a6cc1b5feb3c87996bfa16f6708f4b458e5f6c611410d615`.
All 10 package-manifest entries independently matched. The pinned Docker gate,
warning-free Release build, 22 Core scenario groups, 27 named Core checks,
Windows adapter executable, formatting, and source-safety scan all passed.

The selected-session header exposed an accessible
`PuTTY system menu` button. It was disabled with no connected terminal and
enabled beside Detach after `Root Gateway` connected through controlled PuTTY
PID 17716 / HWND `0x620832`. Invoking it through UI Automation opened a real
class-`#32768` native menu. Its bounds started at `1386,248`, exactly the
button's bottom-left anchor.

Acceptance of the preserved `v3` candidate exposed a cross-process popup-owner
defect: `TrackPopupMenuEx` used the embedded PuTTY HWND as owner and returned
without displaying the menu. In `v4`, the NMT application HWND owns the popup,
while any chosen system command is still posted only to the selected PuTTY
HWND. The test dismissed the popup with a handle-targeted cancel message.
The cursor remained at `1431,935`; no foreground switch or global input was
used.

The exact preview remains open as application PID 75808 / HWND `0xBD116C`.
Windows reports `DWMWA_NCRENDERING_ENABLED` as false, retaining the invisible
six-pixel resize hit area without drawing the system outline. A 1320×780
full-window capture found zero white-ish pixels among all 4,196 perimeter
pixels:

[Dedicated WinMenu and borderless custom chrome](../artifacts/native-acceptance/winmenu-final-v4-package-20260726/winmenu-connected-preview.png)

Unrelated PuTTY PIDs 71360 and 73992 remained untouched.

[Machine-readable WinMenu acceptance summary](../artifacts/native-acceptance/winmenu-final-v4-package-20260726/acceptance-summary.json)

## Search-result and ancestor-folder highlighting: 2026-07-26

The exact `0.1.0-search-highlight-final-v2` portable executable was
71,842,910 bytes with SHA-256
`24cdc80ff622cd71fdd3a7f29aeafaf3741ff781aa0cd4e2bef0ed8ed8831a77`.
All 10 package-manifest entries independently matched. The pinned Docker gate,
warning-free Release build, 22 Core scenario groups, 27 named Core checks,
Windows adapter executable, formatting, and source-safety scan all passed.

The portable workspace contained three nested folders and three profiles.
UI Automation set the accessible `Search servers` field to `router` without
moving the cursor or injecting global input. The visible tree became exactly:

- `Production` — `Contains matching sessions`;
- `London` — `Contains matching sessions`;
- `Core` — `Contains matching sessions`;
- `Core Router` — `router.example.net. Matches the current search.`

Each ancestor used a themed accent edge, while the direct server used both the
accent edge and alternate surface. Clearing the search restored all six tree
items with no search status. A padded ` gateway.example.net ` query then proved
trimmed profile-detail matching before `router` was restored for the live
preview. The Windows adapter regression separately proves that transient
result expansion does not change the folder models.

The first immutable package was deliberately retained after its screenshot
exposed a separate styling defect: disabled WinMenu and Detach controls used
white stock button chrome. The `v2` candidate gives every ordinary button a
theme-owned shared template. All four corner samples on both disabled header
buttons are now dark `#232932`, and zero of the 3,876 full-window perimeter
pixels are white-ish:

[Accessible search results and themed disabled controls](../artifacts/native-acceptance/search-highlight-final-v2-package-20260726/search-router-highlight.png)

The exact preview remains open as application PID 53112 / HWND `0x7C12CE`.
It launched no terminal process; unrelated PuTTY PIDs 71360 and 73992, plus
the existing controlled acceptance PID 17716, remained untouched.

[Machine-readable search acceptance summary](../artifacts/native-acceptance/search-highlight-final-v2-package-20260726/acceptance-summary.json)

## Exact script line-ending delivery: 2026-07-26

The exact `0.1.0-script-line-endings-final` portable executable was
71,842,895 bytes with SHA-256
`cec49941a70080db626f774cc5863dd786980153f24a8b38f93a5e2785542c8e`.
All 10 package-manifest entries independently matched. The pinned Docker gate,
warning-free Release build, 22 Core scenario groups, 27 named Core checks,
Windows adapter executable, formatting, and source-safety scan all passed.

Coverage was strengthened at two deterministic layers. Core now applies the
trailing-blank fixture independently to CRLF, LF-only, and CR-only input. The
Windows adapter sends `LF-A\n\nLF-B\nFINAL` through the real compiler,
executor, backend capability policy, session-generation validation, terminal
key mapping, and targeted `PuttyWindowMessenger`. It receives exactly three
Enter key-down/key-up pairs. The last five native messages are only
`WM_CHAR` values spelling `FINAL`, proving no final Enter was synthesized.

The exact package then loaded a portable profile whose startup script contained
22 characters: four LF and zero CR, ending with two LF characters:

```text
LF-ONLY-A\n\nLF-ONLY-B\n\n
```

UI Automation selected `Line Ending Fixture` and invoked Connect without
moving the cursor or injecting input. Owned PuTTY PID 78488 / HWND `0x3C11FE`
connected as a visible embedded class-`PuTTY` child. Its Raw `Auto` line
discipline encodes Enter as CRLF, so the four source terminators were expected
to produce four CRLF pairs. The fixture captured exactly these 26 bytes:

```text
4C 46 2D 4F 4E 4C 59 2D 41 0D 0A 0D 0A
4C 46 2D 4F 4E 4C 59 2D 42 0D 0A 0D 0A
```

The two final CRLF pairs prove the last submitted line and its trailing blank
line both survived. This complements the earlier forced-off line-discipline
run, where PuTTY encoded each Enter as CR and delivered `FINAL-Q` without any
terminator. NmTputty preserves logical Enter placement while PuTTY retains
control of its configured wire encoding.

[Live LF-only and trailing-blank delivery](../artifacts/native-acceptance/script-line-endings-final-package-20260726/lf-only-trailing-blank-live.png)

The exact preview remains open as application PID 29524 / HWND `0x7013DE`.
User PuTTY PIDs 71360 and 73992, plus existing controlled acceptance PID
17716, remained untouched.

[Machine-readable line-ending acceptance summary](../artifacts/native-acceptance/script-line-endings-final-package-20260726/acceptance-summary.json)

## Persistent and accessible tab ordering: 2026-07-26

The exact `0.1.0-tab-order-final` portable executable was 71,844,713
bytes with SHA-256
`1fdcd14af519a4a34797bead305ef7df7314ae28b034b23e4a04c14c33999c3e`.
All 10 package-manifest entries independently matched. The pinned Docker gate,
warning-free Release build, 23 Core scenario groups, 27 named Core checks,
Windows adapter executable, formatting, and source-safety scan all passed.

Core now plans pointer drops across every strip boundary and adjacent
earlier/later moves with explicit first/last clamping and stale-index
rejection. The WPF drag handler and two accessible Session-menu commands,
`Move selected tab left` and `Move selected tab right`, feed the same
`MoveSessionAsync` transaction. It keeps the moved tab selected, captures the
new stable-ID order, saves it, and restores the prior live and persisted order
if saving fails.

The exact package restored three controlled Raw sessions in this initial
order:

```text
Order Alpha | Order Beta | Order Gamma
```

UI Automation invoked the new commands by their exact automation IDs without
moving the cursor, injecting input, or requesting foreground activation. The
visible tab strip and saved schema-4 document agreed after each transition:

```text
Move left         -> Order Beta | Order Alpha | Order Gamma
Move right        -> Order Alpha | Order Beta | Order Gamma
Move right to end -> Order Alpha | Order Gamma | Order Beta
```

At the final position, Move Left remained enabled and Move Right was disabled.
The selected Beta stable ID remained
`45000000-0000-0000-0000-000000000102`.

The first application generation and its three owned PuTTY processes then
closed through the normal Exit workflow. Restart opened three fresh PuTTY
processes and fixture connections. UI Automation reported exactly
`Order Alpha`, `Order Gamma`, `Order Beta`; all three were Connected and Beta
was still selected. Every second-generation class-`PuTTY` HWND was rooted
beneath application HWND `0x3711EC`, with only the selected Beta terminal
visible. PuTTY PIDs 17716, 71360, 73992, and 78488 that predated this run
remained alive.

[Restored persistent tab order](../artifacts/native-acceptance/tab-order-final-package-20260726/tab-order-restored.png)

The exact preview remains open as application PID 48168 / HWND `0x3711EC`
with controlled PuTTY PIDs 73424, 77452, and 77500.

[Machine-readable tab-order acceptance summary](../artifacts/native-acceptance/tab-order-final-package-20260726/acceptance-summary.json)

## Persistent Send Script target checkboxes: 2026-07-26

The official MTPuTTY changelog records that its Send Script dialog saves
checkbox state. NMT PuTTY now persists the equivalent choice per stable open
session rather than by mutable title or shared profile.

The exact `0.1.0-script-target-persistence-final` portable executable was
71,846,628 bytes with SHA-256
`84c87e8a9c6cfda242070cde326a07fc57bda267e410fc4b7f75a2d7f4ef56d4`.
All 10 package-manifest entries independently matched. The pinned Docker gate,
warning-free Release build, 23 Core scenario groups, 28 named Core checks,
Windows adapter executable, formatting, and source-safety scan all passed.

The first exact-package run loaded three controlled Raw sessions from a
schema-4 workspace containing no `includeInBroadcast` fields. The initial
dialog reported all three targets checked, proving the safe legacy default.
UI Automation then used only the target checkbox's `TogglePattern` to clear
`Script Gamma`. The workspace was saved immediately as schema 5 with these
stable-ID values:

```text
Script Alpha | 46000000-0000-0000-0000-000000000101 | true
Script Beta  | 46000000-0000-0000-0000-000000000102 | true
Script Gamma | 46000000-0000-0000-0000-000000000103 | false
```

Closing and reopening the dialog in the same process retained
`On / On / Off`. A normal application exit closed only that generation's
three owned PuTTY processes. Restart created three fresh embedded PuTTY
processes and restored the same stable IDs, active session, and
`On / On / Off` checkbox states. The dialog remained fully themed and a
2,696-pixel perimeter scan found no white-ish pixels. No script was sent, the
fixture transcript remained empty, and no global input, cursor movement, or
foreground-activation API was used.

[Restored Send Script target selection](../artifacts/native-acceptance/script-target-persistence-final-package-20260726/script-target-selection-restored.png)

The exact preview remains open as application PID 53100 / HWND `0x1090C92`
with dialog HWND `0x11603E8`, controlled PuTTY PIDs 31052, 48172, and 56580,
and loopback fixture PID 13720. Pre-existing PuTTY PIDs 17716, 71360, 73424,
73992, 77452, 77500, and 78488 remained untouched.

[Machine-readable Send Script target acceptance summary](../artifacts/native-acceptance/script-target-persistence-final-package-20260726/acceptance-summary.json)

## Automation caller isolation hardening: 2026-07-26

The official MTPuTTY product page specifically promises that a frozen terminal
does not freeze automation in other tabs. A source audit found that NMT PuTTY's
nominally concurrent workers could begin inline when an async sink completed
synchronously. The first native delivery could therefore run on WPF's caller
thread and delay creation of the other workers until its window timeout.

`TerminalAutomationExecutor` now starts every delivery worker on the thread
pool. A deterministic Core barrier holds the first target inside its sink,
proves the second target completes while the first remains blocked, and proves
the blocked call is not running on the caller thread. A second phase leaves the
first target blocked indefinitely: it alone reports
`terminal.automation.delivery_timeout`, while its sibling completes. The
Windows adapter regression pumps a real WPF dispatcher and proves background
session resolution, generation validation, and line-ending delivery still
complete through that bridge.

The exact `0.1.0-automation-isolation-final-v3` portable executable was
71,846,799 bytes with SHA-256
`d908a90a77ff7d8c97b95e81a02c56025e2416ab06da2319f6997275c8a834b6`.
All 10 package-manifest entries independently matched. Docker image
`nmtputty:automation-isolation-final-v3` passed the pinned SDK build, format,
Core, source-safety, three-file publish, and runtime gates. The local
warning-free Release build, all 23 Core scenario groups / 28 named checks, and
every Windows adapter check also passed.

The adapter suite then created two real message-only HWNDs on independent
message threads. In phase one, one window procedure blocked on its first
character while the healthy window received the complete
`native-isolation` payload; only then was the blocked receiver released and
both outcomes completed. In phase two, the receiver remained blocked beyond
the native timeout. Windows returned error 1460, the adapter classified it as
a timeout, the executor reported only that target as
`terminal.automation.delivery_timeout`, and the healthy receiver again
completed. This closes acceptance F06 without visible windows. No live
application, PuTTY, fixture, cursor, keyboard, or foreground state was changed.

[Exact-package manifest](../artifacts/packages/0.1.0-automation-isolation-final-v3/SHA256SUMS.txt)

[Machine-readable automation-isolation summary](../artifacts/native-acceptance/automation-isolation-final-v3-package-20260726/acceptance-summary.json)

## Headless reconnect, docking, and HWND soak: 2026-07-26

Acceptance H06 requires repeated open/close, docking, and reconnect work with
before/after resource metrics. The new headless stages exercise those
boundaries without interacting with the user's desktop.

The lifecycle coordinator received 128 unexpected-exit requests released
concurrently. Its tracked adapter observed 129 owned starts, 128 attempt
cleanups, a maximum of exactly one active resource set, and one session cleanup
when eight disposal requests raced at the end. Every request returned to
`Running`; disposal ended with zero tracked resources. Separately, 512
left/right/top/bottom dock moves repeatedly normalized an eight-session tree.
Every intermediate tree retained all eight unique stable IDs and valid ratios;
removing all sessions left no stale split branch.

The Windows adapter then ran 64 complete native cycles. Each cycle created a
new STA message thread and message-only HWND, delivered one targeted character
through `PuttyWindowMessenger`, closed and joined the thread, unregistered its
class, and proved `IsWindow` false. After forced collection, measured resources
were:

```text
USER objects     7 -> 7
Process handles  327 -> 316
Process threads  17 -> 17
Surviving HWNDs  0 of 64
```

The exact `0.1.0-headless-soak-final` portable executable was 71,846,746
bytes with SHA-256
`41b4129ca2cfd5766ffec9a78330a9d7820ccdd57f5270ec63fc04762599f33b`.
All 10 package-manifest entries independently matched. The warning-free
Release build, 23 Core scenario groups / 28 named checks, every Windows
adapter check, formatting, source-safety scan, and Docker gate passed.

This is real native handle evidence but not the whole of H06. A final isolated-
desktop run must still repeat actual PuTTY process launch/discovery,
`HwndHost` reparenting, rendered docking, reconnect, and close while recording
process and resource metrics. No live NMT PuTTY or PuTTY process, visible HWND,
cursor, keyboard, or foreground state was changed by this headless stage.

[Exact-package manifest](../artifacts/packages/0.1.0-headless-soak-final/SHA256SUMS.txt)

[Machine-readable headless-soak summary](../artifacts/native-acceptance/headless-soak-final-package-20260726/acceptance-summary.json)

## Isolated-desktop PuTTY/HwndHost soak: 2026-07-26

> **UI changed in design pass; re-verification pending**: soak actions that used header buttons now go through the tab actions overflow menu or the command palette. The evidence below is historical and was not re-run.

The remaining H06 work ran on a newly created, non-interactive Windows desktop.
The harness never called a desktop-switch, foreground-activation, or global
input API. It enumerated only that desktop, used targeted `WM_CLOSE`, and
terminated only child process identities captured beneath an NMT process that
the same run launched. The application window was found on the isolated
desktop and absent from the harness desktop in all four runs.

The first exact-package diagnostic found a real defect: the prior
`Process.Exited` registration path retained approximately one process handle
per reconnect. Across four eight-reconnect samples, process-handle deltas were
`+12, +9, +8, +9` while thread and USER/GDI counts remained stable. The native
host now uses one reusable dispatcher exit poller per terminal host, avoiding a
new OS-backed exit registration for every process generation. The acceptance
harness also rejects positive post-warm-up handle drift greater than two, so
that original slope cannot pass.

The exact `0.1.0-isolated-desktop-soak-final` portable package then completed:

- four fresh NMT launches and normal code-0 shutdowns;
- three real embedded PuTTY 0.84 children per launch;
- four persisted nested geometries covering left, right, top, and bottom;
- 32 unexpected child terminations and replacement generations, eight in
  each NMT process;
- 44 accepted loopback connections with fixture exit code 0;
- immediate invalidation of every retired HWND and all 12 final child HWNDs;
- no NMT or PuTTY PID beyond the pre-run process sets after cleanup.

The four NMT before/after measurements were:

```text
Layout                       Handles  Settled drift  Threads  USER  GDI
left with right rows         760->756      -5          0       0    0
right with left rows         758->761       0          0      +1    0
top with bottom columns      754->753      -3          0      +1    0
bottom with top columns      756->758       0          0       0    0
```

The exact executable is 71,847,037 bytes with SHA-256
`de955b3b7c3e351553676ae7d14213046dd4a435a9171593e3630c85f61319f8`.
The tested PuTTY executable reports release 0.84 and SHA-256
`4119bec97bcf2a736f7769d22dc745d8a398a278bd403e53ec2dd2dd0217a6ae`.
The run used x64 Windows `10.0.26200` and .NET `8.0.29`. This completes H06
for the current candidate; mixed-DPI and other rows remain governed by their
own acceptance cases.

Final gates passed with zero Release warnings/errors, 23 Core scenario groups,
28 named Core checks, every Windows adapter check, formatting, the expanded
source-safety scan (including desktop switching), all 10 package-manifest
entries, and the pinned Docker build/runtime. The resulting Docker image is
tagged `nmtputty:isolated-desktop-soak-final`.

[Exact-package manifest](../artifacts/packages/0.1.0-isolated-desktop-soak-final/SHA256SUMS.txt)

[Machine-readable isolated-desktop summary](../artifacts/native-acceptance/isolated-desktop-soak-final-v7-package-20260726/acceptance-summary.json)

## Asymmetric dock-ratio restart: 2026-07-26

The same isolated-desktop harness then exercised each edge tree twice. Its
first process received an asymmetric root and nested ratio; its second process
started from the workspace written by the first, with no external rewrite
between runs. The authoritative loopback connection sequence maps each native
PuTTY HWND to its stable session slot, and structural edge checks prevent the
temporary balanced restore tree from satisfying the persisted-tree assertion.

```text
Layout                       Root       Nested     Initial/restart result
left with right rows         0.34       0.68       exact / exact
right with left rows         0.66       0.32       exact / exact
top with bottom columns      0.38       0.64       exact / exact
bottom with top columns      0.62       0.36       exact / exact
```

All eight rendered client shares matched to four decimal places, all 16 saved
ratio observations matched the schema-5 values exactly, eight reconnects and
32 loopback connections completed, every NMT process exited with code 0, and no
new NMT or PuTTY PID survived. This closes asymmetric persisted/restart
coverage; the literal splitter-pointer gesture remains a separate visual
acceptance item.

[Machine-readable ratio-restart summary](../artifacts/native-acceptance/dock-ratio-restart-diagnostic-package-20260726/acceptance-summary.json)

## Accessible splitter resize and restart: 2026-07-26

The exact `0.1.0-splitter-transform-final` portable executable is 71,851,197
bytes with SHA-256
`283373fe9d0c4a107440aef61a8742e40f7d4a19d42e7301712c88df7eed2ac0`.
The acceptance harness used WPF's UI Automation Transform provider against
real `GridSplitter` peers on a newly created non-interactive Windows desktop.
It did not switch desktops, activate a foreground window, move the cursor, or
inject global keyboard/pointer input.

Each of the four asymmetric dock trees ran in an initial process and a paired
fresh restart. On every initial run the root splitter moved 44 pixels and then
reversed by 44 pixels, restoring the seed geometry and saved seed ratios. The
root was then committed by 68 pixels and the orthogonal nested splitter by 52
pixels. This covered both splitter orientations at both tree depths:

```text
Layout                       Saved root  Saved nested
left with right rows          0.393963     0.762128
right with left rows          0.714059     0.400626
top with bottom columns       0.486698     0.681493
bottom with top columns       0.726135     0.401112
```

Schema-5 JSON contained each committed pair, and the paired restart reproduced
the same saved tree and rendered client shares with three fresh embedded PuTTY
processes. Two additional startup runs exercised tiled layouts directly.
Transform moved the first Columns splitter by 48 horizontal pixels and saved
weights `0.371611 / 0.295056 / 0.333333`; it moved the first Rows splitter by
48 vertical pixels and saved
`0.410095 / 0.257098 / 0.332808`. All three native PuTTY HWNDs retained their
identity across each tiled resize.

In total, eight dock launches, two tiled launches, four unexpected-child
reconnects, and 34 loopback connections completed. Every controlled
application exited with code 0, the fixture exited with code 0, all final
native child HWNDs were invalidated, and no NMT or PuTTY PID survived beyond
the pre-run sets. The warning-free Release build, 23 Core scenario groups, 28
named Core checks, every Windows adapter check, formatting, package-content
validation, and source-safety scan passed. The pinned Docker build/runtime gate
also passed as image `nmtputty:splitter-transform-final`. Literal
physical-pointer resize and cancel repetition remains a visual acceptance item.

[Exact-package manifest](../artifacts/packages/0.1.0-splitter-transform-final/SHA256SUMS.txt)

[Machine-readable splitter-transform summary](../artifacts/native-acceptance/splitter-transform-final-package-20260726/acceptance-summary.json)

## Native multi-monitor custom-frame placement: 2026-07-26

The exact `0.1.0-monitor-placement-final` portable executable is 71,852,168
bytes with SHA-256
`9d814346c02e8df986fe1978794039ce80bdd7e355ebc7f249712cb1dd35a81b`.
The package replaces the WPF shell's unused monitor-placement model with a
real compatibility path: legacy WPF bounds remain valid input, then a clean
shutdown captures the native `WINDOWPLACEMENT` normal rectangle and current
monitor device ID. Restarts apply that rectangle only through
`SetWindowPlacement`, while a saved maximized state is delayed until
`Window.Loaded` so the custom frame's monitor-work-area hook is already active.

The first exact diagnostic caught why that ordering matters. Maximizing inside
`SourceInitialized` occurred before the hook and produced an oversized
`-2567,-7 2574×1454` frame. After moving the maximize transition to `Loaded`,
the final package completed five isolated application generations and nine
placement observations across two attached 2560×1440, 96-DPI displays:

```text
Stage                         Bounds                    Monitor
legacy migration              -2480,80  1100×700        DISPLAY2
native normal restart         -2480,80  1100×700        DISPLAY2
maximize                      -2560,0   2560×1392       DISPLAY2
restore                       -2480,80  1100×700        DISPLAY2
maximized before close        -2560,0   2560×1392       DISPLAY2
maximized restart             -2560,0   2560×1392       DISPLAY2
restored restart              -2480,80  1100×700        DISPLAY2
removed-monitor seed          100000,100000 1100×700    REMOVED-NMT
repaired placement            1460,692  1100×700        DISPLAY1
```

The saved normal rectangle and `\\.\DISPLAY2` device ID survived every normal,
maximized, restore, and restart transition. The impossible removed-monitor
seed was placed fully inside `DISPLAY1`'s work area by Windows and the next
normal shutdown replaced the stale ID with `\\.\DISPLAY1`. Every observation
reported window DPI 96 and a custom-frame style of `0x160F0000` or
`0x170F0000`; the standard caption bits remained absent.

The same exact-package run also repeated eight dock launches, two tiled
splitter launches, four unexpected-child reconnects, and 34 loopback
connections. All controlled applications and the fixture exited with code 0,
all native child HWNDs were invalidated, and no NMT or PuTTY PID survived
beyond the pre-run sets. No desktop switch, foreground activation, cursor
movement, or global keyboard/pointer input occurred.

The warning-free Release build, 23 Core scenario groups, 28 named Core checks,
every Windows adapter check, formatting, source-safety and 10-entry manifest
validation passed. The pinned Docker build/runtime passed as
`nmtputty:monitor-placement-final`. Both available displays used 96 DPI, so
movement between different scale factors remains D09 work rather than being
inferred from same-DPI evidence.

[Exact-package manifest](../artifacts/packages/0.1.0-monitor-placement-final/SHA256SUMS.txt)

[Machine-readable monitor-placement summary](../artifacts/native-acceptance/monitor-placement-final-package-20260726/acceptance-summary.json)

## Native raised-edge removal: 2026-07-26

The earlier custom frame removed the WPF outline and disabled DWM non-client
rendering, but its resizable HWND still carried `WS_THICKFRAME` and
`WS_EX_WINDOWEDGE`. Some Windows configurations render that combination as a
pale one-pixel outer rim. `WindowChromeBoundsManager` now strips the native
thick, raised, and client edge drawing flags and filters subsequent
`WM_STYLECHANGING` notifications so WPF cannot restore them.

The exact 71,852,751-byte portable executable from
`0.1.0-white-border-hidden`
(`5009EEC874637A0B608AC1D3CEA87457D043E8AA40C6E3A2466365E3BBEF80EF`,
SHA-256) opened as PID 50520 / HWND `0xE011B6`. Its normal style was
`0x160B0000` and extended style was `0x00040000`: no standard caption,
`WS_THICKFRAME`, `WS_EX_WINDOWEDGE`, or `WS_EX_CLIENTEDGE` remained. DWM
reported non-client rendering disabled.

The retained six-pixel `WindowChrome` hit area returned `HTLEFT`,
`HTRIGHT`, `HTTOP`, `HTBOTTOM`, and `HTTOPLEFT` on the corresponding probes;
the custom titlebar returned `HTCAPTION`. Maximize produced the exact
`0,0 2560×1392` monitor work area, and restore returned to exact
`660,306 1240×780` bounds without restoring any removed style.

A later development preview hardens the result for configurations that still
composite a pale edge around a nominally borderless resizable HWND. The shared
window manager now requests square DWM corners and applies a rectangular
`SetWindowRgn` matching the client-visible window on creation and every
`WM_SIZE`. Native inspection of `0.1.0-border-region-preview` found the exact
`1240×780` region in normal state and the exact `2560×1392` work-area region
when maximized; restore and all resize/caption hit tests remained intact. This
is the preview currently intended for visual confirmation.

A targeted `PrintWindow` capture of the byte-identical preview contained zero
white-ish pixels across all 4,036 perimeter pixels. The warning-free isolated
solution build, 23 Core scenario groups, 28 named Core checks, every Windows
adapter check, formatting, source-safety scan, three-file portable inventory,
and all 10 package manifest entries passed. No global input, foreground
activation, cursor movement, desktop switch, or protected process termination
was used.

Follow-up preview `0.1.0-border-edge-hidden-v2` closes the remaining dialog
and activation-state seam. It also strips and filters `WS_BORDER`,
`WS_DLGFRAME`, `WS_EX_DLGMODALFRAME`, and `WS_EX_STATICEDGE`. PID 82848
reported zero standard or extended frame flags and an exact `1240×780`
rectangular region after a no-activation resize. Native hit testing still
returned `HTLEFT`, `HTRIGHT`, `HTTOP`, `HTBOTTOM`, `HTTOPLEFT`, and
`HTCAPTION`. A live-screen sample of 1,482 unobstructed top/right edge pixels
contained no white-ish pixel. All 24 Core scenario groups, 28 named checks,
every application adapter check, formatting, and the forbidden global-input
scan passed. The 72,077,482-byte preview executable has SHA-256
`1AC817119122371BAE316D524E135DFFF4D5C6E5D785B14DFCAA57B280CC147D`.

[Exact-package frame capture](../artifacts/native-acceptance/white-border-hidden-final-20260726/white-border-hidden-exact-package.png)

[Exact-package manifest](../artifacts/packages/0.1.0-white-border-hidden/SHA256SUMS.txt)

[Machine-readable frame summary](../artifacts/native-acceptance/white-border-hidden-final-20260726/acceptance-summary.json)

## Accessible server-tree move and restart: 2026-07-26

> **UI changed in design pass; re-verification pending**: the sidebar Move… button was removed; Move to folder… is in the tree context menu, Server menu and command palette. The evidence below is historical and was not re-run.

The server tree previously exposed reparenting only through pointer drag/drop,
even though Core already provided cycle-safe move operations and atomic
save/rollback. The sidebar now keeps an accessible **Move…** action beside
search, with matching main-menu and context-menu commands. Its themed dialog
lists full ancestor paths and uses the same transaction as pointer drop.

The exact 71,857,852-byte portable executable from
`0.1.0-tree-move-final`
(`FFA2F9AD1149B5F14E7DB9590C8D4E6B90C95DE7E860CEC7537E43CA9A4C7FF4`,
SHA-256) completed two tree-specific generations on an isolated desktop.
UI Automation selected `Move Alpha`, invoked the always-visible action, and
observed:

```text
Top level
Current / Moving Folder
Current / Moving Folder / Child
Target
Target / Nested
```

`Current`, the profile's existing location, was absent. Selecting
`Target / Nested` persisted profile
`2a9f7286-ec61-4944-a527-f369006fcc76` beneath folder
`3437a140-bf8f-477c-a5d5-85996d505ed4`; the rebuilt tree kept the profile
selected and exposed `Nested` as its UI parent.

The same generation selected `Moving Folder`. Its only destinations were
`Top level`, `Target`, and `Target / Nested`: current parent `Current`, the
moving folder itself, and its child were absent. Selecting `Target` persisted
folder `0d0268f8-6514-493a-b7cb-afba0758bce0` beneath
`4709af53-d16c-4857-a628-f5b9cbc70b0f`, retained selection, and rendered
`Target` as its UI parent. A fresh application generation reproduced both
parents and no longer offered `Target / Nested` as the profile's destination.
Both application HWNDs exited normally and were invalidated.

The same exact-package run completed four dock launches, four controlled
unexpected-child reconnects, and 16 loopback fixture connections. The fixture
exited with code 0 and empty stderr; no new NMT or PuTTY process survived.
No global input, foreground activation, cursor movement, or desktop switch was
used.

The warning-free Release build, 24 Core scenario groups, 28 named Core checks,
every Windows adapter check, formatting, source-safety scan, three-file
portable inventory, and all 10 manifest entries passed. The pinned container
build and runtime passed as `nmtputty:tree-move-final`, image ID
`sha256:5e10c88d55722afe5a068d93398722b3c8f592b067961fcfd499032eeb5237be`.
Core separately proves identity-preserving rollback for rejected and
exceptional folder/profile saves.

[Exact-package manifest](../artifacts/packages/0.1.0-tree-move-final/SHA256SUMS.txt)

[Machine-readable tree-move summary](../artifacts/native-acceptance/tree-move-final-package-20260726/acceptance-summary.json)

## Theme selection and restart persistence: 2026-07-26

> **UI changed in design pass; re-verification pending**: the Appearance dialog is now the Appearance category of the unified Settings window. The evidence below is historical and was not re-run.

The theme preference was previously editable through Settings and direct View
commands, but neither the View menu nor the always-visible Appearance workflow
communicated a single current selection. Appearance now includes a themed,
accessible System/Light/Dark/Custom list. Saving its theme and shell
preferences is one rollback-capable workspace transaction, while the View
menu mirrors the normalized theme with one exclusive check.

The exact 71,858,680-byte portable executable from
`0.1.0-theme-restart-final`
(`2AC629E778CD653A1210902D8E9B8CA5E032233123A4F566F623D29A1E46CAB6`,
SHA-256) completed three theme application generations. Targeted UI
Automation selected only controls belonging to each exact-package PID; it used
no global keyboard/pointer input, foreground API, or desktop switch.

The first generation started Dark, captured the complete main window and
Appearance dialog, selected Light, and captured both again. A fresh process
restored Light and exposed exactly one selected `Light` list item. It then
selected Dark and System; on this host System resolved to the Windows dark app
preference. A third process restored System and again exposed exactly one
selected `System` item. Final JSON retained `"theme": "System"`.

Every one of the twelve captures contained large exact runs of the expected
semantic `WindowBrush` and `SurfaceBrush` colours. Dark-resolved main windows
contained 562,491 exact `#15191F` window pixels and at least 336,085 exact
`#1E242C` surface pixels. Their Appearance dialogs contained 272,171 and
28,202 exact pixels respectively. All dark-resolved main/dialog perimeters
contained zero white-ish pixels. Light captures similarly contained the exact
`#F4F6F9` and `#FFFFFF` resources; their pale perimeter is intentional theme
content rather than native frame chrome.

The same exact-package run completed four isolated dock launches, four
controlled reconnects, and 16 loopback PuTTY connections before the visible
theme captures. The fixture exited with code 0 and empty stderr; no new NMT or
PuTTY process survived. The warning-free Release build, 24 Core scenario
groups, 28 named checks, every Windows adapter check, formatting,
source-safety, three-file portable inventory, and all 10 manifest entries
passed. The pinned container build and runtime passed as
`nmtputty:theme-restart-final`, image ID
`sha256:c45aa935acadfcce8581f676116fcc57ebf46a814eff7aeea8bcf324404778cb`.

[Dark Appearance capture](../artifacts/native-acceptance/theme-restart-final-package-20260726/dark-initial-appearance.png)

[Light Appearance capture](../artifacts/native-acceptance/theme-restart-final-package-20260726/light-selected-appearance.png)

[Exact-package manifest](../artifacts/packages/0.1.0-theme-restart-final/SHA256SUMS.txt)

[Machine-readable theme summary](../artifacts/native-acceptance/theme-restart-final-package-20260726/acceptance-summary.json)

## Tab close visibility and shared confirmation: 2026-07-26

> **UI changed in design pass; re-verification pending**: the close-button option is now in Settings > Appearance. The evidence below is historical and was not re-run.

The exact 71,858,675-byte portable executable from
`0.1.0-tab-close-final`
(`8C8B21E61EFEB5FD5BDD90AD3282D37BA68C15B235D2EE8A653021A6C5BBD78F`,
SHA-256) completed three visible application generations against controlled
Raw PuTTY sessions. Stable automation metadata was added to the Appearance
preference and each tab close button.

The first generation exposed two close buttons, disabled the preference
through the themed Appearance dialog, and exposed zero buttons. A fresh
process restored zero, then re-enabled the preference and exposed both
buttons. Invoking Beta's button opened the custom close prompt: `No` preserved
both live terminal processes and tabs, while a second invocation followed by
`Yes` ended only Beta PID 51512 and retained Alpha PID 71544. A final process
restored only Alpha's stable session ID and exactly one close button. Final
JSON retained `"showTabCloseButtons": true`.

All five 1240×780 captures had zero white pixels among their 4,036 perimeter
pixels. The same exact-package run completed four isolated dock launches, four
controlled reconnects, and 21 total fixture connections. All seven application
generations exited with code 0, the fixture exited with code 0 and empty
stderr, and no new NMT or PuTTY process survived. It used no global input,
foreground activation, or desktop switch. The pinned container build and
runtime passed as `nmtputty:tab-close-final`, image ID
`sha256:bd87b61fda6813d20eccb7ead1a493ccb170deecf10d98d9ed080a0dfe302cc1`.

The visible button and the tab strip's middle-button handler call the same
`CloseSessionAsync` confirmation/lifecycle transaction. This run deliberately
did not synthesize a physical middle click or move the user's pointer, so that
literal gesture remains pending.

[Buttons shown](../artifacts/native-acceptance/tab-close-final-package-20260726/tab-close-buttons-shown.png)

[Buttons hidden](../artifacts/native-acceptance/tab-close-final-package-20260726/tab-close-buttons-hidden.png)

[Exact-package manifest](../artifacts/packages/0.1.0-tab-close-final/SHA256SUMS.txt)

[Machine-readable tab-close summary](../artifacts/native-acceptance/tab-close-final-package-20260726/acceptance-summary.json)

## Active and inactive tab state in every theme: 2026-07-26

The exact 71,858,992-byte portable executable from
`0.1.0-tab-tones-final`
(`528AB0FACA5968683E2C0FAD24FB82581EE780E5790907FFEF87B3A79C462D00`,
SHA-256) restored two controlled Raw sessions. UI Automation selected each tab
to map it to a distinct embedded PuTTY process, then the harness ended only
PID 57072. PID 53772 remained connected while the ended session retained its
tab as disconnected.

The session container now exposes `ItemStatus` plus state-and-status help text,
so the indicator does not rely on colour alone. The live values were:

```text
Tone Active   ItemStatus=Connected
              HelpText=Active terminal session. Connected
Tone Inactive ItemStatus=Disconnected
              HelpText=Inactive terminal session. Disconnected
```

Targeted 1240×780 captures then exercised every selectable theme without
restarting either session:

| Theme | Resolved palette | Active success | Inactive muted |
| --- | --- | --- | --- |
| Dark | Dark | 32 exact `#56D364` pixels | 32 exact `#A8B2C1` pixels |
| Light | Light | 32 exact `#22863A` pixels | 32 exact `#667284` pixels |
| Custom | Custom | 32 exact `#34D399` pixels | 32 exact `#C4A7E7` pixels |
| System | Dark on this host | 32 exact `#56D364` pixels | 32 exact `#A8B2C1` pixels |

The deliberately purple Custom palette proved that both tones come from
semantic theme resources rather than fixed colours. Dark, Custom, and
dark-resolved System captures retained zero white perimeter pixels; Light's
pale perimeter was its intentional `#F4F6F9` theme background.

The same exact-package run completed four isolated dock launches, four
controlled reconnects, and 18 total fixture connections. Every application
exited with code 0, the fixture exited with code 0 and empty stderr, and no new
NMT or PuTTY process survived. No global input, foreground activation, or
desktop switch was used. The warning-free build, 24 Core scenario groups, 28
named checks, Windows adapter suite, formatting, source-safety, three-file
portable inventory, and all 10 manifest entries passed. The pinned container
build/runtime passed as `nmtputty:tab-tones-final`, image ID
`sha256:ed57cbe90e134d143e80518170ebaf08c6f52bbb7de7f1d7a8cb164fb6d2f4e2`.

[Dark state capture](../artifacts/native-acceptance/tab-tones-final-package-20260726/tab-tones-dark.png)

[Custom state capture](../artifacts/native-acceptance/tab-tones-final-package-20260726/tab-tones-custom.png)

[Exact-package manifest](../artifacts/packages/0.1.0-tab-tones-final/SHA256SUMS.txt)

[Machine-readable tab-tone summary](../artifacts/native-acceptance/tab-tones-final-package-20260726/acceptance-summary.json)

## Standalone PuTTY configuration and invalid-path repair: 2026-07-26

The exact 71,859,060-byte portable executable from
`0.1.0-putty-configuration-final`
(`25800DE33A850EEC50A515C09C9914C99C2837723EAF19C466494A77F5668FAE`,
SHA-256) completed two visible application generations. The Tools command and
PuTTY path editor now expose stable automation IDs.

The configured generation invoked `PuTTY configuration…` through UI
Automation with no open NMT session. It created controlled PID 58128 with one
visible top-level window titled `PuTTY Configuration`, class
`PuTTYConfigBox`. Only its neutral 466×32 title-bar strip was retained as
image evidence so the user's PuTTY saved-session list was not captured.
Targeted `WM_CLOSE` ended the process and invalidated the HWND; the NMT
generation then exited with code 0.

The repair generation seeded an existing `invalid-putty.txt` as both legacy
and backend-specific configured paths. Because explicit invalid paths no
longer fall back to another installation, the Tools action opened Settings
with that exact value still present. Save produced the themed
`Choose an existing putty.exe.` prompt, Settings remained open for correction,
and no new PuTTY process appeared. After dismissing the prompt and cancelling
Settings, the second NMT generation also exited with code 0.

The same exact-package run first completed four isolated dock launches, four
controlled reconnects, and 16 loopback fixture connections. The fixture
exited with code 0 and empty stderr; no new NMT or PuTTY process survived.
No global input, foreground activation, or desktop switch was used. The
warning-free build, 24 Core scenario groups, 28 named checks, Windows adapter
suite, formatting, source-safety, three-file portable inventory, and all 10
manifest entries passed. The pinned container build/runtime passed as
`nmtputty:putty-configuration-final`, image ID
`sha256:e4deae37017d7dec0f6d77110896c434ee60a157d6725c7f55eb132ed1d7258a`.

[PuTTY Configuration title bar](../artifacts/native-acceptance/putty-configuration-final-package-20260726/putty-configuration-titlebar.png)

[Invalid-path validation prompt](../artifacts/native-acceptance/putty-configuration-final-package-20260726/putty-configuration-invalid-path.png)

[Exact-package manifest](../artifacts/packages/0.1.0-putty-configuration-final/SHA256SUMS.txt)

[Machine-readable configuration summary](../artifacts/native-acceptance/putty-configuration-final-package-20260726/acceptance-summary.json)

## Odd/even Reset Layout and restart persistence: 2026-07-26

The exact 71,859,088-byte portable executable from
`0.1.0-reset-layout-final`
(`BC78273D19E5BB13C243373BDAEDBCB0673C9F2222BF8E7690A6B7FFC3726001`,
SHA-256) completed four reset-specific application generations. The nested
View command now exposes a stable automation ID and help text.

The harness seeded three- and four-session all-column trees with `0.82` ratios
and waited until those genuinely skewed saved layouts replaced the transient
progressive-restore frame. Invoking Reset through UI Automation then produced:

| Scenario | Live client-area ratio | Identity during reset | Restart |
| --- | --- | --- | --- |
| 3 sessions | `1.01` largest/smallest | all 3 PIDs and HWNDs unchanged | fresh PIDs, same stable-ID tree, `1.01` |
| 4 sessions | `1.00` largest/smallest | all 4 PIDs and HWNDs unchanged | fresh PIDs, same stable-ID tree, `1.00` |

Every client rectangle was positive and non-overlapping. The reset trees were
persisted before capture; all four application generations exited with code 0
and invalidated their final 3/3/4/4 hosted HWNDs. Core separately proves that
the balance planner preserves order and uniqueness, gives every leaf equal
mathematical area, and reaches minimum depth for every count from 1 through
32.

The same exact-package run first completed four isolated dock launches and
four controlled reconnects, for 30 total fixture connections. The fixture
exited with code 0 and empty stderr; no new NMT or PuTTY process survived.
No global input, foreground activation, or desktop switch was used. The
warning-free build, 24 Core scenario groups, 28 named checks, Windows adapter
suite, formatting, source-safety, three-file portable inventory, and all 10
manifest entries passed. The pinned container build/runtime passed as
`nmtputty:reset-layout-final`, image ID
`sha256:520d3544dc97ac19c859538a319eaeef66a1fb1ca807892122baba9a8df0a200`.

[Odd reset capture](../artifacts/native-acceptance/reset-layout-final-v3-package-20260726/reset-layout-odd.png)

[Even reset capture](../artifacts/native-acceptance/reset-layout-final-v3-package-20260726/reset-layout-even.png)

[Exact-package manifest](../artifacts/packages/0.1.0-reset-layout-final/SHA256SUMS.txt)

[Machine-readable reset summary](../artifacts/native-acceptance/reset-layout-final-v3-package-20260726/acceptance-summary.json)

## Hotkey configuration and selected-terminal focus: 2026-07-26

> **UI changed in design pass; re-verification pending**: the Hotkeys window was removed; hotkeys are edited in Settings > Hotkeys. The evidence below is historical and was not re-run.

The exact 71,860,886-byte portable executable from
`0.1.0-hotkey-focus-final`
(`5805900BB0566CD05A6A9A9535B91B111CFCC5597262F2A5C0375AB584EB3782`,
SHA-256) completed four isolated dock generations, four controlled reconnects,
and two focus-specific application generations. The loopback fixture accepted
all 20 expected connections, exited with code 0, and wrote empty stderr.

The focus-specific harness assigned a UI Automation worker to the newly
created non-input desktop before initializing its dispatcher. Through the real
always-visible Hotkeys action it changed the selected-terminal binding from
`Ctrl+F12` to `Ctrl+F11`; the workspace persisted the normalized value and a
fresh application/PuTTY generation exposed `Ctrl+F11` in the same editor.

For each generation, the harness focused the WPF shell and deliberately
cleared only the selected PuTTY UI thread's focus while remaining on the
isolated desktop. Invoking the real Focus terminal action then produced:

| Generation | Focus transition | Native identity | Shutdown |
| --- | --- | --- | --- |
| configure | `0x0` → exact selected PuTTY HWND | both PIDs/HWNDs unchanged | exit 0; both HWNDs invalidated |
| restart | `0x0` → exact selected PuTTY HWND | both fresh PIDs/HWNDs unchanged | exit 0; both HWNDs invalidated |

The product repeats HWND/PID/class validation, temporarily attaches only the
NMT and selected PuTTY input queues, verifies `SetFocus` reached the target,
and detaches in `finally`. It never activates a foreground window. The router
adapter checks independently prove foreign-process and injected events pass
through, exact modifiers are required, a held key runs once, the corresponding
release remains consumed, rebinding clears state, duplicate runtime chords are
deterministic, and only attached `Running` terminal processes are in scope.

No global input, foreground activation, or desktop switch was used. No new NMT
or PuTTY process survived. The warning-free build, 24 Core scenario groups, 28
named checks, Windows adapter suite, formatting, source-safety scan, exact
three-file portable inventory, and all 10 manifest entries passed. The pinned
container build/runtime passed as `nmtputty:hotkey-focus-final`, image ID
`sha256:0d9b84b79824ac447ea355a5888478a95fe70ebfaffc4ec38863f21fffa7c97a`.
A literal hardware chord remains pending because this run intentionally
generated no input.

[Exact-package manifest](../artifacts/packages/0.1.0-hotkey-focus-final/SHA256SUMS.txt)

[Machine-readable hotkey/focus summary](../artifacts/native-acceptance/hotkey-focus-final-package-20260726/acceptance-summary.json)

## Native terminal font/colour settings and saved-session restart: 2026-07-26

> **UI changed in design pass; re-verification pending**: the header Terminal settings button was removed; the action is in the tab actions menu and Session menu. The evidence below is historical and was not re-run.

The exact 71,862,106-byte portable executable from
`0.1.0-terminal-settings-final`
(`C24B270F15A5B708B4807E162B6E923434E93E27CDA65E53259866BEF3F9DC95`,
SHA-256) completed four isolated dock generations, four controlled reconnects,
and two terminal-settings generations. The loopback fixture accepted all 18
expected connections, exited with code 0, and wrote empty stderr.

The selected-session header exposed the enabled accessible
`Change selected terminal settings` action and its help text. The product
enumerated PuTTY's system menu at runtime, normalized its labels, required one
enabled `Change Settings` match, revalidated the terminal, and posted the
resolved command only to the selected HWND. PuTTY PID 53096 opened a top-level
class-`PuTTYConfigBox` window titled `PuTTY Reconfiguration`; the bounded
automation trees contained 39 initial controls, 46 Appearance controls, 88
Font-dialog controls, and 74 Colours-page controls.

The isolated UI Automation worker then produced:

| Stage | Font | Default background | Identity |
| --- | --- | --- | --- |
| Before edit | Courier New, 10-point | `0,0,0` | selected hosted PuTTY |
| Applied and reopened | Consolas, 12-point | `18,24,32` | same PID and HWND |
| Disposable saved session | `Font=Consolas`, `FontHeight=12` | `Colour2=18,24,32` | registry write observed |
| Fresh NMT/PuTTY restart | Consolas, 12-point | `18,24,32` | fresh application and terminal PIDs |

The native Font and Windows Colour dialogs were confirmed through their
specific HWNDs and numeric child controls. Apply closed Reconfiguration, and
opening it again showed the exact live values before the save. The acceptance
harness copied default PuTTY settings into a random alphanumeric session,
overrode only its disposable loopback endpoint, saved the appearance values,
then deleted the entire temporary key in `finally`; a separate post-run check
confirmed the key was absent. It did not serialize the names or values of
existing user sessions.

All six application generations exited with code 0, every owned PuTTY process
and hosted HWND was invalidated, and no new NMT or PuTTY PID survived. No
global input, foreground activation, or desktop switch was used. The
warning-free source build, 24 Core scenario groups, 28 named checks, Windows
adapter suite, whitespace formatting, source-safety scan, exact three-file
portable inventory, and all 10 manifest entries passed. The pinned container
build/runtime passed as `nmtputty:terminal-settings-final`, image ID
`sha256:8f1ebed67d795a9188f7bc382a26f9c1b09afc998cde31395dfdc6df5c83b3b0`.

[Exact-package manifest](../artifacts/packages/0.1.0-terminal-settings-final/SHA256SUMS.txt)

[Machine-readable terminal-settings summary](../artifacts/native-acceptance/terminal-settings-final-package-20260726/acceptance-summary.json)

## Ephemeral Quick Connect lifecycle and empty restart: 2026-07-26

> **UI changed in design pass; re-verification pending**: the toolbar protocol, host, port and username fields moved into the Quick connect flyout. The evidence below is historical and was not re-run.

The exact 71,864,330-byte portable executable from
`0.1.0-quick-connect-final`
(`6697C406D6CBDE96438ABB0BE07354CC316E258FF94B0C06979A26B2F415D8B7`,
SHA-256) completed four isolated dock generations, four controlled reconnects,
and the dedicated two-connection B08 workflow. The loopback fixture accepted
all 18 expected connections, exited with code 0, and wrote empty stderr.

The toolbar now gives protocol, host, port, username, and Open stable
automation IDs, names, and task-specific help. An STA UI Automation worker
assigned to the isolated desktop selected **Raw**, wrote
`127.0.0.1:15207`, left username empty, and invoked the real
`Open quick connection` action twice. The application exposed collision-safe
tabs `127.0.0.1` and `127.0.0.1 (2)` backed by distinct PuTTY PIDs
11788/52180 and HWNDs `0x2C2063A`/`0x93149E`.

The workspace began empty and still contained zero profiles, legacy open
profile IDs, open-session records, and dock layout while both terminals were
live. Targeted `WM_CLOSE` exited NMT with code 0 and invalidated both owned
PIDs/HWNDs. The saved document then had:

| Field | After quit | After fresh restart |
| --- | ---: | ---: |
| Profiles | 0 | 0 |
| Legacy open profile IDs | 0 | 0 |
| Open sessions | 0 | 0 |
| Active session | absent | absent |
| Dock layout | absent | absent |

The fresh application PID 74672 opened on the same isolated desktop, exposed
the accessible `No open sessions` state for two stable seconds, created no
hosted PuTTY window or fixture connection, and exited with code 0.
`OpenSessionPersistencePolicy` now derives both open-session records and dock
normalization from saved, relaunchable profile references; this closes the
previous path that could leave ephemeral Quick Connect IDs in an otherwise
empty dock tree.

No global input, foreground activation, or desktop switch was used, and no new
NMT or PuTTY process survived. The warning-free build, 24 Core scenario
groups, 28 named checks, Windows adapter suite, formatting and source-safety
scans, exact three-file portable/ZIP inventories, and all 10 manifest entries
passed. The pinned container build/runtime passed as
`nmtputty:quick-connect-final`, image ID
`sha256:481868448677a4a863624e441812ede6293dadff4f3f0598f6f7983aeb4c92eb`.

[Exact-package manifest](../artifacts/packages/0.1.0-quick-connect-final/SHA256SUMS.txt)

[Machine-readable Quick Connect summary](../artifacts/native-acceptance/quick-connect-final-package-v2-20260726/acceptance-summary.json)

## Independent tab rename and restart persistence: 2026-07-26

> **UI changed in design pass; re-verification pending**: the header Rename button was removed; Rename is in the per-tab actions menu and Session menu. The evidence below is historical and was not re-run.

The exact 71,864,786-byte portable executable from
`0.1.0-tab-rename-final`
(`BE67DED012A19FDF053FAAA66FFD316668E6AA9C4615006D2194D12FECCD75BD`,
SHA-256) completed four isolated dock generations, four controlled reconnects,
the two-connection B08 Quick Connect workflow, and the four-connection E02
rename workflow. The loopback fixture accepted all 22 expected connections,
exited with code 0, and wrote empty stderr.

The selected-session header now exposes a compact `Rename selected tab`
action with task-specific help, and the themed dialog exposes stable title,
Rename, and Cancel automation IDs. The isolated STA UI Automation worker
seeded two open sessions referencing the same saved profile, selected
`Rename Alpha`, invoked that action, wrote `Alpha Renamed`, and invoked the
real Rename button. The workspace replacement was observed before application
exit and contained:

| Field | Durable value |
| --- | --- |
| Saved profile | `Rename Profile` (unchanged) |
| Session titles | `Alpha Renamed`, `Rename Beta` |
| Session IDs | both original stable IDs, original order |
| Active session | renamed Alpha session |

The first NMT generation exited with code 0 and invalidated PuTTY PIDs
82220/83016 and their hosted HWNDs. A fresh application generation restored
both accessible titles with the same stable session IDs and created fresh
PuTTY PIDs 81728/83528. It also exited with code 0 and invalidated both native
windows. The product now saves a rename immediately and restores the prior
live title/projection if that store write fails.

The same exact-package run reconfirmed that two Quick Connect tabs leave no
profile, open-session, active-session, or dock-layout residue. No global input,
foreground activation, or desktop switch was used, and no new NMT or PuTTY
process survived. The changed projects built with zero warnings/errors; all
24 Core scenario groups, 28 named checks, Windows adapter checks, formatting,
source-safety and detached-async scans passed. The exact portable and ZIP
inventories each contained only `LICENSE.txt`, `nmtputty.exe`, and
`portable.marker`; all 10 manifest entries independently matched. The pinned
container build/runtime passed as `nmtputty:tab-rename-final`, image ID
`sha256:53a663d7a23c782ce2cb1a2169db23f0277fa0e60742417b5b42450eadf8afe2`.

[Exact-package manifest](../artifacts/packages/0.1.0-tab-rename-final/SHA256SUMS.txt)

[Machine-readable rename summary](../artifacts/native-acceptance/tab-rename-final-package-20260726/acceptance-summary.json)

## Complete stable session-state restart: 2026-07-26

The exact 71,864,853-byte portable executable from
`0.1.0-session-restore-final`
(`553FF4810ECBB64F2AD02CD5AEBB22AB177BD1F247F10EA627FCEC3FA6667B26`,
SHA-256) completed four isolated dock generations, four controlled reconnects,
the B08 Quick Connect workflow, the E02 rename workflow, and a dedicated
D05/E06/F16 two-generation restore workflow. The loopback fixture accepted all
28 expected connections, exited with code 0, and wrote empty stderr.

The dedicated workspace deliberately made every durable relationship
observable rather than relying on profile insertion order:

| Durable field | Seed and both restored generations |
| --- | --- |
| Visible title order | `Beta Custom`, `Gamma Custom`, `Alpha Custom` |
| Active tab | `Gamma Custom` / its original stable session ID |
| Session → profile references | Beta, Gamma, Alpha profile IDs |
| Send Script choices | `Off / On / Off` |
| Dock tree | top pane with two bottom columns |
| Saved root/nested ratios | `0.38 / 0.64` |

The session strip now exposes stable `Open session tabs` accessibility metadata.
UI Automation read the exact title order and Gamma selection in application
PIDs 83456 and 82232. The first generation hosted PuTTY PIDs
53672/81224/11776; the restart hosted fresh PIDs 76380/75816/54116. Native
client geometry rendered at `0.3788 / 0.6411` in both generations, with every
pane visible, non-overlapping, `WS_CHILD`, rooted in the corresponding NMT
window, and inside its client area. The parsed schema-5 workspace matched the
same stable IDs, order, profile references, titles, active ID, broadcast
choices, exact split tree, and exact saved ratios while live, after the first
quit, while restarted, and after the final quit.

Both NMT generations exited with code 0 and invalidated all six owned terminal
processes and HWNDs. No global input, foreground activation, or desktop switch
was used, and no new NMT or PuTTY process survived. All 24 Core scenario groups,
28 named checks, Windows adapter checks, formatting, source-safety and
detached-async scans passed. The exact portable and ZIP inventories each
contained only `LICENSE.txt`, `nmtputty.exe`, and `portable.marker`; all 10
manifest entries independently matched. The pinned container build/runtime
passed as `nmtputty:session-restore-final`, image ID
`sha256:969671b9b3fe90b3860cbfb719683928a6d1e585825c40fdb015f7979b9f1be6`.

[Exact-package manifest](../artifacts/packages/0.1.0-session-restore-final/SHA256SUMS.txt)

[Machine-readable session-restore summary](../artifacts/native-acceptance/session-restore-final-package-20260726/acceptance-summary.json)

## Selected, broadcast, and complete direct-key delivery: 2026-07-26

> **UI changed in design pass; re-verification pending**: the header special-key selector and the `Send to all` checkbox were replaced by the Send bar Keys keypad and target picker. The evidence below is historical and was not re-run.

The exact 71,865,967-byte portable executable from
`0.1.0-automation-delivery-final`
(`B7363A1AD40839ECFB0BF92B17BBE2C4803F8DA1A743538B65A980C73E9445D7`,
SHA-256) completed the dedicated F01/F02/F03/F12 automation workflow and the
combined H06/B08/E02/D05/E06/F16/F01/F02/F03/F12 regression. The combined
loopback fixture accepted all 30 expected connections, exited with code 0,
and wrote empty stderr.

The toolbar now exposes stable accessibility metadata for `Send script to
sessions`, an always-visible `Special key` selector, and `Send selected special
key`. The Send Script window exposes stable target-list, checkbox, editor,
status, Load, Save, Cancel, and Send automation IDs. Its target-change handler
also reports whether the immediate workspace save succeeded.

Two disposable Raw PuTTY 0.84 sessions forced local editing and echo off and
pinned the cursor, editing, Home/End, and function-key modes. A dedicated
isolated-desktop STA UI Automation worker then proved:

| Delivery | Alpha connection 29 | Beta connection 30 |
| --- | ---: | ---: |
| Checked-target text | `TARGET-ALPHA` plus one Enter (13 bytes) | excluded, 0 bytes |
| Two-target broadcast | `BROADCAST-BOTH` plus Enter and `UNFINISHED` | same 25 bytes |
| Direct selected-session keys | unchanged | all 26 supported keys, 100 bytes |
| Final transcript length | 38 bytes | 125 bytes |
| Final SHA-256 | `E480FDDE5DE2F7457B8914AD41561C43A8D3E2F93EA3C6A1B416092EB2F0BD93` | `5D717CB92AA73010C992F37993D22EA11C735A2F85FB4CF53C40EFDADD0A31CE` |

The broadcast-target change was observed in the schema-5 workspace as
`On / On` before delivery. The unterminated `UNFINISHED` suffix remained
unterminated in both connection-specific transcripts. After selecting Beta,
the worker chose Enter, Escape, Tab, Backspace, Delete, Insert, all four
arrows, Home, End, Page Up, Page Down, and F1–F12 from the real ComboBox and
invoked the real send button after every selection. PuTTY produced the exact
configured byte matrix, including `ESC[11~` through `ESC[14~` for F1–F4 and
the expected VT sequences through F12. Alpha's transcript remained unchanged.

Application PID 81584 and owned PuTTY PIDs 57068/58584 exited normally and
invalidated both hosted HWNDs. Both disposable registry sessions were removed.
No global input, foreground activation, or desktop switch was used, and no new
NMT or PuTTY process survived. The pre-existing border preview remained
running throughout.

Formatting, the warning-free full container build, all 24 Core scenario
groups and 28 named checks, every Windows adapter check, source-safety and
detached-async scans, the exact three-file portable/ZIP inventories, and all
10 manifest entries passed. The 66,464,547-byte portable ZIP has SHA-256
`BB4F74F2C0713297C955CF8CAD1CFC95A44538B48C8C678855956E9784710EC1`.
The pinned Docker build/runtime passed as
`nmtputty:automation-delivery-final`, image ID
`sha256:35bf4521b30c11049388c6b4a4745df81dbfe257ee01bb7cae58b1e331c206bb`.

[Exact-package manifest](../artifacts/packages/0.1.0-automation-delivery-final/SHA256SUMS.txt)

[Machine-readable combined automation summary](../artifacts/native-acceptance/automation-delivery-combined-final-20260726/acceptance-summary.json)

## Ownership-aware detach, close, and quit: 2026-07-26

> **UI changed in design pass; re-verification pending**: the header Detach button was removed; Detach is in the tab actions menu and Session menu. The evidence below is historical and was not re-run.

The exact 71,866,561-byte portable executable from
`0.1.0-ownership-quit-final`
(`09058262F16EF8C0F2F32ED8C371DED7C64555C2DAD22A487137B6CE4D97E6DF`,
SHA-256) passed a dedicated C07/C08/E03/H07 ownership workflow and the
combined H06/B08/E02/D05/E06/F16/F01/F02/F03/F12/C07/C08/E03/H07
regression. The combined loopback fixture accepted all 34 expected
connections, exited with code 0, and wrote empty stderr.

Attach is now an always-visible toolbar action as well as a Session-menu
command. The attach chooser exposes stable window, grid, Refresh, Cancel, and
Attach automation IDs. Detach, Close, themed prompt text, and every dynamically
created OK/Cancel/Yes/No button also expose stable task-specific accessibility
metadata.

Connection 31 began as standalone PuTTY PID 81568/HWND `0x7D015EA`.
Connections 32 and 33 were owned Alpha/Beta sessions in application PID 82008;
connection 34 was the fresh Beta restart:

| Stage | External style | Parent | Root | Identity |
| --- | --- | --- | --- | --- |
| Initial standalone | `0x14EF0000` | `0x0` | `0x7D015EA` | PID 81568 / HWND `0x7D015EA` |
| Attached | `0x54E40000` | `0x1186157A` | NMT `0x1042117E` | unchanged |
| Explicit Detach | `0x14EF0000` | `0x0` | `0x7D015EA` | unchanged |
| External-tab Close | `0x14EF0000` | `0x0` | `0x7D015EA` | unchanged |
| Confirmed app quit | `0x14EF0000` | `0x0` | `0x7D015EA` | unchanged |

The isolated STA worker selected the chooser's exact title/PID row, attached
the external window, and sent Enter. Explicit Detach restored the same visible
top-level HWND; reattaching and sending Enter again produced exact transcript
`0D0D` with SHA-256
`6AD5E2CA49BAF38ED23255A6DA9108C5793E411FA94459EB8BFDCBC9F5CC1B9F`.
No new TCP connection was created.

External-tab Close displayed `detach its external terminal window`; No
preserved the tab, process, HWND relationship, and connection, while Yes
removed only the tab and restored the same standalone window. Owned Alpha
Close displayed `end its terminal process`; No preserved Alpha and every
sibling, while Yes ended only PID 6024/HWND `0x849152C`.

The first quit prompt independently exposed:

```text
Close NMT PuTTY with 2 session tab(s) open?

1 owned terminal process(es) will be ended.

1 externally attached terminal window(s) will be detached and left running.
```

No preserved application PID 82008, owned Beta PID 54052, external PID 81568,
both tabs, both HWND relationships, and both live connections. Repeating close
and choosing Yes exited NMT with code 0, ended Beta, restored the external
window, and persisted only `Ownership Beta`. After the harness closed the
preserved external process, fresh application PID 78856 restored exactly one
Beta tab with fresh PuTTY PID 66988/HWND `0x25A15A2`; its prompt listed one
owned process and no external window, and it also exited with code 0.

All retired/final owned and controlled external processes and HWNDs were
invalidated, the disposable PuTTY session was removed, and no new NMT or PuTTY
process survived. No global input, foreground activation, or desktop switch
was used. The pre-existing border preview remained running.

Formatting, the warning-free full container build, all 24 Core scenario
groups and 28 named checks, every Windows adapter check, source-safety and
detached-async scans, the exact three-file portable/ZIP inventories, and all
10 manifest entries passed. The 66,465,208-byte portable ZIP has SHA-256
`AF0FA78B9E58F9BB5956C4D65385D8E4E0D910B28A9B04A16E233611B9DBA5F4`.
The pinned Docker build/runtime passed as
`nmtputty:ownership-quit-final`, image ID
`sha256:de42336d6cb3bad14e86e6672ad43adeb5557cc83633d00f4dcffdc974608b26`.

[Exact-package manifest](../artifacts/packages/0.1.0-ownership-quit-final/SHA256SUMS.txt)

[Machine-readable dedicated ownership summary](../artifacts/native-acceptance/ownership-quit-final-package-20260726/acceptance-summary.json)

[Machine-readable combined ownership summary](../artifacts/native-acceptance/ownership-quit-combined-final-20260726/acceptance-summary.json)

## Bounded reconnect exhaustion and explicit recovery: 2026-07-26

The exact 71,867,000-byte portable executable from
`0.1.0-retry-exhaustion-final`
(`5C7927A0C3195D13A2BABEBF437E01616DE15C0A27F52944D509C52E5F9D0861`,
SHA-256) passed a dedicated C03/C05 workflow and the combined
H06/B08/E02/D05/E06/F16/F01/F02/F03/F12/C07/C08/E03/H07/C03/C05
regression. The combined loopback fixture accepted all 34 expected
connections, exited with code 0, and wrote empty stderr.

A stateful failure fixture first created a real top-level class-`PuTTY` native
window. The application hosted that initial PID/HWND at `Connected`, then the
harness ended it unexpectedly. With maximum attempts set to 3 and initial
delay set to 250 ms, the product launched exactly three replacement processes.
Each exited with controlled code 23, no attempts overlapped, every failed
process exited, and no native child remained after exhaustion.

The retained tab settled on `The terminal window could not be found.` and
exposed stable accessible failure metadata. Its enabled
`RetryFailedSessionButton` was named `Retry session` and described
`Start this failed terminal session again.` After the fixture state was reset,
invoking that real button created a fresh native generation and returned the
same tab to `Connected`.

The dedicated run used initial PID 82032, failed PIDs 75888/80884/59032, and
recovered PID 78380. The combined run independently used initial PID 83588,
failed PIDs 32444/83204/75572, and recovered PID 76640. Both runs invalidated
all five controlled fixture processes and HWNDs, exited NMT with code 0, left
no new NMT or PuTTY process, and used no global input, foreground activation,
or desktop switch.

All 10 package-manifest hashes and lengths independently matched. The
66,465,579-byte portable ZIP has SHA-256
`E8EF5C862AB4888B91E53568CA5144F01D5C645EA5A5E983CABF064D8F1B39CD`.
The pinned container build and runtime also passed as
`nmtputty:retry-exhaustion-final`, image ID
`sha256:35c3b76a3c6535e4fe861fe576f5ece98d21629087eb98c249413e210818b9c8`.

[Exact-package manifest](../artifacts/packages/0.1.0-retry-exhaustion-final/SHA256SUMS.txt)

[Machine-readable dedicated retry summary](../artifacts/native-acceptance/retry-exhaustion-final-package-20260726/acceptance-summary.json)

[Machine-readable combined retry summary](../artifacts/native-acceptance/retry-exhaustion-combined-final-20260726/acceptance-summary.json)

## Reproducible per-user installer candidate: 2026-07-26

The exact `0.1.0-installer-final-v2` package adds an installed self-contained
publish and a pinned Velopack 1.2.0 release pipeline without changing the
portable storage contract. `VelopackApp` runs before WPF initialization to
handle installer lifecycle arguments; automatic update application remains
disabled until the product has an explicit update policy.

`NmTputty-win-Setup.exe` is 73,664,306 bytes with SHA-256
`642A91E88DF296BE96F542200ED5BB7FC3E914B5DDD83335A12E96F510121947`.
Its non-mutating `--help` path exited 0 and identified Velopack Setup 1.2.0.
The five-file installer output contains Setup, one full package, current and
legacy release indexes, and its asset index. The full package pins x64,
package ID `NmTputty`, AUMID `velopack.NmTputty`, and only a Start-menu
shortcut. It contains the application and license but no `portable.marker`, so
installed mode cannot silently select portable workspace storage.

The package script restored the exact tool-manifest version, validated the
installed two-file input, Setup PE signature, release-index size and SHA-256,
full-package metadata and required entries, and rejected any portable marker.
An independent recursive check then matched all 16 distributed payloads
exactly once against their SHA-256/length manifest.

The exact 71,976,114-byte portable EXE from the same package has SHA-256
`89B51470F67DF79891F432BDC38F3F56E81157134B4DD1C349D8C62ECA8EAC80`.
A separate-desktop B08 run launched application PIDs 77648 and 74516 through
the new entry point, opened two independent Raw PuTTY processes, exited both
application generations normally, restored the accessible empty state, and
left no workspace residue or new NMT/PuTTY process. The fixture accepted both
connections, exited 0, and wrote empty stderr. No global input, foreground
activation, or desktop switch was used.

The warning-free isolated Windows build, all 24 Core scenario groups and 28
named checks, every Windows adapter check, formatting, source-safety scans,
package checks, and pinned container build/runtime passed. The container image
is `nmtputty:installer-final`,
`sha256:5d390b4617975a2450af0981d8bea103324e74a7ac237aa863d3f8536173e47d`.

This candidate was deliberately not installed into the active user's profile.
A disposable standard-user VM must still prove signed Setup installation,
launch from its shortcut, upgrade, storage separation, and uninstall before
stable-release sign-off.

[Exact installer-package manifest](../artifacts/packages/0.1.0-installer-final-v2/SHA256SUMS.txt)

[Machine-readable exact-package startup summary](../artifacts/native-acceptance/installer-final-v2-quick-start-20260726/acceptance-summary.json)

## Replaceable application and installer branding: 2026-07-26

The exact `0.1.0-branding-final-v2` package replaces generic executable
branding with one independent stacked-terminal mark. Its transparent master
PNG remains editable beneath `src/NmTputty.App/Assets`; the deterministic
Windows build script emitted nine ICO frames from 16 through 256 pixels.
The resulting 49,997-byte ICO has SHA-256
`7D2138216710435F5AD297E8869571A9BF7A899CA1D4A4F5D37EF60E41DDDF38`.

The isolated Windows build, portable EXE, framework-dependent EXE, installed
input EXE, and Velopack Setup each produced the same normalized 32-pixel icon
hash:

```text
83CF769F20D75EC51E63A773D9ABD3076579C03A4E72FC63A4C56E4FCE001948
```

`package.ps1` now performs that comparison itself, so a stale or generic icon
in any distribution variant is a packaging failure. The same run retained the
exact three-file portable and five-file installer inventories. All 16
distributed payload hashes and lengths independently matched the recursive
manifest.

The branded portable EXE is 72,076,819 bytes with SHA-256
`314A474FA6EBB0A9D62BAE7E07725A3C891752CB6E1EA47777D8DF94127FA2F7`.
The branded 73,961,622-byte `NmTputty-win-Setup.exe` has SHA-256
`CDF9F882B10ABC13B28C5723C8B492362AA5D3F26CF592F1BBA88627233AEA14`.
It remains deliberately unsigned; signing and a disposable clean-user
install/upgrade/uninstall lifecycle remain release gates.

A separate-desktop B08 run launched application PIDs 47760 and 45820 from the
exact branded portable package and opened PuTTY PIDs 7520 and 82216. Both
application generations exited normally, restart exposed the accessible empty
state, the workspace retained no Quick Connect residue, and no new NMT or
PuTTY process survived. The run used no global input, foreground activation,
or desktop switch.

The warning-free isolated Windows build, all 24 Core scenario groups and 28
named checks, every Windows adapter check, formatting, source-safety and
detached-async scans, package checks, and pinned container build/runtime
passed. The container image is `nmtputty:branding-final`,
`sha256:73774d5883269825ce5d65e91b825c42cfd7987cfe56e3453de4818c83f86f53`.

[Exact branded-package manifest](../artifacts/packages/0.1.0-branding-final-v2/SHA256SUMS.txt)

[Machine-readable branded-package startup summary](../artifacts/native-acceptance/branding-final-v2-quick-start-20260726/acceptance-summary.json)

## Accessible saved-profile create, edit, and delete: 2026-07-26

> **UI changed in design pass; re-verification pending**: Server properties is now sectioned and protocol-driven; folder rename is the Folder properties dialog. The evidence below is historical and was not re-run.

The exact 72,077,285-byte portable executable from
`0.1.0-profile-crud-final`
(`4C7265673989FC6192CFE6A9D98A01DED58670CEAFF20882D43197B1370E7B7F`,
SHA-256) completed a dedicated separate-desktop B01 workflow without starting
PuTTY.

The always-visible toolbar now exposes named Add, Edit, and Delete actions.
The profile editor exposes stable IDs and concise names for all 15 meaningful
controls: display name, folder, PuTTY session, backend, host, protocol, port,
username, arguments, command preview, startup script, automatic login, login
delay, automatic reconnect, and batch inclusion. New profiles visibly select
PuTTY instead of exposing the backing record type to assistive technology.

Application PID 79192 created this saved profile through the real editor:

| Field | Created value | Edited value |
| --- | --- | --- |
| Stable profile ID | `a54c5206-4f6c-4a9d-8584-14547c4dd748` | unchanged |
| Name | `CRUD Alpha` | `CRUD Beta` |
| Backend | PuTTY / `putty` | unchanged |
| Endpoint | Raw `alpha.example.invalid:2201` | Telnet `beta.example.invalid:2202` |
| Username | `alice` | `bob` |
| Extra arguments | `-v` | `-no-antispoof` |
| Startup script | `CREATE` | `UPDATED` |
| Auto reconnect / batch | On / Off | Off / On |

The edit transaction persisted before exit. Fresh application PID 83512
selected `CRUD Beta`, reopened the real editor, and observed every edited value.
It then cancelled without mutation, invoked the visible Delete action, chose
Yes on `Delete server 'CRUD Beta'?`, and chose No on the separate credential
retention prompt. The profile disappeared from both the live tree and parsed
schema-5 workspace. Final application PID 10328 restarted with no folders,
profiles, sessions, active tab, or dock layout. All three application
generations exited with code 0; no new NMT or PuTTY process survived. The run
used no global input, foreground activation, or desktop switch.

The warning-free isolated Windows build, all 24 Core scenario groups and 28
named checks, every Windows adapter check (including the concise backend-choice
regression), formatting, source-safety and detached-async scans, package
branding checks, and pinned container build/runtime passed. All 16 package
payload hashes and lengths independently matched the recursive manifest. The
66,673,743-byte portable ZIP has SHA-256
`3EE9620B3E44C8C2BC82A8251CDFC081F231EAD1A343BC8C1BB0C7AAC2DFFC1A`.
The unsigned 73,962,138-byte Setup has SHA-256
`9C8A2784890DF066939AF28FAECC674AF930700482B96A00EB8430082A887B72`.
The container image is `nmtputty:profile-crud-final`,
`sha256:987287300444c8cbfe65bf311a2baa24938d383c88632f108f1c982bf9d2be91`.

[Exact profile-CRUD package manifest](../artifacts/packages/0.1.0-profile-crud-final/SHA256SUMS.txt)

[Machine-readable profile-CRUD summary](../artifacts/native-acceptance/profile-crud-final-package-20260726/acceptance-summary.json)

## Bounded command palette and shared action routing: 2026-07-26

> **UI changed in design pass; re-verification pending**: the status-bar Appearance button was removed and `Open appearance settings` opens Settings > Appearance rather than a separate dialog. The evidence below is historical and was not re-run.

`ShellCommandDescriptor` now supplies normalized stable IDs, display metadata,
availability, persistence, and confirmation flags. `CommandPaletteSearch`
rejects duplicate IDs, caps the catalog at 256 commands, queries at 128
characters, and results at 100, and applies deterministic all-token matching.
The WPF palette presents a 32-command snapshot; it returns only the selected
stable ID, and `MainWindow` invokes the existing menu/toolbar/hotkey action
registered for that ID.

G16 ran the exact 72,086,174-byte portable executable from
`0.1.0-command-palette-final`
(`E23807B18108EC9DFD11839D33B58FCAAF0B5C3D6B666F1727D7D1D70844132F`,
SHA-256) as PID 71564 / HWND `0xA3515CC` on a separate desktop. Its workspace
hid the main menu, toolbar, sidebar, Sessions navigator, tab close controls,
and start page. The remaining status action exposed **Open command palette**
with shortcut/help metadata and opened HWND `0xA9713F2`. Search, result list,
Run, and Cancel all exposed stable accessible names.

The initial view reported all 32 commands. Searching for Close selected
session retained that unavailable action, reported **Select an open session
first**, and disabled Run. Multi-token search selected **Open appearance
settings** and opened the existing Application appearance dialog at
`0xA9913F2`. Exact-name search selected **Add server** ahead of a second token
match and opened the existing profile editor at `0xA9B13F2`. A deliberately
missing query reported **No matching commands**, selected nothing, and
disabled Run. Both downstream dialogs were cancelled; the parsed workspace
remained empty.

The application exited with code 0. No new PuTTY or NMT process survived, and
the harness used no global input, foreground activation, or desktop switch.
The isolated full-solution build had zero warnings, all 24 Core scenario
groups and 29 named checks passed, every Windows adapter check passed,
formatting and both source-safety scans passed, and all 16 distributed payload
hashes/lengths independently matched the manifest. Docker build/runtime passed
as `nmtputty:command-palette-final`,
`sha256:401510a42b0e91f08d2ab86bf6048ab22069908fcdb4b8c7933a1c8192fbee2e`.
The 66,683,149-byte portable ZIP has SHA-256
`096D7C259040B26368DE69F7749C8C572D0FDAE6F06F0F4CEC399E8BD63BEC8D`;
the unsigned 73,971,379-byte Setup has SHA-256
`6FE90887638C66D49183F84D78353FB6BB9F141ECDD159856CCBF0DAF3B75800`.

[Exact command-palette package manifest](../artifacts/packages/0.1.0-command-palette-final/SHA256SUMS.txt)

[Machine-readable G16 summary](../artifacts/native-acceptance/command-palette-final-v3-package-20260726/acceptance-summary.json)

## Ordered user-defined toolbar actions: 2026-07-26

> **UI changed in design pass; re-verification pending**: the Toolbar editor is now Settings > Toolbar (`ToolbarActionsWindow` was removed) and the Appearance toolbar action opens Settings. The evidence below is historical and was not re-run.

`ToolbarCommandPreferences` now normalizes a maximum of eight unique stable
IDs. Missing legacy data receives the six-action default, an explicit empty
list remains empty, malformed IDs are dropped, and a syntactically valid
unknown ID remains stored. `ToolbarActionsWindow` presents known and unknown
entries in one themed accessible ordered list. Dynamic buttons resolve the
current 33-command registration and availability both when rendered and again
when invoked.

G17 ran the exact 72,092,605-byte portable executable from
`0.1.0-toolbar-actions-final`
(`E50858AA6288D445621609E20066083122A3DFEF69D6C8B85F94223CCD79085C`,
SHA-256) on a separate Windows desktop. Initial application PID 81640 / HWND
`0xA4015CC` rendered `server.add`, the deliberately unavailable
`plugin.missing`, and `tools.appearance` in that order. UI Automation reported
the placeholder disabled while both built-in commands remained enabled.

The always-visible command palette selected **Configure toolbar actions** and
opened editor HWND `0xCD162E`. Its accessible status reported **3 of 8 actions
selected**. The run selected and removed the unavailable entry, added **About
NMT PuTTY**, moved it above Appearance, and saved this exact workspace
sequence:

```text
server.add
help.about
tools.appearance
```

The live toolbar immediately exposed the corresponding established/dynamic
Automation IDs in the same order. Invoking the Appearance button opened the
existing Application appearance dialog, proving the toolbar did not duplicate
or replace command behavior. Initial process exit code was 0. Fresh application
PID 56900 / HWND `0x29F0E38` restored the exact three IDs and names in the same
order, then also exited with code 0. No new NMT or PuTTY process survived. The
harness used no global input, foreground activation, or desktop switch.

The isolated full-solution Release build completed with zero warnings and zero
errors. All 24 Core scenario groups and 29 named checks, every Windows adapter
check, formatting, forbidden-input/focus/desktop-switch and detached-async
scans passed. All 16 package hashes and lengths independently matched the
recursive manifest. The 66,689,587-byte portable ZIP has SHA-256
`DBCC1EF081CC2DB466FA8BBF0A7B8901434730EB7DC58DB791D69FADEAEC6DDA`;
the unsigned 73,977,857-byte Setup has SHA-256
`B36B048A87EF7EE8AC6542562025333C761AC8B623105CAFB743450B36192400`.
The pinned container build/runtime passed as
`nmtputty:toolbar-actions-final`,
`sha256:4aaa6153afcd371186799edd2876961de914dffdd22c547ca611255d1b7cb4d0`.

[Exact toolbar-actions package manifest](../artifacts/packages/0.1.0-toolbar-actions-final/SHA256SUMS.txt)

[Machine-readable G17 summary](../artifacts/native-acceptance/toolbar-actions-final-package-20260726/acceptance-summary.json)

## Bounded connection-source catalog and provenance: 2026-07-26

`IConnectionSource` now exposes a stable bounded descriptor and returns only
immutable, secret-free connection records plus structured diagnostics. Core
caps the catalog at 32 sources, each result at 4,096 records and 64 diagnostics,
validates duplicate item identities with the source's declared comparer, and
materializes only allowlisted endpoint fields. Source records cannot supply
arguments, scripts, credentials, automatic-login state, reconnect settings, or
batch choices.

Schema 6 persists `(connectionSourceId, connectionSourceItemId)` provenance.
Refresh uses that identity to isolate sources, can adopt a compatible legacy
saved-session profile once, preserves every local-only setting and tree
placement, and restores the exact prior live objects if validation or save
fails. Disposable temporary-HKCU adapter checks cover independent PuTTY/KiTTY
descriptors, bounded malformed-record diagnostics, add/adopt/refresh/no-op,
cross-source collision handling, and atomic rollback without reading the user's
real registry sessions.

G18 ran the exact 72,101,307-byte portable executable from
`0.1.0-connection-sources-final-v2`
(`1C84D2278434F7E196A59C1FEE7B661D5302D34B8B8EDF00425B8124E8C16BB8`,
SHA-256) as PID 83412 / HWND `0x61815A2` on a separate Windows desktop.
Searching the shared command palette for **import reload saved sessions**
exposed exactly these independently composed commands:

1. **Import or reload KiTTY sessions**
2. **Import or reload PuTTY sessions**

A second search for stable ID `server.import-putty-sessions` selected the exact
PuTTY command. The discovery-only run deliberately did not invoke either real
registry source. Its schema-6 workspace remained empty, the application exited
with code 0, no PuTTY process started, and no NMT process survived. The harness
used no global input, foreground activation, or desktop switch.

The isolated full-solution Release build completed with zero warnings and zero
errors. All 25 Core scenario groups and 30 named checks, every Windows adapter
check, formatting, forbidden-input/focus/desktop-switch and detached-async
scans passed. All 16 package hashes and lengths independently matched the
recursive manifest. The 66,698,419-byte portable ZIP has SHA-256
`48A50DF522458F3DC3D4350E1EBD431EBF0E5496D1F05F61EA5DD1297A82B3E8`;
the unsigned 73,986,681-byte Setup has SHA-256
`9CBAAA3773A9EEC62D5231C51BD80AB816DE070C513370E24514592DADA6D14A`.
The pinned container build/runtime passed as
`nmtputty:connection-sources-final`,
`sha256:38427ad99b416b4d81deb53846b294e1e23b7996e68713a6f3cef4204c759d5b`.

[Exact connection-sources package manifest](../artifacts/packages/0.1.0-connection-sources-final-v2/SHA256SUMS.txt)

[Machine-readable G18 summary](../artifacts/native-acceptance/connection-sources-final-v2-palette-package-20260726/acceptance-summary.json)

## Bounded protected-credential provider composition: 2026-07-26

`ICredentialProvider` now layers stable non-secret metadata over the existing
`ICredentialVault` operations. `CredentialProviderDescriptor` bounds and
normalizes provider identity/display text. `CredentialProviderCatalog` accepts
at most 16 unique providers, rejects null descriptors and duplicate IDs,
requires an explicitly registered default, and captures the selected descriptor
once. `MainWindow` receives that catalog at construction and routes store,
retrieve, delete, bulk replacement, and automatic delivery through the selected
provider.

The default composition registers `WindowsCredentialManagerProvider`. All
credential entry, bulk update, Settings, deletion, and unavailable text now
comes from the captured descriptor. An adapter regression supplies a custom
provider name and proves every presentation string uses it without retaining
`Windows Credential Manager`; a separate source scan permits that built-in name
only inside its adapter. Existing disposable-lease, real Windows generic
credential round-trip/cleanup, bulk snapshot/rollback, cancellation, and
partial-delivery checks remain green.

The exact 72,103,548-byte portable executable from
`0.1.0-credential-providers-final`
(`56E17B3E8C8063C61D126E3F77F36B50B07A842DB19C1B736307B811AD858B66`,
SHA-256) supplied G19 presentation evidence while repeating H06/B01 on a
separate Windows desktop. Its profile workflow ran application PIDs 80620,
48852, and 77684 across create/edit, restart/reopen, delete, and final empty
restart. The deletion path displayed the descriptor-derived prompt
**Also forget any Windows Credential Manager entries for 1 deleted server(s)?**
and selected **No**, preserving the independent stored-entry choice.

The same exact package also completed four isolated asymmetric layout runs,
12 real PuTTY reconnect replacements, and all 24 expected loopback connections.
The fixture exited with code 0, every application generation exited with code
0, and no new NMT or PuTTY process survived. The harness used no global input,
foreground activation, or desktop switch. Fresh fixture binaries were built
into an isolated output directory so the protected long-running development
fixture did not need to be replaced or terminated.

The isolated full-solution Release build completed with zero warnings and zero
errors. All 26 Core scenario groups and 30 named checks, every Windows adapter
check, formatting, forbidden-input/focus/desktop-switch, detached-async, and
provider-name scans passed. All 16 package hashes and lengths independently
matched the recursive manifest. The 66,700,757-byte portable ZIP has SHA-256
`82789E11E8B7754FD0E27F7B33987DFBB7594D30AD0DB80E3DB68FE002EDB6D6`;
the unsigned 73,988,889-byte Setup has SHA-256
`0BDF201C66001E4BB652661ACDBD2D88E583ABCBA0E2495D0F1A6B5CE88A41E8`.
The pinned container build/runtime passed as
`nmtputty:credential-providers-final`,
`sha256:4fbc8a3db4dfd4eacc04bbb94555760858628d053ed0fd82eedf513d6a42d605`.

[Exact credential-provider package manifest](../artifacts/packages/0.1.0-credential-providers-final/SHA256SUMS.txt)

[Machine-readable credential-provider H06/B01 summary](../artifacts/native-acceptance/credential-providers-final-profile-crud-v2-20260726/acceptance-summary.json)

## Bounded automation-directive provider composition: 2026-07-26

`IAutomationDirectiveProvider`, `AutomationDirectiveDescriptor`, and
`AutomationDirectiveCatalog` now form the source-level G20 syntax boundary.
The catalog accepts at most 32 unique provider IDs/directive names, and one
provider result expands to at most 16 existing text/key/delay steps. Built-in
`_SLEEP` and `_KEY` registrations use the same route as a custom provider.
Compiler validation retains every line, step, key, delay, and total-delay
bound, adds a 1 MiB aggregate compiled-text budget, and redacts directive
arguments and provider exceptions. Executor validation independently repeats
the plan bounds before delivery. The former duplicate parser and key enum were
removed.

Formatting, all 27 Core scenario groups and 30 named checks, every Windows
adapter check, forbidden global-input/focus API scanning, duplicate-model
scanning, and the single-composition-root scan passed. The exact package
contains a 72,104,178-byte portable executable with SHA-256
`DE2E4B86DA4C3BE7B7AEBF30159DC77AAFBD0C05BCCC9DAB5388EC8C2EC17834`.
Its 66,701,468-byte portable ZIP has SHA-256
`86D5AEFFDB13DFB39A6B48BFD02B3EAD0E6D79F231BA8E04AD39302E8CE135DD`;
the unsigned 73,989,637-byte Setup has SHA-256
`F316231AAF9F3CFE3A1806B383845DDFEC1B10957995C16E9256DA12D84B8760`.
The pinned headless container build/runtime passed as
`nmtputty:automation-providers-final`,
`sha256:cc57e8ec7c12cf799da92d112c5ed9d0985b5873da8d654b03812650ade6dcf3`.

No GUI was launched for this slice after the desktop owner reclaimed control,
so this package initially had only build, Core, and Windows native-adapter
evidence. A later exact-current-package G20 repetition is recorded below.

[Exact automation-provider package manifest](../artifacts/packages/0.1.0-automation-providers-final/SHA256SUMS.txt)

## Bounded terminal-engine adapter composition: 2026-07-26

`ITerminalBackendAdapter` now owns preview generation, owned lifecycle-host
creation, and existing-window attachment for one captured Core descriptor.
`TerminalBackendAdapterCatalog` accepts at most 32 registrations, requires an
explicit default, and rejects null/duplicate adapters, ambiguous attachable
window classes, missing attach classes, unsafe suggested executable file names,
and excessive catalogs. A registration copies profile input, caps preview
output at 32,768 single-line characters, enforces declared capabilities, and
requires a non-null `ILifecycleTerminalHost`.

The application composition root receives one optional catalog. Profile
editing, the catalog-driven scrollable Settings executable list, initial
launch, reconnect replacement,
automation capability routing, native-window discovery, and attachment all use
the selected registration. PuTTY and KiTTY are ordinary
`PuttyCompatibleTerminalBackendAdapter` instances. Static scanning confirms
that `MainWindow` and `ProfileEditorWindow` contain no `PuttyCommandBuilder`,
`new PuttyHost`, or direct `PuttyHost.AttachExisting` bypass.

Formatting, the isolated full-solution Release build, all 27 Core scenario
groups and 30 named checks, every Windows adapter check, forbidden
global-input/focus scanning, duplicate-automation-model scanning, and the
terminal-host construction scan passed. The build completed with zero warnings
and zero errors. The exact package contains a 72,107,728-byte portable
executable with SHA-256
`7593695EA155AD4E5472452B9769E0E9E1DCA28264F9B1A5F633067A9CDF86E2`.
Its 66,704,460-byte portable ZIP has SHA-256
`7EE82D5587C23B38FD58FBF9E5F731BC0B33871728E7BF5D192E4B8DFF7084AA`;
the unsigned 73,992,808-byte Setup has SHA-256
`8F2C447FCAC10FDC7F01D38CC3C5A3393244B3E03547186245ABA22FF232515B`.
The pinned headless container build/runtime passed as
`nmtputty:terminal-adapters-final-v2`,
`sha256:7ddfa0cd3f6e7fcfa9414afc4288319690fd7fa8e6a94f5a09b1f67e82d8f19b`.

No GUI was launched for this slice after the desktop owner reclaimed control,
so this package initially had only build and Windows native-adapter evidence.
A later exact-current-package G21 repetition is recorded below.

[Exact terminal-adapter package manifest](../artifacts/packages/0.1.0-terminal-adapters-final-v2/SHA256SUMS.txt)

## Strict atomic terminal-script files: 2026-07-26

`TerminalScriptFileService` replaces the Send Script window's direct file I/O.
Load now accepts only strict UTF-8 with an optional UTF-8 BOM, preserves exact
CR/LF content, caps both encoded bytes and decoded characters at 1 MiB, and
clears its temporary byte buffer. UTF-16 BOM input and malformed UTF-8 fail
instead of silently producing replacement characters.

Save validates character and encoded-byte limits before mutation, rejects
unpaired surrogates, emits UTF-8 without a BOM, writes a unique same-directory
staging file, flushes it to disk, and only then replaces the destination.
Validation failure, cancellation, and commit failure preserve the prior
destination; staging cleanup is verified. The new Core scenario covers exact
bytes and line endings, valid BOM consumption, malformed/UTF-16 input,
byte/character overflow, invalid Unicode, cancellation, failed commit, and
residue.

Formatting, the isolated full-solution Release build, all 28 Core scenario
groups and 30 named checks, every Windows adapter check, packaging, and the
pinned headless container build/runtime passed with zero build warnings or
errors. The exact package contains a 72,109,045-byte portable executable with
SHA-256
`01238B553DDD54BEDC11054695C221F2093EDCA046F9046D30AEA7878085B6EB`.
Its 66,705,714-byte portable ZIP has SHA-256
`3E41A0B7E9232B8DA73A84498E0A25EB7506026E074254FC69A8BB17FDEF42B3`;
the unsigned 73,993,867-byte Setup has SHA-256
`89D4966C3EAA48BDFDAE6E7F3129E90E85D95554C0F4296EEACC5A93BAE105D4`.
The pinned container image is `nmtputty:script-files-final`,
`sha256:e293fad7833a465e32747fa2667ac762545cff3a26b0fa68968737308cea53b0`.

This was a headless file and release-gate slice. No GUI, input, focus, or
desktop control was used.

[Exact script-file package manifest](../artifacts/packages/0.1.0-script-files-final/SHA256SUMS.txt)

## Exact-current-package G20/G21 desktop repetition: 2026-07-26

> **UI changed in design pass; re-verification pending**: the 26-key header matrix was replaced by the Send bar Keys keypad. The evidence below is historical and was not re-run.

The exact `0.1.0-script-files-final` portable executable used for this
repetition was 72,109,045 bytes with SHA-256
`01238B553DDD54BEDC11054695C221F2093EDCA046F9046D30AEA7878085B6EB`.
Each passing controller summary independently captured that identity and the
exact three-file portable inventory.

The focused G20 run sent
`TARGET-ALPHA\r\n_SLEEP:25\r\n_KEY:Tab\r\n` only to Alpha, then sent
`BROADCAST-BOTH\r\n_SLEEP:25\r\n_KEY:Escape\r\nUNFINISHED` to both Alpha
and Beta. Alpha received 14 bytes in the selected phase and 40 bytes overall;
Beta received 26 bytes. Their final transcript SHA-256 values were
`FB98DBE11733ADB60B76AAB9357B02B119F5AB6A6886CA527AB7FE3ADB7BE81B`
and
`C97AD42EB5F32222D92EBEBEEB729576B409394FCF21AF3B7CABC6C23DBE87E9`.
The directive-only mode deliberately omitted the already live-verified
26-key toolbar matrix so the new evidence isolated G20 provider routing. The
application exited with code 0, both terminal PID/HWND pairs were invalidated,
and both disposable PuTTY sessions were removed.

The passing lifecycle run exposed the catalog-driven `PuTTY executable` and
`KiTTY executable (optional)` Settings rows, launched one three-terminal
generation, and completed two real PuTTY reconnect replacements. Direct
terminal settings retained the same live PID/HWND, persisted Consolas
12-point and RGB `18,24,32`, and reproduced both in a fresh process. The
configured focus binding changed from `Ctrl+F12` to `Ctrl+F11`, persisted, and
targeted the exact selected terminal HWND in two fresh generations without
replacing either PID/HWND.

The separate ownership run used the backend-neutral
`Attach terminal window` chooser. It attached, explicitly detached, and
reattached the same controlled external PuTTY PID/HWND without reconnecting.
External-tab close detached without ending the process, owned/external quit
decisions behaved according to ownership, and the disposable session was
removed. This closes the current-package G21 launch/reconnect/attach evidence
gap without conflating it with the physical pointer checks.

The lifecycle run also repeated placement on two attached 2560×1440 displays.
Every normal/maximized/restarted observation reported 96 DPI, exact work-area
bounds, and `standardCaptionAbsent=true`; removed-monitor repair returned the
window to `DISPLAY1`. This strengthens same-DPI custom-frame evidence but does
not claim the still-pending mixed-DPI transition.

All three passing summaries recorded `globalInputUsed=false`,
`foregroundActivationUsed=false`, and `desktopSwitchUsed=false`. The final
process audit exactly matched the protected baseline: NMT PID 82848 and PuTTY
PIDs 71360/73992 remained, while no test NMT, PuTTY, controller, or fixture
process survived. No `NMT*` disposable PuTTY session key remained.

The first timeboxed combined attempt stopped progressing in the older
direct-key UI Automation loop after the new directive transcript bytes were
already correct. It was bounded and stopped by exact recorded PID, and its two
known disposable session keys were removed. A second combined run then exposed
one stale controller expectation for the old `Attach PuTTY window` title. The
controller was corrected to the package's backend-neutral title, and the
focused passing runs above replaced both incomplete attempts as release
evidence.

[Machine-readable current-package G20 summary](../artifacts/native-acceptance/script-files-directives-20260726-174805/acceptance-summary.json)

[Machine-readable current-package lifecycle/Settings summary](../artifacts/native-acceptance/script-files-lifecycle-pass-20260726-174917/acceptance-summary.json)

[Machine-readable current-package ownership summary](../artifacts/native-acceptance/script-files-ownership-20260726-174542/acceptance-summary.json)
