# Architecture

The supported backend, importer, automation, credential, theme, command, and
settings extension seams are defined in
[CUSTOMIZATION.md](CUSTOMIZATION.md).

Connection profiles persist an optional `TerminalBackendId`. Missing legacy
values resolve through the catalog default; unknown explicit values remain
unavailable. `TerminalBackendActionPolicy` is the single capability check used
by shell commands and automation. Built-in native window classes resolve back
to the same catalog descriptors, so adopting a detached KiTTY window retains
the canonical `kitty` identity instead of falling through to the PuTTY default.

`TerminalBackendAdapterCatalog` binds those Core descriptors to source-level
Windows adapters. It captures at most 32 unique registrations, rejects
ambiguous attachable native classes, and supplies the explicitly selected
default. `TerminalBackendAdapterRegistration` copies profile input, bounds
launch preview output, enforces launch/attach capability declarations, and
requires `ILifecycleTerminalHost`, which combines the WPF-facing
`ITerminalHost` with `ITerminalLifecycleAdapter`. `MainWindow` receives the
catalog once and uses it for profile preview, owned launch, reconnect,
automation capability resolution, external-window discovery, and attachment.
Only `PuttyCompatibleTerminalBackendAdapter` constructs `PuttyCommandBuilder`
or `PuttyHost`; PuTTY and KiTTY are ordinary registrations.

`WorkspaceSettings.TerminalBackendPaths` stores executable paths by canonical
backend identifier. The legacy `PuttyPath` remains a migration alias for the
default PuTTY backend. `TerminalExecutableResolver` performs bounded,
case-insensitive lookup, built-in discovery, and strict no-fallback behavior
for custom or unavailable backends.

## Docking architecture

Persistent docking is a Core-owned binary split tree keyed by stable
open-session IDs. Workspace schema 2 separates tab identity from profile
identity, so the same saved profile can be open more than once without
colliding in the layout. `TerminalDockLayoutOperations` validates and transforms
the tree without WPF or native-window dependencies.

Workspace schema 4 makes the selected tab part of the same persisted aggregate
through `WorkspaceDocument.ActiveSessionId`. On load, the store retains that ID
only when it names a normalized open session; missing or stale values fall back
deterministically to the last restored session, or `null` when none remain.
WPF restores every session first and selects the matching live view model only
after the collection exists, so collection insertion order cannot accidentally
replace the persisted selection. Schema 1 profile-only state, schema 2
session/layout state, and schema 3 shell-preference state all migrate through
the same normalization path. Schema 5 adds each open tab's
`IncludeInBroadcast` choice; schema-4 and older documents use the safe `true`
default. Schema 6 adds optional connection-source provenance to saved profiles.
Schema 7 adds a stable-ID sequence for user-controlled mixed folder/session
tree order. Older profiles retain no invented origin, older workspaces retain
their visible sorted order until the first drag, and every workspace is
rewritten on the next successful save. Schema 8 raises the sidebar default
from 280 to 320 pixels; only the exact legacy default is migrated, so a
user-resized width remains unchanged.

The WPF renderer creates nested `Grid` containers and reparents existing
`ITerminalHost.View` instances into leaf panes. It never recreates a terminal
host merely because the layout changes. Local splitter completion updates the
corresponding branch ratio and schedules a serialized workspace save. Direct
track-definition observers also capture keyboard and UI Automation Transform
resizes. They measure after rendering, debounce persistence for 500 ms, and
restore the previous ratio if the save fails. A cancelled pointer drag restores
the ratio captured at drag start without persisting the intermediate size. See
[Docked terminal layouts](DOCKING.md) for migration rules and the interactive
verification matrix.

`TerminalDockLayoutOperations.CreateBalanced` recursively divides the ordered
session set by subtree leaf count, alternates row/column orientation by depth,
and uses each child count as its split ratio. Every leaf therefore receives
the same mathematical area while the maximum depth is
`ceil(log2(sessionCount))`. Reset Layout applies that pure plan through the
normal render/save/rollback boundary, reparenting existing host views without
relaunching their processes.

Process ownership, cancellation, startup/hosting transitions, termination
policies, and bounded reconnect behavior are specified separately in the
[terminal lifecycle contract](LIFECYCLE.md). That contract is the authoritative
boundary between pure coordination, native Windows adapters, and WPF state.
`TerminalLifecycleCoordinator` executes that contract against
`ITerminalLifecycleAdapter`; `PuttyHost` implements its staged process,
discovery, hosting, detach, and cleanup operations without moving process or
P/Invoke concerns into Core or view models.
`TerminalPresentationResolver` maps snapshots to semantic state, tone, icon,
status, busy, and retry values. Themes bind those semantic keys to visuals
rather than embedding lifecycle rules or fixed colors in XAML. The session view
model observes coordinator snapshots directly and maps the current WPF tab
indicator to the same accent, success, warning, muted, and danger tones.
Each tab container also publishes its live status through
`AutomationProperties.ItemStatus` and combines the semantic state label with
that status in its automation help text. Lifecycle snapshot and status
notifications update both the brush and accessible text, so colour is never
the only state channel.

