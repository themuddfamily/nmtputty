# Docked terminal layouts

NmTputty supports both simple layouts and persistent nested docking:

- Single terminal
- Even columns
- Even rows
- Grid
- Docked panes

Docked panes are represented as a binary split tree in the Core project. A leaf
contains a stable open-session ID. A branch contains an orientation, a
first/second child, and a ratio. Keeping the model independent of WPF makes
layout migration, validation, and persistence testable without creating native
windows.

## User interaction

Select **View > Terminal layout > Docked panes** to enter the docked layout.
Dragging a session tab over a visible pane shows the nearest edge as a docking
preview. Dropping on the left or right creates a column split; dropping on the
top or bottom creates a row split. Splitters resize only their local branch, so
nested layouts remain independently adjustable. Cancelling a physical
splitter drag restores the branch ratio captured when that drag began.

The same transaction is available under **Session > Dock selected tab**. It
lists direct commands such as **Left of Root Gateway** and **Below Core
Router**, allowing keyboard and accessibility clients to create the same split
without synthesizing pointer input.

**Reset docked layout** rebuilds an equal-area, minimum-depth layout from the
current session order. It is available as an accessible View menu command and
does not reconnect or replace any terminal.

During a tab drag, embedded PuTTY windows are temporarily hidden. This is
necessary because native child-window airspace otherwise receives the pointer
instead of WPF's drag-and-drop surface. The same terminal host instances are
reattached after the drag; processes and sessions are not recreated.
The application snapshots every rendered leaf's bounds before hiding the
native children. A drop over the dragged pane or a splitter gap remains invalid;
the full-surface fallback is used only when single-pane mode exposes no other
leaf.

## Persistence and migration

The current workspace schema 9 stores:

- `openSessions`, including each tab's stable ID, profile ID, title, and
  Send Script target choice
- `activeSessionId`, identifying the selected open session
- `dockLayout`, containing the normalized split tree and ratios
- the legacy `openProfileIds` projection for compatibility

Schema 2 introduced stable open-session identity and the split tree, schema 3
introduced the independent shell-preference aggregate, and schema 4 introduced
the active-session reference. Schema 5 added each tab's
`includeInBroadcast` value, schema 6 added optional profile connection-source
provenance, and schema 7 added stable-ID manual tree order. Schema 8 raises the
sidebar default from 280 to 320 pixels while retaining non-default saved
widths. Schema 9 adds the independent pending-credential-deletion ID queue.
Schema 1–8 workspaces are migrated in memory;
legacy tabs safely default to an included Send Script target and legacy
profiles retain no invented source identity.
Repeated profile IDs become distinct open-session records, preserving duplicate
tabs. A missing or stale active-session ID selects the last valid open session
deterministically. A malformed layout is repaired by:

1. dropping unknown or duplicate leaf IDs;
2. clamping invalid ratios;
3. collapsing branches with a missing child;
4. restoring missing open sessions into a balanced tree; and
5. enforcing bounded tree depth and node count.

The workspace store writes the current schema on the next save. Existing
backup, atomic replacement, quarantine, and recovery behavior applies to the
dock tree as it does to the rest of the workspace.

Restored native sessions arrive one at a time. Interim frames therefore use a
transient balanced layout for the sessions already hosted and leave the saved
tree unchanged. After the complete restore set is present, the stable-ID tree
is normalized and rendered once. This prevents early frames from deleting
not-yet-restored leaves.

## Implementation boundaries

`TerminalDockLayoutOperations` owns all pure tree transformations, including
normalization, insertion at an edge, removal, enumeration, and edge targeting.
The WPF window renders that tree into nested `Grid` containers. Each leaf
reattaches the existing `ITerminalHost.View`; rendering a different layout must
not launch or replace a PuTTY process.

The selected terminal controls process activation and visibility. Layout
rendering controls only WPF parentage and native child visibility.
Dock and tiled splitter definitions are observed directly so mouse, keyboard,
and accessibility-driven changes share one persistence path. Measurements are
captured after rendering, normalized, and saved after a short debounce. A
failed save restores the previous ratio or pane-weight set.

## Verification

Core tests cover schema 1/2/3 migration through schema 4, schema-4 migration
into schema 5, schema-5/6 migration into schema 7, schema-7 sidebar-default
migration into schema 8, schema-8 defaulting into schema 9, active-session repair,
malformed-layout repair, removal, edge docking, nearest-edge selection, nested
pane hit-testing, invalid drops, and single-pane fallback. The Windows adapter
suite also proves progressive restore cannot replace the persisted tree.
The balance regression additionally covers 1–32 sessions, equal mathematical
leaf area, minimum depth, stable order, duplicate filtering, and empty-ID
filtering. Exact-package native acceptance resets deliberately skewed three-
and four-session trees, retains every PID/HWND, and reproduces both trees after
fresh application/PuTTY restarts.

The exact `0.1.0-dock-targeting-final-v3` package invoked all four accessible
edge transactions against three connected PuTTY tabs. It then restored a
persisted row root with a nested column branch as one full-width upper pane and
two lower columns, retaining all three stable session IDs. The WPF
implementation was subsequently exercised from the exact
`0.1.0-splitter-transform-final` package on an isolated desktop. WPF's
accessible Transform pattern moved and reversed each root splitter, committed
both root and nested orientations in all four edge trees, persisted the
resulting ratios, and reproduced them in paired fresh NMT/PuTTY processes. Two
additional startup runs moved Columns and Rows splitters by 48 pixels and
persisted normalized three-pane weights without replacing their native HWNDs.

The remaining visual checks are:

- literal pointer previews/drops at each of the four edges;
- literal physical-pointer splitter resize and cancelled-drag restoration;
- dragging from single, rows, columns, grid, and docked modes;
- duplicate tabs opened from one profile;
- closing a leaf at each tree depth;
- embedded-window visibility recovery after a cancelled drag; and
- DPI scaling and multi-monitor boundaries.

Do not run the interactive checks on a desktop someone is actively using.
