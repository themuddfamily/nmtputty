# Release acceptance contract

This is the completion gate for the MTPuTTY-compatible application. A feature
is not accepted because a class, command, or dialog exists. It is accepted only
when the evidence named below is captured against a packaged Release build.

The feature inventory and upstream sources live in [PARITY.md](PARITY.md).
Security invariants live in [SECURITY.md](SECURITY.md).

## UI design pass

The interface changed after much of the recorded evidence was captured:
a single Settings window replaced the Appearance, Hotkeys and Toolbar dialogs,
header buttons moved into a per-tab menu, special keys and broadcast moved to
the Send bar, Import/Export moved under the Server menu, and the toolbar became
one row with a Quick connect flyout. The acceptance criteria below describe
behavior and remain unchanged. Evidence that drove a removed or moved control
is marked **UI changed in design pass; re-verification pending** in
[PARITY.md](PARITY.md), [PRODUCT.md](PRODUCT.md) and
[NATIVE_ACCEPTANCE.md](NATIVE_ACCEPTANCE.md#design-pass-status), and must be
recaptured against the new UI before release.

## Evidence states

Each check has exactly one state:

- **Pass** — the named evidence was collected from the current Release
  candidate;
- **Fail** — evidence contradicts the expected behavior;
- **Blocked** — a named environmental prerequisite is unavailable;
- **Not run** — no current evidence exists.

Source inspection and unit tests may prove pure policies. They cannot prove
native window behavior, visual layout, process cleanup, DPI handling, keyboard
navigation, or installer behavior.

## Test environment

Interactive acceptance must run on a dedicated test desktop or virtual machine,
not on the user's active desktop.

Record:

- application version and commit;
- Windows edition, build, architecture, and display language;
- .NET runtime mode (framework-dependent or self-contained);
- PuTTY and KiTTY versions and executable hashes;
- monitor count, resolution, scale factor, and work-area bounds;
- standard-user or administrator token;
- portable or installed configuration mode.

At minimum, cover:

1. one monitor at 100% scale;
2. two monitors with different scale factors;
3. a standard user with no existing workspace;
4. a standard user with existing PuTTY and KiTTY registry sessions, including
   one shared session name;
5. a portable package in a writable folder;
6. a read-only or access-denied configuration location.

No acceptance procedure may send keys, move focus, launch a terminal, or close
a process on the user's active desktop.

The bounded loopback endpoint and a clearly non-sign-off development run are
documented in [Native development acceptance](NATIVE_ACCEPTANCE.md). Reuse that
fixture on the dedicated acceptance desktop; do not treat its interactive-
desktop evidence as a waiver of this environment requirement.

## A. Build and package

| ID | Expected behavior | Required evidence |
|---|---|---|
| A01 | The solution builds in Release with no warnings. | Complete build log and exit code. |
| A02 | Core and adapter scenario suites pass from clean output directories. | Test log listing every scenario group and exit code. |
| A03 | The packaged application starts without an SDK installed when published self-contained. | Clean-VM launch recording and event-log check. |
| A04 | Package contents contain only intended binaries, configuration, notices, and documentation. | Recursive file inventory plus generated SHA-256/length manifest. |
| A05 | A fresh start creates bounded, valid workspace data atomically. | Before/after directory manifest and parsed document. |
| A06 | A newer unsupported workspace schema is not overwritten. | Input/output hashes and user-visible error. |
| A07 | A corrupt workspace is quarantined and recoverable backup data is preserved. | Directory manifest and recovery notification. |

## B. Server tree and connections

| ID | Expected behavior | Required evidence |
|---|---|---|
| B01 | Create, rename, move, duplicate, copy, paste, and delete profiles and folders. | Recording plus saved workspace diff. |
| B02 | Drag/drop rejects cycles and invalid cross-kind targets. | Recording and unchanged workspace hash. |
| B03 | Search exposes a matching profile and its ancestors without destroying expansion state. | Recording and before/after preference data. |
| B04 | Manual, ascending, descending, and folders-first sorting are deterministic at every level. | Unit cases plus recording and persisted order. |
| B05 | Selecting several profiles opens each once in tree order. | Recording and open-session state. |
| B06 | Connecting a folder recursively opens enabled descendants and skips disabled profiles. | Unit cases plus recording. |
| B07 | Batch connection honors its concurrency bound and reports individual failures. | Fake-adapter concurrency trace and UI recording. |
| B08 | Quick Connect creates an ephemeral session without silently adding a saved profile. | Recording and workspace diff. |
| B09 | SSH, Telnet, Rlogin, Raw, and Serial profiles produce the intended PuTTY arguments. | Builder scenarios for every protocol plus quoting and boundary values. |
| B10 | Registry reload/import is idempotent and never imports secrets. | Pure mapper cases, temporary unique-HKCU fixture, registry snapshot, and workspace canary scan. |

## C. Terminal process lifecycle

| ID | Expected behavior | Required evidence |
|---|---|---|
| C01 | Launch transitions through starting, discovery, hosting, and running once. | Lifecycle trace tied to one generation. |
| C02 | Launch cancellation cleans all owned process and native-host resources. | Handle/process snapshot before and after. |
| C03 | Window discovery timeout presents a retryable failure without leaking a process. | Lifecycle trace and process snapshot. |
| C04 | Normal exit follows the configured close/leave behavior. | Recording and lifecycle trace. |
| C05 | Unexpected exit follows bounded reconnect without overlapping attempts, or the configured close/leave action when reconnect is disabled. | Generation trace, independent-policy scenario, and process timeline. |
| C06 | Cleanup failure blocks reconnect and remains visible to the user. | Fault-injected adapter trace and UI state. |
| C07 | An attached process is detached, never terminated, on tab close or application quit. | External process ID and survival check. |
| C08 | An owned process is closed only after the configured quit decision. | Process timeline and confirmation recording. |
| C09 | Closing during start, discovery, reconnect delay, or detach is idempotent. | Race-focused coordinator scenarios. |
| C10 | Observer exceptions do not corrupt lifecycle state or suppress cleanup. | Fault-injected observer scenarios. |

## D. Native hosting and layout

| ID | Expected behavior | Required evidence |
|---|---|---|
| D01 | The PuTTY client area fills its host without title bar, frame, or clipping. | Screenshots at each required scale factor. |
| D02 | Resize, maximize, restore, and splitter drag keep every native window synchronized. | Recording and native/client rectangle trace. |
| D03 | Tab switching hides inactive native windows and reveals only the selected session in each leaf. | Recording and native visibility trace. |
| D04 | A tab can dock left, right, top, bottom, or center using an unambiguous preview. | Recording for every drop target. |
| D05 | Nested horizontal and vertical splits preserve ratios across resize and restart. | Workspace layout data and before/after screenshots. |
| D06 | Drag cancellation and invalid drops leave the layout unchanged. | Before/after layout hash and recording. |
| D07 | Closing the last tab collapses empty split branches without losing surviving sessions. | Recording and saved layout. |
| D08 | Reset Layout returns all open sessions to one tab group without closing processes. | Process IDs, recording, and saved layout. |
| D09 | Moving between mixed-DPI monitors preserves usable bounds and crisp shell rendering. | Per-monitor screenshots and placement trace. |
| D10 | A missing monitor is repaired to a visible work area on restart. | Saved invalid placement and repaired result. |

## E. Session productivity

| ID | Expected behavior | Required evidence |
|---|---|---|
| E01 | Duplicate creates a new tab with an indexed title and the same saved-profile reference. | Unit cases, recording, and open-session data. |
| E02 | Rename changes only the open-session title, survives restart, and obeys length/content bounds. | Unit cases and workspace diff. |
| E03 | Orphan PuTTY and KiTTY windows can be discovered and attached explicitly. | Isolated-desktop recording and ownership trace. |
| E04 | Detach returns a hosted session to an ordinary top-level terminal window. | Recording, style/parent trace, and surviving PID. |
| E05 | Native menu commands are capability-gated and target the correct session. | Recording for supported and unsupported backends. |
| E06 | Tab order, active tab, and session titles survive restart. | Core insertion-boundary cases plus exact-package command transitions, before/after workspace IDs, and a fresh-process restart recording. |
| E07 | Foreground-only hotkeys do not fire while another application is active. | Isolated-desktop keyboard recording. |
| E08 | Keyboard navigation reaches the tree, tabs, splitters, menus, dialogs, and terminal host. | Accessibility walkthrough. |

## F. Automation and credentials

| ID | Expected behavior | Required evidence |
|---|---|---|
| F01 | Script compilation preserves CR, LF, and CRLF exactly. | Unit fixtures with emitted typed steps. |
| F02 | A script without a final line ending does not send Enter. | Unit fixture and isolated-terminal capture. |
| F03 | `_SLEEP` and supported `_KEY` commands compile to bounded typed steps. | Valid/invalid compiler scenarios. |
| F04 | Unknown internal commands, invalid Unicode, excess size, depth, delay, or step count fail before delivery. | Boundary scenario log. |
| F05 | Multi-session send captures session IDs and generations before execution. | Executor trace with one replaced target. |
| F06 | One slow session cannot freeze or indefinitely block other targets. | Bounded-concurrency and timeout trace. |
| F07 | Cancellation stops pending targets and reports per-target outcomes without payload text. | Executor scenarios and diagnostic scan. |
| F08 | Stored and prompt-only credentials are delivered once after readiness delay. | Fake-vault/sink timing trace. |
| F09 | Partial credential delivery is surfaced and never automatically retried. | Fault-injected sink scenario. |
| F10 | Secrets are absent from workspace files, clipboard formats, logs, exceptions, crash output, and result strings. | Automated redaction scan using canary secrets. |
| F11 | Secret buffers and leases are cleared on success, failure, cancellation, timeout, and disposal. | Unit/fault-injection evidence plus code audit. |
| F12 | Automation uses targeted native messaging and never global input or foreground focus. | Static API scan and isolated-desktop focus test. |
| F13 | Profile deletion offers independent retain/forget/cancel choices and never deletes vault data after a failed workspace save. | Fault-injected store/vault trace plus dialog recording. |
| F14 | Bulk replacement previews a bounded target set, snapshots every old entry before writing, and reports complete or incomplete rollback without secret text. | Fault-injected vault scenarios, canary result scan, and dialog recording. |
| F15 | Per-profile automatic login is disabled by default, runs once per connected lifecycle generation, is cancelled by exit/replacement/detach/close, and blocks the startup script unless credential delivery completes. | Workspace/default scenarios, lifecycle fault trace, and isolated-terminal capture. |
| F16 | Send Script target checkboxes persist by stable open-session ID, legacy workspaces default every target to checked, and a failed save restores the previous checkbox state. | Schema migration and save/rollback scenarios plus exact-package dialog reopen and full-restart recording. |
| F17 | Script file load accepts only bounded strict UTF-8 with an optional UTF-8 BOM and preserves exact line endings; save emits bounded no-BOM UTF-8 and atomically preserves the previous destination on validation, cancellation, or commit failure. | Core malformed/UTF-16/BOM/byte/character/surrogate fixtures, exact byte round trip, cancelled and failed-commit destination checks, staging-residue scan, and exact package manifest. |

## G. Import, export, and preferences

| ID | Expected behavior | Required evidence |
|---|---|---|
| G01 | Tree export contains folders and profiles but no sessions, layout, shell state, or secrets. | Export fixture and schema assertion. |
| G02 | Import rejects malformed UTF-8, excessive data, duplicate IDs, cycles, unknown fields, and secret-shaped fields. | Boundary and adversarial file/clipboard fixtures. |
| G03 | Replace, keep, replace-existing, and remap modes preview exact counts before mutation. | Merge scenarios and dialog recording. |
| G04 | Remap rewrites folder and profile references without collisions. | Deterministic merge fixtures. |
| G05 | Import persistence is atomic and cancellation before commit leaves no change. | Fault-injected file-service trace and hashes. |
| G06 | Theme, menu, toolbar, sidebar, close-button, start-page, sorting, and quit preferences survive restart. | Settings recording and workspace diff. |
| G07 | Invalid preference values are repaired to documented bounds. | Normalizer scenarios and malformed fixture. |
| G08 | Unknown future preference fields survive read compatibility policy or are rejected without overwrite, as specified. | Same-schema unknown-field scenario plus forward-version fixture. |
| G09 | Theme switching leaves all semantic resources resolvable. | Resource-key test and screenshots. |
| G10 | Portable configuration uses the selected portable location without modifying the installed-user workspace. | Pure location-policy scenarios plus directory and registry snapshots. |
| G11 | MTPuTTY XML migration preserves supported hierarchy/connection fields, ignores credentials, command lines, scripts, layout, and settings, and previews every skip/default before mutation. | Nested/full/exported XML fixtures, secret-canary scan, adversarial bounds, and dialog recording. |
| G12 | External server-tree export/import and private-format clipboard paste always disarm automatic login while preserving its non-secret bounded delay. | File/clipboard round-trip fixtures with an armed source profile and a same-ID local vault canary. |
| G13 | Opening and saving a profile with an unavailable backend preserves its explicit identifier and prevents launch. | Profile-editor recording and before/after workspace diff. |
| G14 | PuTTY, KiTTY, and custom backend paths resolve independently; a missing explicit path never falls back to another backend. | Resolver scenarios and isolated launch recording. |
| G15 | A failed workspace save rolls back in-memory add, edit, rename, duplicate, clipboard-paste, executable-selection, settings, hotkey, theme, folder-expansion, drag, and layout mutations and reapplies the prior UI projection. | Fault-injected store plus before/after UI model/resource snapshot. |
| G16 | The bounded command palette discovers available and unavailable shell actions, explains disabled state, and invokes the same operation as existing menus, toolbar controls, and hotkeys. | Core catalog/search bounds plus exact-package isolated-desktop UI Automation routing into two existing dialogs. |
| G17 | Toolbar actions persist as an ordered bounded list of stable command IDs; unavailable IDs stay visible and disabled, editing never remaps them silently, execution uses the shared command path, and the result survives restart. | Core normalization/store bounds plus exact-package isolated-desktop editor, routing, workspace, and fresh-process UI Automation checks. |
| G18 | Connection sources expose bounded, stable, secret-free records and diagnostics; source provenance prevents cross-source collisions, refresh preserves local-only settings, and every built-in source is discoverable through the shared command path. | Core contract/materialization/adoption/rollback cases, disposable temporary-HKCU adapter checks, schema-6 round trip, and exact-package isolated-desktop command-palette discovery by display text and stable ID. |
| G19 | Protected credential providers have stable bounded non-secret metadata, an explicit bounded default composition, disposable secret semantics, and provider-neutral UI; changing the source-level provider does not require changing credential workflows or workspace data. | Core descriptor/catalog null/duplicate/excess/default cases, custom-provider presentation and composition checks, real disposable Windows provider round trip/bulk rollback, provider-name source scan, and exact-package isolated-desktop credential-deletion prompt. |
| G20 | Automation directives have stable bounded metadata and unambiguous source-level composition; providers can expand only into the existing typed text/key/delay model, cannot bypass global plan bounds, and do not expose arguments or exception text in diagnostics. | Core descriptor/catalog duplicate/excess/result-bound cases, custom routing and cancellation, provider-failure redaction, compiler/executor aggregate-text and delay checks, single-compiler composition scan, Windows adapter regression, exact package manifest, and exact-current-package isolated selected/broadcast `_SLEEP`/`_KEY` delivery with transcript hashes and cleanup evidence. |
| G21 | Terminal engines expose captured bounded metadata and one lifecycle-host adapter; profile preview, executable selection, launch, reconnect, capability routing, and attachment use the same unambiguous registration without PuTTY-specific view construction or cross-backend fallback. | Adapter null/duplicate/excess/window-class/executable-name/preview-bound cases, copied-profile custom routing, lifecycle-host and ownership checks, PuTTY/KiTTY composition, MainWindow/ProfileEditor bypass scan, Windows adapter regression, exact package manifest, and exact-current-package isolated dynamic Settings, launch, reconnect, native-settings, and attach/detach/reattach evidence. |

## H. Resilience and security

| ID | Expected behavior | Required evidence |
|---|---|---|
| H01 | Arguments with spaces, quotes, Unicode, leading dashes, and maximum lengths cannot alter the intended launch structure. | Structured-argument builder boundary scenarios and adapter fixtures. |
| H02 | Executable validation rejects missing files, directories, and unsupported targets with actionable errors. | Resolver adapter scenarios and UI recording. |
| H03 | Workspace and transfer parsers have bounded bytes, nodes, depth, strings, and collections. | Workspace/transfer boundary scenarios, rejected-save primary hash, and allocation profile. |
| H04 | No code path uses `SendInput`, `SendKeys`, `keybd_event`, or unconditional foreground activation. | Static scan of source and packaged imports. |
| H05 | Native calls check errors and preserve enough context for diagnosis without exposing secrets. | Fault-injection scenarios and log review. |
| H06 | Rapid open/close, repeated docking, and reconnect storms do not leak processes, handles, or native children. | Repeated isolated-desktop soak with before/after metrics. |
| H07 | Application quit completes within its timeout and reports resources it cannot clean. | Fault-injected quit trace. |
| H08 | Unhandled background exceptions are observed and presented without corrupting workspace persistence. | Fault-injection trace and restart recovery. |

## Sign-off

Release sign-off records every row, its state, evidence location, tester, date,
and candidate hash. Any **Fail** or **Not run** row prevents a stable release.
A **Blocked** row requires an explicit documented waiver and cannot cover core
launch, hosting, cleanup, persistence, credential, or automation safety.