Optional credential automation is isolated behind
`NmTputty.Core.Security.ICredentialVault`; secret buffers have explicit,
test-covered lifetimes and workspace models contain only non-secret profile
identity. `ICredentialProvider` adds stable identity/display metadata, while a
bounded `CredentialProviderCatalog` captures an explicitly selected default at
the application composition root. `MainWindow` receives that catalog rather
than constructing a Windows vault itself. Storage, automation targeting,
redaction, and portable-mode rules are defined in the
[security model](SECURITY.md).

`CredentialAutomationService` supports prompt-only and stored-vault leases,
waits before vault retrieval, copies a lease only into a short-lived cleared
delivery buffer, targets one session/generation through the same validated
sink, and never retries. It distinguishes a full delivery from the
safety-critical case where text may have arrived but the submitting Enter
failed.
`CredentialEntryWindow` is the explicit-consent UI boundary: it never binds a
plaintext password string, returns a disposable lease plus non-secret options,
and is reachable only from explicit selected-session commands. A separate
disabled-by-default profile option may request stored-vault delivery after a
bounded readiness delay; it never embeds the secret in the profile. The WPF
post-connect coordinator permits one run per session/lifecycle generation and
withholds the startup script unless automatic credential delivery succeeds.
It retains that lifecycle generation only for one-shot deduplication and
captures the view model's separate automation generation for delivery.
Credential and script stages share that immutable automation target,
preventing a reconnect between stages from redirecting old work to the new
terminal.
`ConnectionProfile.NormalizeAutoLoginDelaySeconds` is the canonical finite and
bounded policy used by workspace load, file/clipboard import, and runtime
delivery.
The WPF sink resolves the session on the dispatcher, then a per-session gate atomically
revalidates its generation and serializes handle-targeted delivery with host
replacement, detach, and disposal. Reconnecting invalidates pending credential
and script work even though the same WPF host control is reused: the view model
advances its automation generation whenever the coordinator starts a new
operation generation.

Multi-connect selection is projected into
`NmTputty.Core.Sessions.ConnectionBatchPlanner`. It expands selected folders,
deduplicates overlapping selections, preserves mixed folder/profile tree order,
reports disabled profiles, rejects malformed graphs, and applies the target
limit before the UI launches any processes. `ConnectionBatchExecutor` then
applies bounded concurrency, retains plan order, scopes failures to one target,
and returns complete/failed/cancelled outcomes for UI reporting.

Managed duplication and tab-title policy live in
`NmTputty.Core.Services.OpenSessionOperations`. A duplicate receives a fresh
open-session ID but retains the profile ID, so profile-bound launch settings,
scripts, credential references, and the current Send Script target choice are
inherited without copying a secret.
By contrast, duplicating a saved profile or folder creates fresh profile IDs
and disarms automatic login because no vault entry is copied to those IDs.
`TerminalSessionViewModel` keeps the persistent profile/manual tab title
separate from the temporary title reported by the hosted terminal. Display
collisions are resolved against displayed titles, while new or renamed
persistent titles are resolved against both title domains. Workspace capture
serializes only the persistent title, so disabling terminal-title following or
restarting the application can restore the same collision-safe fallback.
The rename interaction updates that persistent title, captures the open-session
projection, and saves immediately as one UI transaction. A failed store write
restores the prior persistent/display title and recaptures the previous
projection, so the live tab cannot drift from the last durable workspace.
`ConnectionProfile.CopyConfigurationTo` is the single identity-preserving
mapping used by editors and full copies; a reflection-based Core scenario makes
new writable profile properties fail the gate until that mapping is updated.
`WorkspaceSettings.Copy` is likewise the canonical deep-copy path for settings
editors and keeps mutable backend paths, pane layouts, hotkeys, and theme data
independent.
`WorkspaceTreeCommitService` is the Core-owned transaction boundary for
main-window profile and tree mutations. Full replacements reconcile matching
stable IDs into the existing live folder/profile objects, while genuinely new
import or clipboard objects are copied before they enter the workspace. A
failed validation or save restores exact collection references, live-object
configuration, and shell state before WPF rebuilds its projection. Preference
commands likewise snapshot settings, shell state, or dock trees and reapply the
previous theme, hotkeys, visibility, and layout if persistence
fails. Executable selection uses the same awaited save boundary: a failed save
restores the prior settings while the explicitly selected path may still serve
the current launch. The save boundary also restores the prior shell snapshot if
capturing the current folder expansion state cannot be committed.
Intentionally detached UI, lifecycle, and native-host tasks pass through
`BackgroundTaskObserver`. It consumes cancellation, observes every other
exception, and reports a generic dispatcher-owned error without copying
connection details into an ambient dialog.
Title validation and deterministic indexing are UI-independent and covered by
Core scenarios.

Send Script target selection is open-session state, not profile state. The
schema-5 `openSessions[].includeInBroadcast` field therefore follows a stable
tab ID across title changes and restart without changing every tab that
references the same saved profile. The dialog binds each checkbox one-way to
its session view model and persists every change through
`BroadcastSelectionPersistence`; rejected or exceptional saves restore the
previous model value before the UI is refreshed. The main window permits only
one Send Script dialog at a time, avoiding two editors racing the same
selection aggregate.

`NmTputty.Core.Sessions.SessionTreeSorter` assigns contiguous sibling order
across mixed folder/profile nodes. It supports manual normalization,
case-insensitive ascending/descending names, optional folders-first ordering,
and independent nested-folder sorting after validating the same graph
invariants used by multi-connect.

Customizable application chrome is persisted in
`NmTputty.Core.Models.ShellPreferences`. The Core normalizer repairs enum and
size values and resolves saved window geometry against an injected display
work-area snapshot, so WPF does not own monitor-selection policy and a removed
monitor cannot strand the main window off-screen.
The tab header's Sessions navigator binds to the same live session collection
as the tab strip. A guarded two-way selection bridge prevents event recursion:
tab changes update the navigator, while navigator changes route back through
the existing tab-selection path so terminal visibility, status, persistence,
and active-session identity remain single-sourced. While its popup is open,
terminal focus is deferred until the popup closes so keyboard navigation is
not interrupted. `ShowSessionNavigator` is a normalized, workspace-persisted
shell preference edited through the unified Settings transaction.
`SettingsWindow` is the single settings surface (categories General,
Appearance, Sessions & reconnect, Hotkeys, Toolbar and Terminal). It edits a
normalized shell-preference copy, the allow-listed theme identifier, the
hotkey map, the toolbar action list and the terminal executable paths, and
returns them only after one explicit Save. The Hotkeys and Toolbar categories
host `HotkeysEditor` and `ToolbarActionsEditor` `UserControl`s; there are no
separate hotkey, toolbar or appearance windows. Menu, status-bar, hotkey and
command-palette entry points open the window on the matching category, or on
the last category used when none is named. The main window applies the
palette, menu check state, shell projection, and JSON save as one
rollback-capable transaction that restores every category if the save fails. `SessionTitleWindow`
delegates validation to `OpenSessionOperations`. Both dialogs are
self-contained and remain inert until their existing commands invoke them.

`TreeSearchFilter` creates a transient projection of the already validated
server tree. A direct name or profile-detail match receives
`TreeSearchMatchKind.Direct`; each retained folder above it receives
`Descendant`. The projection expands only the result path and never mutates the
persisted folder expansion state. WPF maps those semantic states to existing
theme resources, while `TreeItemViewModel.AutomationHelpText` exposes the same
distinction to assistive technology. Blank search returns the original tree
instead of cloning it.

`ConnectionTreeOperations` also owns the destination planner used by
server-tree reparenting. It produces stable folder IDs with disambiguated
ancestor paths, omits a profile's current folder, and omits a moving folder's
current parent, self, and complete descendant set. `MoveTreeItemWindow`
renders that bounded result as a themed accessible list. The Server menu,
the tree context menu, the command palette, and pointer drop all converge on
`MoveTreeItemAsync`, which delegates mutation and persistence to
`WorkspaceTreeCommitService`. A failed save restores the exact original
parent and shell-preference object; a successful move expands the destination
path, rebuilds the projection, and restores selection by stable item ID.

Application-owned windows share the `AppWindowStyle` template
(`Themes/Controls/Window.xaml`, merged by `App.xaml` through `Themes/Theme.xaml`).
It replaces the operating-system caption with resource-driven WPF chrome while
retaining `WindowChrome` resize hit testing, caption dragging, double-click
maximize/restore, and edge snapping. `WindowCaptionButton` is the only caption
command adapter. `WindowChromeBoundsManager` handles `WM_GETMINMAXINFO` in
device pixels so a maximized borderless window uses the selected monitor's
work area rather than covering its taskbar. It retains `WS_THICKFRAME` solely
as the native sizing-loop capability and removes `WS_BORDER`, `WS_DLGFRAME`,
`WS_EX_DLGMODALFRAME`, `WS_EX_WINDOWEDGE`,
`WS_EX_CLIENTEDGE`, and `WS_EX_STATICEDGE`, and filters later style changes so
WPF cannot silently restore those native drawing flags. The six-pixel
`WindowChrome` hit area remains responsible for the standard edge/corner hit
codes, while the retained sizing style lets Windows enter its native drag
loop. DWM non-client rendering and the optional Windows 11 border colour are
also disabled as compositor-level defences.
Caption buttons expose stable automation names, session tabs bind their
automation name/help text to title/status, and fixed-size dialogs suppress
controls that their `ResizeMode` cannot support.

Session-tab close buttons expose a stable automation ID and are removed from
the visual and automation trees when the persisted Appearance preference
(Settings > Appearance) is off. Their command and the tab strip's middle-button handler both call
`CloseSessionAsync`, so confirmation, owned-process shutdown, stable-session
removal, selection repair, persistence, and rollback cannot diverge between
the two gestures.

Application prompts use `AppMessageBox`, not the native Win32 message box.
The shared dialog maps every WPF button/image/default-result overload onto the
same custom chrome and semantic brushes, preserves safe close/Escape results,
and temporarily prevents a startup recovery prompt from becoming the
application's shutdown-triggering main window. Default WPF templates that
embed system colours are replaced centrally for selectors, check boxes,
buttons, menus, grids, group boxes, password fields, and scrollbars. The shared
button template retains the requested semantic background in its disabled
state instead of allowing stock Windows chrome to reintroduce a light surface.
OS-owned file pickers remain native Windows dialogs.

The command palette is split at the UI/domain boundary.
`ShellCommandDescriptor` and `CommandPaletteSearch` live in Core and own
stable identifiers, bounded metadata, duplicate rejection, token matching,
and deterministic result ordering. `CommandPaletteWindow` owns only themed,
accessible search and selection. `MainWindow` snapshots side-effect-free
availability and maps the returned stable ID to an existing shell operation;
it does not duplicate the operation. The Tools item, always-visible status
button, and configurable foreground-scoped hotkey all enter that same palette
path.

Toolbar customization builds on the same boundary. Core owns
`ShellCommandIds`, the six-action legacy default, and normalization of an
ordered maximum-eight ID list. WPF's `ToolbarActionsEditor` (the Settings > Toolbar
category) edits only that list. `MainWindow` resolves each saved ID against the 38-command registry
snapshot, renders unknown IDs as disabled placeholders, and re-resolves the
command plus its current availability at click time. The toolbar is a single row: the
user-defined action strip, then a Quick connect button that opens a flyout
(protocol, host, port, optional username) outside the user-defined action
list. The Quick Send bar is a separate collapsible strip below the terminals,
controlled by `ShellPreferences.ShowSendBar`.

`ApplicationQuitPlanner` combines those preferences with immutable lifecycle
snapshots. It produces ordered close/cancel/detach/leave decisions without
allowing an attached terminal to be terminated accidentally; WPF owns only the
single confirmation prompt and execution of the approved plan. WPF passes each
coordinator snapshot directly, without maintaining or projecting a second
lifecycle state. Shutdown rechecks external ownership after executing the
immutable plan so a concurrent host-state change cannot turn disposal into
accidental process termination.

Server-tree import/export uses the versioned
`NmTputty.Core.Services.ServerTreeTransferService` envelope. It selects only
folder/profile JSON from the typed workspace, bounds bytes/depth/item counts,
rejects secret-like fields and forward versions, and reconstructs a typed
tree-only workspace for a later explicit merge or replacement decision.
`ServerTreeFileService` adds strict UTF-8, bounded streaming reads,
same-directory temporary writes, disk flush, cancellation before commit, and
atomic destination replacement; temporary byte buffers and files are cleared.
Export is non-mutating; import returns a validated typed tree and closes without
changing the live workspace, leaving merge/replacement as a separate explicit
decision.
`MtputtyXmlImportService` is a separate import-only compatibility adapter for
the common MTPuTTY `Servers/Putty/Node` structure. It uses a bounded streaming
XML reader with DTDs and external entities disabled, creates fresh IDs, maps
only structured connection fields, and skips credentials, command lines,
scripts, settings, layout, and internal cache sections.
`ServerTreeMergeService` implements that decision as a pure clone operation:
replace, keep existing collisions, replace matching IDs, or remap imported
collisions while rewriting folder references. It reports a full count summary
and persisted open-session references that would lose their profile.
`ServerTreeImportDecisionWindow` previews the result and still returns it
without mutating the live workspace.

`NmTputty.Core.Automation.TerminalScriptCompiler` is the canonical script
front-end. It preserves CR, LF, and CRLF termination independently from text,
so each terminator produces one typed Enter step and a final unterminated line
does not synthesize Enter. Consecutive terminators remain consecutive Enter
steps, including a trailing blank line. One bounded
`AutomationDirectiveCatalog` composes built-in and source-level custom
`IAutomationDirectiveProvider` implementations by stable ID and unique
directive name. Providers may emit only the existing bounded text/key/delay
steps; the compiler validates their output, total text and delay budgets,
rejects unknown commands, and redacts text, arguments, and provider
exceptions. `MainWindow` constructs this compiler once and supplies the same
instance to profile validation, Send Script, and post-connect automation.

`TerminalAutomationExecutor` snapshots stable session IDs and session
automation generations, applies one global delay per script step, and delivers
text/keys through `ITerminalAutomationSink`. It independently validates the
complete plan, including its 1 MiB aggregate text limit, before scheduling.
The sink is responsible for atomic
PID/HWND/generation validation and handle-specific messaging. Bounded
concurrency and per-delivery timeout prevent one frozen terminal from blocking
other targets. Each worker is explicitly scheduled on the thread pool before
calling the sink because an async sink may still complete synchronously; this
keeps native delivery and its timeout off WPF's caller thread and ensures all
configured workers can actually start. Unavailable, stale, failed, and
cancelled outcomes remain
per-session.

## Why C# and WPF

The clone is Windows-specific because its primary job is to reparent and manage
native PuTTY HWNDs. WPF on modern .NET gives the project:

- direct, mature Win32 interop without a native C++ application shell
- per-monitor DPI support and an established `HwndHost` integration point
- a productive, themable UI layer
- strong typing, nullable analysis, deterministic builds, and broad tooling
- a clean path to keep non-UI behavior in ordinary .NET libraries

Avalonia and web shells were considered, but both would still need a
Windows-only native child-window bridge. WPF keeps that critical boundary
small and explicit.

## Shell commands and view models

Shell commands are defined once in an App-side `ShellCommandRegistry`, owned by
`ShellViewModel`, which is the main window's DataContext. Each command has a
stable ID from Core (`ShellCommandIds` for palette and toolbar commands,
`ShellAuxiliaryCommandIds` for menu- and hotkey-only commands), a label,
gesture, glyph, availability with an explanation, and an action. The registry
exposes each command as an availability-gated WPF `ICommand`, used by
configured toolbar actions, and as an always-executable `MenuCommand`, which
menu items and buttons bind by ID in XAML. Menu items whose enabled state
follows availability bind `IsEnabled` to `IsAvailable`, because WPF only
re-queries a menu item's `CanExecute` while its submenu is open. The command
palette lists `DescribeListed()` snapshots, so unavailable commands stay
discoverable with their reason. Hotkeys route through Core's
`HotkeyCommandRouting`, and toolbar AutomationIds and help text come from
`ToolbarCommandPresentation`.

Area state lives in `ServerTreeViewModel`, `SessionStripViewModel` (including a
`SessionCommandAvailability` snapshot shared by menus, toolbar and palette),
`QuickConnectViewModel` and `BroadcastViewModel`. Pure rules live in Core
(`SessionNavigation`, `WorkspaceNaming`, `QuickConnectRequest`). Native
terminal hosting, docking visuals, focus interop, dialogs and persistence stay
in `MainWindow`, split into `MainWindow.<Area>.cs` partial files, with
`MainWindow.CommandDefinitions.cs` holding the registry definitions. Moving
dialog-driven tree editing and connect orchestration into the view models needs
dialog and terminal-host service interfaces first.

## Dependency direction

```text
NmTputty.App
  ├── Views and view models
  ├── Windows-only PuTTY/KiTTY registry discovery
  └── ITerminalHost
          └── Interop.PuttyHost
          │
          ▼
NmTputty.Core
  ├── connection and workspace models
  ├── JSON persistence
  ├── PuTTY argument construction
  └── terminal script parsing
```

`NmTputty.Core` has no WPF or Win32 dependency. It can be tested without
starting windows or external processes. `NmTputty.App` is the composition root
and the only assembly allowed to own HWND and Windows Registry behavior.

## Native host lifecycle

1. WPF creates a dedicated child host through `HwndHost`.
2. For a new connection, PuTTY starts with `ProcessStartInfo.ArgumentList`;
   user-controlled values are never concatenated into a shell command.
   The adapter clones the selected saved session (or Default Settings) into a
   uniquely named, marked temporary registry session, sets `WarnOnClose=0` only
   on that clone, and replaces the launch's structured `-load` value. Discovery
   deletes the clone. A later launch removes marked stale clones left by a hard
   crash, while the user's real saved session is never modified.
3. For an existing connection, an explicit Attach action discovers visible
   top-level PuTTY/KiTTY windows and adopts only the window selected by the
   user. Already hosted process IDs are excluded. The discovery record carries
   the matched backend ID and display name into the ephemeral profile.
4. A new process is given a bounded wait for its real main window. An adopted
   window is revalidated against its process immediately before hosting.
5. `SetParent` places that HWND under the dedicated host.
6. The adapter removes the terminal frame and preserves the native parent
   relationship. For PuTTY it leaves `WS_CHILD` clear so the terminal can
   become the active window when it receives keyboard focus. Stock PuTTY uses
   the foreground window to decide whether to draw a filled cursor. Other
   compatible backends use `WS_CHILD`.
7. PuTTY may restore parts of its non-client frame after reparenting, so the
   host reapplies the embedded style, forces a non-client frame recalculation,
   then measures and clips the native caption after it settles.
8. Every WPF layout change resizes and repaints the PuTTY client area to the
   terminal surface. The explicit repaint prevents the native host's class
   background from appearing in newly exposed pixels.
9. Detach restores the original style and desktop parent. Cleanup then follows
   the coordinator's explicit ownership and termination decision: attached
   processes are never terminated, while owned processes may be closed,
   retained as a disconnected tab, or reconnected according to policy.

Adopted sessions are deliberately ephemeral: they are not written to the open
profile list and cannot use profile-based duplicate, reconnect, or automatic
restore paths. If adoption fails before the HWND is hosted, the external
process is left untouched.

PuTTY's system menu is retrieved from the specific attached HWND. Session-menu and
tab-menu commands use the user's cursor, while the header's overflow menu
supplies a `NativeMenuAnchor` at its bottom-left screen coordinate. The native
PuTTY menu is the **PuTTY menu** item of the per-tab actions menu (right-click
or Shift+F10 on a tab, or the header's "More tab actions" button), not a direct
right-click action. `TrackPopupMenuEx`
must be owned by the NMT application window: using the embedded cross-process
PuTTY HWND as popup owner can make the call return without displaying a menu.
The selected system command is still posted only to the original PuTTY HWND;
popup ownership never broadens command targeting. No foreground switching or
synthetic input is involved.

The direct terminal-settings action uses a separate `NativeSettings` backend
capability. `NativeSystemMenuCommandResolver` inspects at most 128 items from
the selected terminal's current system menu, removes mnemonic markers,
shortcut suffixes, repeated whitespace, and trailing ellipses, and accepts
only one enabled command whose normalized label is `Change Settings`.
Submenus, separators, disabled commands, missing commands, and duplicate
matches are rejected. After another terminal identity check, the resulting
runtime command is posted as `WM_SYSCOMMAND` only to that PuTTY/KiTTY HWND.
This avoids a version-specific command number and does not open a popup, move
the pointer, activate a foreground window, or generate input.

The WPF composition layer and session view model depend on `ITerminalHost`,
not `PuttyHost`. The contract exposes the host view, targeted terminal
operations, process identity, and lifecycle events. This keeps Win32 details
inside the PuTTY adapter and allows a test host or a future terminal engine
without changing session orchestration.

Session state policy is also independent of the adapter.
`TerminalLifecycleMachine` owns startup, discovery, hosting, running,
reconnecting, exited, failed, detached, and disposal transitions.
`TerminalLifecycleCoordinator` serializes the corresponding adapter work and
rejects late events by operation generation rather than relying on event timing.

## Persistence

`WorkspaceDocument` is a versioned JSON aggregate containing:

- application settings
- connection folders
- connection profiles
- persisted open-session IDs, profile references, titles, and ordering
- a stable-ID binary docking tree for nested panes
- normalized row and column proportions for the compatibility tiled layouts
- shell, window-placement, server-tree, hotkey, theme, and quit preferences

The open-session list follows the live tab collection, so reordering tabs
changes their subsequent restore order and the same saved profile can appear in
several independent tabs. `SessionOrderOperations` validates both pointer-drop
insertion boundaries and adjacent Move Left/Right requests without depending on
WPF. Both interactions feed the same application transaction: move the live
collection, retain the selected stable ID, capture the ordered open-session
state, save atomically, and restore the prior order if that save fails. Schema
1's `OpenProfileIds` field remains only as migration input.
`OpenSessionPersistencePolicy` projects the live collection against saved
profile IDs and carries that same restorable-ID set into dock-tree
normalization. Ephemeral adopted windows and ad-hoc Quick Connect sessions are
therefore excluded from profile references, open-session state, active
selection, and the persisted dock tree.

Window placement has a compatibility and a native path. Existing
`WorkspaceSettings.WindowLeft/Top/Width/Height` values remain valid migration
input. After a clean shutdown, `NativeWindowPlacementManager` captures the
normal rectangle with `GetWindowPlacement`, records the nearest monitor's
device name, and writes `ShellPreferences.WindowPlacement` while retaining the
legacy values for older builds. Restart passes that normal rectangle back only
to `SetWindowPlacement`; placement coordinates are never mixed with
`SetWindowPos` screen coordinates. Windows can therefore repair a rectangle
from an unavailable display. A saved maximized state is applied from
`Window.Loaded`, after the custom frame's `WM_GETMINMAXINFO` hook is installed,
so maximize uses the target monitor's work area rather than its full bounds.

Restored terminals are launched sequentially because each native window must be
discovered and hosted. While that sequence is incomplete, dock rendering uses
a transient balanced projection of only the sessions currently present. It
must not normalize or replace the persisted tree: doing so would discard leaves
whose terminals have not been launched yet. Once the restore set is complete,
the saved stable-ID tree is normalized once and rendered. The Windows adapter
suite locks this progressive-restore invariant.

Tiled layouts alternate star-sized terminal tracks with fixed splitter tracks.
Pointer or keyboard resizing changes only the adjacent tracks. Captured sizes
are normalized to proportions, stored separately for Grid, Columns, and Rows,
and repaired on load if values are missing, non-positive, non-finite, or
excessive. A changed pane count falls back to equal sizing rather than applying
weights to the wrong terminals. The same direct track observers cover UI
Automation Transform changes; a render-priority measurement normalizes the
current tracks, a 500 ms debounce coalesces updates, and save failure reapplies
the prior complete weight set.

Writes go to a temporary file in the same directory, flush, then atomically
replace the destination. Saves are serialized per store instance so overlapping
UI operations cannot share a temporary file. Before replacement, the previous
complete workspace is copied to `workspace.json.bak`. Passwords are not
represented in the model.

At startup `WorkspaceInstanceCoordinator` acquires a named mutex derived from
the canonical workspace path before loading that file. A second process signals
the primary window and exits, preventing whole-document stale writes from two
application instances. Portable workspaces use distinct mutex identities.

Schema 9 also stores only the stable profile IDs of credential deletions still
to be completed. Tree removal and queue insertion share one save transaction.
Successful vault deletions remove IDs in a later atomic save; provider failures
remain queued and retry at startup. The queue contains no usernames, targets,
or secret material.

Workspace input is rejected before deserialization above 8 MiB, and a bounded
reader preserves that limit if the file grows while it is being read. The typed
model then enforces folder/profile/open-session counts, single-line field and
script sizes, pane collections, and iterative dock-node/depth limits before
normalization. Saves pass through the same validator and a bounded write stream,
so an in-memory model cannot produce an oversized temporary file or replace the
last valid primary. Primary and backup replacements use unique same-directory
staging files. Before the current primary can replace the prior backup, it is
reread through the same schema, JSON, and resource-bound checks; an externally
corrupted or forward-version primary therefore cannot displace the last valid
backup. A failed save also restores the caller's prior in-memory schema version.
File transfer, private clipboard, MTPuTTY migration, and PuTTY/KiTTY registry
mapping reuse these limits instead of maintaining weaker import budgets.

External discovery is source-specific, but validation, materialization, refresh,
and persistence policy are Core-owned. `IConnectionSource` returns bounded,
immutable, secret-free endpoint records and structured diagnostics.
`ConnectionSourceReader` rejects invalid descriptors, duplicate item IDs,
oversized results, and cancellation before materializing safe profiles.
`ConnectionSourceCatalog` composes at most 32 independently identified sources.

Schema 6 persists refresh identity as `(connectionSourceId,
connectionSourceItemId)`. Item comparison follows the declaring source, so a
PuTTY item and KiTTY item may share an external ID without updating or replacing
one another. Legacy profiles have no invented provenance; a compatible
saved-session/backend match can be adopted by its source on first refresh. The
refresh updates source-owned endpoint metadata while user-controlled names,
arguments, scripts, credentials, login/reconnect/batch choices, and tree
placement remain untouched.

`ConnectionSourceSynchronizationService` is the Core composition boundary for
explicit import-or-reload actions. It reads one catalog source, then delegates
the complete merge and persistence transaction to
`WorkspaceTreeCommitService`. A source with no usable profiles is a true no-op
and does not rewrite the workspace. A failed save restores the caller's
pre-refresh in-memory tree, so the UI never reports a source refresh that was
only partly committed. The WPF composition root currently registers the
allowlisted PuTTY and KiTTY current-user registry adapters and projects them
into the Server menu and shared command catalog.

Malformed JSON and invalid workspace structure are treated as recoverable
corruption. At startup the application can validate the previous backup, then
offers to restore it or begin empty. Either choice first moves the damaged
primary to a timestamped quarantine path. No file is changed before the user
chooses. Unknown fields in a supported schema are rejected rather than silently
discarded on the next save. A newer schema is a compatibility error—not
corruption—and is never quarantined.

Portable mode chooses a file beside the executable. Normal mode uses
`%LOCALAPPDATA%\NMT PuTTY\workspace.json`. These are path-policy choices only;
both use the same store implementation.

Portable publishing adds a `portable.marker` beside the executable, which
selects local storage without relying on a shortcut argument. Release builds
are available as a compressed self-contained single executable or a smaller
framework-dependent folder. A separate self-contained installed profile omits
the marker and feeds the pinned Velopack 1.2.0 packager. Its per-user Setup
uses stable package ID `NmTputty`, AUMID `velopack.NmTputty`, and a
Start-menu-only shortcut; the application runs the installer hook dispatcher
before WPF initialization and leaves automatic update application disabled
until an explicit update policy is implemented. Optional signing arguments
come from the release environment rather than source. No format bundles PuTTY,
and the recursive manifest covers each installer, update-index, package, ZIP,
and application payload exactly once.

Server-tree exchange intentionally uses a separate schema. It carries only
folders and profiles—not machine-local settings such as the PuTTY executable.
Deserialization preserves source IDs for an exact preview; the selected merge
policy may keep them, replace matching items, or remap collisions while
rewriting parent/profile references. Every mode rejects oversized, duplicate,
cross-kind, cyclic, dangling, or otherwise malformed input before mutating the
active workspace. Applying the accepted result reconciles surviving stable IDs
so open sessions do not retain detached copies of otherwise unchanged profiles.

Tree copy/paste uses the same schema and validation in a private Windows
clipboard format. Copying a subtree first makes a detached snapshot; each paste
remaps every ID again, so repeated pastes cannot alias the source or one
another. Clipboard reads and writes occur only after explicit Copy or Paste
commands.

## Automation model

Scripts compile into typed automation steps:

- `SendTerminalText`
- `DelayTerminalAutomation`
- `SendTerminalKey`

Text retains its exact logical line termination because a missing final line
ending must not implicitly press Enter. The terminal engine still owns the
wire representation of that Enter: for example, PuTTY Raw with local editing
forced off emitted `CR`, while its default Auto line discipline emitted
`CRLF`. NmTputty guarantees the number and placement of Enter actions rather
than overriding PuTTY's configured line discipline. Directives occupy a whole
logical line:

```text
uname -a
_SLEEP:1000
_KEY:Escape
```

Both built-in directives travel through `IAutomationDirectiveProvider`; there
is no second legacy parser or key enum. A provider result expands to at most 16
of the three steps above, and the compiler plus executor preserve the same
global step, text, key, delay, and cancellation rules after expansion.

The script editor can load and save UTF-8 text through explicit user actions.
`TerminalScriptFileService` accepts only strict UTF-8 (with an optional UTF-8
BOM), preserves exact line endings, and bounds both encoded bytes and decoded
characters to 1 MiB. Save emits no BOM, clears temporary byte buffers, and
atomically replaces through a unique same-directory staging file after a disk
flush. Validation failure, cancellation, or commit failure leaves the previous
destination intact and removes staging residue.

Parsing and scheduling are separate from delivery. `PuttyWindowMessenger`
targets only the HWND owned by its session. PuTTY 0.84's official
[Windows source archive](https://the.earth.li/~sgtatham/putty/latest/putty-src.zip)
explicitly handles `WM_CHAR` for macro use, including UTF-16 surrogate pairs.
The adapter uses
[`SendMessageTimeout`](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendmessagetimeouta)
with block, abort-if-hung, and error-on-exit flags, so success means the
selected window procedure processed the message and a dead receiver cannot
freeze NMT PuTTY indefinitely. Special keys carry scan-code, extended-key,
previous-state, and transition metadata.

`NmTputty.App.Services.TerminalAutomationSink` is the WPF/native bridge. It
resolves an immutable session ID on the UI dispatcher, then performs native
delivery off-dispatcher through the session gate. The gate rejects replaced or
unavailable hosts and prevents replacement/disposal from racing a validated
send. Text delivery accepts mutable/read-only character memory directly,
checks cancellation between code units, and does not create an immutable
credential string.

An executable Windows adapter check delivers text and a special key to an
invisible message-only HWND. It proves targeting, newline normalization,
Unicode units, message order, and key metadata without showing a window,
changing focus, or generating keyboard input. A two-session PuTTY 0.84 Raw
loopback run provides backend proof as well: with PuTTY local line editing
explicitly forced off, each receiver captured two submitted command lines, a
final Escape byte, and an unfinished trailing text step immediately and in
order. Raw mode's default `Auto` line-editing policy intentionally buffers
unfinished input until Enter, so acceptance fixtures must control that PuTTY
setting when measuring immediate delivery.

System-wide input injection remains explicitly rejected because it can type
into unrelated applications. The source and release gate reject `SendInput`,
`SendKeys`, `keybd_event`, and foreground-switch APIs.

## Customization seams

The current implementation separates:

- storage policy through `IWorkspaceStore`
- command construction from process launch
- terminal lifecycle through `ITerminalLifecycleAdapter` and `ITerminalHost`
- engine preview/launch/attach through `ITerminalBackendAdapter`, the bounded
  `TerminalBackendAdapterCatalog`, and `ILifecycleTerminalHost`
- script compilation/execution from delivery through `ITerminalAutomationSink`
- directive syntax from execution through `IAutomationDirectiveProvider` and
  the bounded `AutomationDirectiveCatalog`
- palette application from view markup
- profile data from Windows registry and MTPuTTY/server-tree import adapters
- secret retrieval and mutation through `ICredentialVault`, with source-level
  provider composition through `ICredentialProvider` and
  `CredentialProviderCatalog`
- terminal capabilities and executable resolution from shell commands

New adapters should depend on these contracts rather than WPF controls. The
supported source-level extension rules, including why arbitrary in-process
binary plugins are not currently loaded, are defined in
[CUSTOMIZATION.md](CUSTOMIZATION.md).

`TerminalExecutableResolver` distinguishes an empty backend path from an
invalid explicit one. An empty PuTTY/KiTTY path permits bounded normal
auto-discovery; a non-empty path must resolve to an existing `.exe` and never
silently falls back to a different installation. The Settings editor uses the
same executable validator before committing either path. This keeps
connection and standalone-configuration launch behavior consistent and leaves
bad paths visible for user repair.

## Testing strategy

Core checks are dependency-free console tests so a fresh clone can verify
domain behavior without restoring test frameworks. Windows integration tests
need an isolated desktop and should:

- launch a local TCP test server
- start one or more PuTTY Raw sessions
- prove each PuTTY PID is parented beneath the expected host
- check client bounds after resize and DPI changes
- resize every splitter and verify proportions survive restart
- verify targeted input arrives at the server
- detach and prove the restored window becomes top-level
- close the application and prove no owned PuTTY process leaks

Those tests must never use global keyboard injection on a developer's active
desktop.

The separate App adapter console test is safe on an active desktop: its native
receivers are `HWND_MESSAGE` windows, which are invisible, have no taskbar
presence, cannot receive focus, and are destroyed before the test exits.
Cross-process focus is exercised only by the separate-desktop packaged
acceptance harness.

## Hotkey isolation

Hotkeys are stored as parsed domain values rather than hard-coded WPF event
branches. The Windows adapter observes low-level keyboard messages but never
generates them. Before consuming a configured chord it verifies that the
foreground PID is either the active NMT PuTTY window or a PuTTY process owned
by an attached session whose lifecycle is `Running`. Injected events,
unrelated processes, detached/stale PuTTY windows, and NMT PuTTY dialogs are
ignored. The routing state machine separately tracks consumed and physically
pressed keys so a held chord runs once and its matching key-up cannot leak
after focus changes.

Returning focus to a hosted terminal first repeats the HWND/PID/class
validation. Because PuTTY owns a different UI thread, its input queue remains
attached only to the NMT host thread for the lifetime of the embedded HWND.
That lets ordinary terminal clicks and targeted `SetFocus` transfer the shell's
real keyboard queue to PuTTY; the attachment is released before detach,
replacement, exit, or host destruction. The adapter shows terminals without
activating them during layout updates. Native click notification is deferred
until WPF's mouse activation completes, then the adapter clears any remembered
search-box focus, assigns logical focus to the terminal host, and targets the
PuTTY HWND.
The same action is available from the Session menu and an always-visible
status-bar control.

Bare letters, numbers, and punctuation are rejected unless combined with
Ctrl, Alt, or Win. Duplicate bindings are rejected by the editor and repaired
to safe defaults when loading hand-edited configuration.

## Theme tokens

Themes resolve to nineteen semantic brush tokens (eleven base colours plus eight
semantic tokens added in schema 11) rather than colors embedded in individual
controls. Default values and shared styles live in
`src/NmTputty.App/Themes/` (see [Customization](CUSTOMIZATION.md#themes-and-appearance)). A custom palette is stored in `WorkspaceSettings`,
validated as RGB/ARGB hex, normalized on load, and repaired token-by-token
instead of discarding the whole palette when one value is malformed. The tokens
cover window, surface, alternate surface, border, text, muted text, accent,
accent hover, success, warning, and danger. The semantic tokens cover text on
accent, terminal backdrop, selection, focus ring, hover, pressed, disabled text
and the active-tab indicator. When Windows High Contrast is on, `ThemeService`
maps every token to a `SystemColors` value instead.
