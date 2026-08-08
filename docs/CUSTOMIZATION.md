# Customization and extension boundaries

NMT PuTTY is intended to be changed without turning `MainWindow` into a second
application framework. New behavior belongs behind a small contract in the
core project, with Windows-specific code implemented in the WPF application.

This document defines the supported extension seams and the constraints that
keep them testable, portable, and safe.

## Dependency direction

The dependency direction is:

```text
WPF views and Windows adapters
              |
              v
       application services
              |
              v
   core models and pure policies
```

Core code must not reference WPF, Win32 handles, the registry, Windows
Credential Manager, file dialogs, or concrete PuTTY processes. Adapters may
depend on the core contracts. Views call application services and must not
duplicate lifecycle, layout, import, or automation policy.

## Terminal backends

`ITerminalHost` is the UI-facing host boundary. Process discovery, native
window parenting, resize synchronization, and cleanup remain in the Windows
adapter. Terminal-title tracking is also an adapter concern; the shell receives
only bounded title-change notifications and presents the live native title
beneath the session's persistent display name.

`ITerminalBackendAdapter` is the source-level engine boundary for external
native-window executables. One adapter supplies a captured
`TerminalBackendDescriptor`, a bounded suggested `.exe` file name, launch
preview generation, owned `ILifecycleTerminalHost` creation, and existing
window attachment. `TerminalBackendAdapterCatalog` accepts at most 32 adapters,
requires an explicit registered default, rejects duplicate IDs, and rejects
ambiguous window classes among attachable adapters.

`TerminalBackendAdapterRegistration` enforces declared launch/attach
capabilities, copies every profile before passing it to adapter code, limits
launch previews to 32,768 single-line characters, and rejects a null lifecycle
host. `MainWindow` receives one catalog at its composition root. Profile
editing, executable selection, launch, reconnect, automation capability
resolution, native-window discovery, and attach all use that same catalog;
views do not construct `PuttyHost` or `PuttyCommandBuilder` directly.

Additional compatible backends are implemented as adapters rather than
protocol conditionals in the view:

- PuTTY and compatible executables;
- KiTTY-compatible launch and attach behavior;
- a test double that never creates a process or native window.

The current adapter contract deliberately models an external `.exe` with a
native window. A future in-process or ConPTY-native engine needs an explicit
pathless-host extension to this contract; it must not fake an executable path
or bypass lifecycle ownership.

Executable locations are persisted in `TerminalBackendPaths`, keyed by the
descriptor's canonical identifier. A custom backend with no configured
executable prompts for its adapter's validated suggested file name, persists
the chosen existing `.exe` atomically, and remains unavailable after
cancellation or save failure. Executable resolution never falls back to PuTTY
for a different explicit backend.

Saved-session discovery is a separate `IConnectionSource` capability. A source
chooses a stable source ID, item identity comparison, display name, and target
folder independently of terminal launch capabilities. PuTTY and KiTTY use
different current-user registry roots and source IDs, so identically named
records remain distinct even if they eventually target compatible terminal
engines.

A backend must declare its capabilities. The intended capability set is:

```text
Launch
Attach
Detach
Resize
SendText
SendSpecialKey
NativeMenu
Reconnect
```

The shell must hide or disable unsupported actions through
`TerminalBackendActionPolicy`. It must not infer support from an executable
filename. The same policy is enforced again at the automation sink, so a stale
or indirect command cannot bypass disabled text or special-key capabilities.

A missing backend identifier on a legacy profile resolves to the configured
default. An explicit identifier that is no longer registered remains
unavailable and visible as an error; it must not silently fall back to a
different backend.

`TerminalBackendPicker` preserves an unavailable identifier as a visible
choice. Merely opening and saving a profile therefore cannot replace a removed
custom backend with PuTTY.

Lifecycle ownership is part of the contract. An owned process may be closed by
the application. An attached process must default to detach, never destructive
termination. Backend exceptions are converted to lifecycle failures and must
not escape into WPF event handlers.

## Connection sources and session importers

`IConnectionSource` is the Core-owned boundary for refreshable external
connection inventories. `ConnectionSourceCatalog` accepts at most 32 unique
sources. A read returns at most 4,096 items and 64 structured diagnostics; IDs,
names, endpoint fields, and diagnostic codes are individually normalized and
bounded. The source descriptor also declares whether item IDs are
case-sensitive.

`ConnectionSourceItem` deliberately exposes only display name, backend, saved
session, protocol, endpoint, port, and username. It cannot carry credentials,
private-key material, extra arguments, scripts, automatic-login state,
reconnect settings, batch choice, or arbitrary profile objects. Core alone
materializes profiles from these records.

Schema 6 stores stable `(connectionSourceId, connectionSourceItemId)`
provenance. Refresh first matches that pair using the source's comparer. For
legacy profiles without provenance, the built-in registry flow can adopt a
matching backend/saved-session record once and stamp its origin. A refresh
updates source-owned endpoint metadata while preserving locally managed display
names, arguments, scripts, login/reconnect/batch choices, credentials, and tree
placement. Two sources with the same item ID never update one another.

`ConnectionSourceSynchronizationService` reads and validates one catalog entry,
then asks `WorkspaceTreeCommitService` to refresh and save in one transaction.
An empty result is a true no-op. Validation, cancellation, or save failure
restores the exact prior objects and configuration.

File and tree importers use a related preview pipeline:

```text
read bounded input
    -> parse and validate
    -> create an import preview
    -> select a merge policy
    -> apply once
    -> persist atomically
```

The built-in PuTTY/KiTTY registry adapter implements the refreshable contract.
The server-tree and MTPuTTY transfer services use the preview pipeline. Future
source-level adapters can cover portable registry exports, OpenSSH config
files, or organization-managed inventories.

Importer requirements:

- enforce byte, node-count, and nesting limits before materializing a tree;
- reject duplicate and cross-kind identifiers;
- never import passwords, private-key material, or credential-shaped fields;
- report skipped or repaired items explicitly;
- preserve the current workspace until the user accepts a preview;
- use stable identifiers where the source provides them, otherwise generate
  new identifiers and rewrite references as one transaction.

`WorkspaceTreeCommitService` owns tree apply-and-save transactions. Replacement
operations reconcile folders and profiles by stable ID so unchanged saved items
remain the same live objects used by open sessions; genuinely new items and all
append operations are copied away from previews and clipboard payloads. Removal
and move operations likewise preserve the identity of unaffected live objects.
Replacement and append transactions reject empty, duplicate, cross-kind,
dangling, and cyclic tree identities before mutation. Every operation validates
the complete resulting workspace and restores the exact prior objects, tree
fields, configurations, and shell preferences on validation, save, or
cancellation failure. Views must use this boundary rather than assigning
workspace collections or implementing rollback directly.

## Automation commands

Script syntax is compiled by `TerminalScriptCompiler` into bounded, typed
steps. Execution consumes compiled steps; it does not re-parse user text.

`IAutomationDirectiveProvider` is the source-level syntax extension seam.
`AutomationDirectiveDescriptor` defines a stable lowercase provider ID, one
bounded uppercase directive name, and bounded display text.
`AutomationDirectiveCatalog` captures at most 32 providers and rejects null
descriptors, duplicate IDs, and ambiguous directive names. The built-in
`_SLEEP` and `_KEY` directives are ordinary registrations in this catalog.

A provider receives only the directive argument and returns either a stable
non-secret error code or at most 16 existing typed steps:

- `SendTerminalText`;
- `SendTerminalKey`; or
- `DelayTerminalAutomation`.

Providers cannot add shell execution, file includes, environment expansion,
credential access, native handles, or a parallel executor. The compiler
revalidates every returned step, the normal line/step/delay limits still apply,
and all compiled text together is capped at 1 MiB. The executor repeats the
plan validation so an externally constructed plan cannot bypass the compiler.
Provider exception text and directive arguments are never copied into format
errors.

`MainWindow` receives the optional catalog at the application composition root
and constructs one shared compiler for profile validation, Send Script, and
post-connect automation. A source-level custom build registers a provider
there; provider selection is not persisted and arbitrary binary loading is not
supported.

A future behavior that cannot be expressed as the three existing steps is not
a directive-provider change. It must extend the typed model, compiler and
executor bounds, sink capability policy, redacted diagnostics, and
success/failure/cancellation/timeout tests together.

`TerminalScriptFileService` is the single script-file boundary. It accepts
strict UTF-8 with an optional UTF-8 BOM, preserves CR/LF text exactly, and
enforces 1 MiB byte and character limits. Save emits no BOM and commits through
a unique same-directory staging file only after validation, asynchronous write,
and disk flush. Validation failure, cancellation, or commit failure preserves
the prior destination and cleans the staging file. Views must not call
`File.ReadAllText` or `File.WriteAllText` directly for scripts.

Automation must remain targeted to a captured session identifier and lifecycle
generation. It must never use foreground focus, global keyboard injection,
`SendKeys`, or retries that can duplicate partially delivered secrets.

## Credential providers

`ICredentialVault` is the low-level persistence boundary for secrets.
`ICredentialProvider` adds stable composition metadata without exposing secret
values. `CredentialProviderDescriptor` accepts a lowercase bounded ID and a
bounded display name. `CredentialProviderCatalog` contains at most 16 unique
providers, requires an explicitly registered default, captures its immutable
descriptor once, and exposes exact-ID lookup.

`MainWindow` accepts that catalog at its composition boundary and routes store,
retrieve, delete, bulk replacement, and automatic delivery through the selected
provider. Credential entry, bulk update, Settings, deletion, and unavailable
messages derive their text from the captured descriptor; they do not name the
Windows implementation. The default application composition registers
`WindowsCredentialManagerProvider`, while a source-level custom build can inject
another provider without changing view or workflow code.

Every provider must preserve these semantics:

- callers receive a disposable one-use lease;
- managed and unmanaged buffers are cleared on every exit path;
- secret values never appear in logs, exceptions, `ToString()`, workspace
  JSON, clipboard formats, or automation results;
- retrieval occurs only after the target session reaches its configured
  readiness delay;
- credential delivery is attempted once per lifecycle generation and is never
  retried after a partial or failed delivery in that generation.

Credential references are stable metadata; credentials themselves are not
workspace properties. `AutoLoginEnabled` and `AutoLoginDelaySeconds` are
non-secret behavior metadata, but external server-tree export/import must force
`AutoLoginEnabled` off. Private-format clipboard import does the same even
though it also creates fresh profile IDs. A transferred profile may be
re-enabled only through an explicit local edit.

Provider selection is currently source-level, not a persisted user preference
or an arbitrary binary-plugin loader. Changing it therefore cannot silently
strand or reinterpret an existing provider's protected entries.

## Themes and appearance

Themes are resource dictionaries selected through a normalized preference.
Views consume semantic resources rather than literal colors:

```text
WindowBrush
SurfaceBrush
SurfaceAltBrush
BorderBrush
TextBrush
MutedTextBrush
AccentBrush
AccentHoverBrush
SuccessBrush
WarningBrush
DangerBrush
```

A custom theme must provide the complete semantic resource set. Theme loading
is allow-listed from application resources; arbitrary XAML files are not
loaded from the workspace because XAML is executable object-graph input.
The always-visible status-bar Appearance action exposes System, Light, Dark,
and Custom as a themed single-selection list. Saving applies that selection
and the shell visibility preferences in one persistence transaction; a failed
save restores the prior palette and shell projection. The View menu mirrors
the same normalized value with one exclusive check.

Every application-owned `Window` explicitly uses `AppWindowStyle`. The style
owns the custom caption, caption-button states, content presenter, and
`WindowChrome` behavior; individual dialogs must not recreate or locally
override that frame. `WindowChromeBoundsManager` is also part of this shared
boundary because borderless maximize behavior must respect the active
monitor's work area. The shared template draws no outer frame, and the manager
disables DWM non-client rendering and suppresses the optional Windows 11
border colour without removing the invisible resize hit area; individual
windows must not reintroduce a literal or theme-coloured outer border.
The native manager retains the `WS_THICKFRAME` sizing capability but strips
standard, dialog, raised, client, and static painted edge styles. Resizing
belongs to the shared `WindowChrome` hit area and Windows sizing loop, not to a
system-painted frame.

Application-owned controls and popups must use the semantic brushes above.
Do not introduce `SystemColors`, literal light/dark surfaces, or stock control
templates that ignore dynamic resources. Confirmation, warning, error, and
recovery prompts use `AppMessageBox`; native `MessageBox.Show` is a theme and
chrome regression. Native open/save pickers are the exception because they are
owned and themed by Windows.

When adding a semantic colour, update the default resources, `ThemeService`,
`ThemePalette`, its validator/normalizer, the custom-theme editor, persistence
coverage, and both light/dark visual checks together. Control-state colour
must remain semantic: selection, focus, hover, disabled, danger, and warning
states must not infer meaning from a particular palette value.

Terminal colour palettes are separate from shell themes. Palette values belong
to the connection profile or a named palette model and are passed to a backend
only when that backend advertises palette support. The built-in PuTTY and KiTTY
descriptors advertise `TerminalBackendCapability.NativeSettings`, not a
programmatic palette action: PuTTY 0.84 exposes font and colour changes through
its native
[Change Settings system-menu command](https://the.earth.li/~sgtatham/putty/0.84/htmldoc/Chapter3.html#using-changesettings),
which NmTputty exposes as a direct session-header and Session-menu action.
Custom backends should advertise `NativeSettings` only when their host adapter
can open an equivalent native editor. A future backend can opt into
`TerminalBackendCapability.Palette` only when its adapter implements an
explicit programmatic palette operation.

## Application branding

Application branding is a source-level asset seam, separate from theme and
terminal-state icons:

```text
src/NmTputty.App/Assets/nmtputty-icon.png
    -> scripts/build-icon.ps1
    -> src/NmTputty.App/Assets/nmtputty.ico
```

The PNG is the replaceable transparent master. Keep it square, leave
transparent padding around one strong silhouette, and verify it remains
recognizable at 16 pixels. `build-icon.ps1` deterministically writes PNG-backed
16, 20, 24, 32, 40, 48, 64, 128, and 256 pixel frames into the ICO. The ICO is
generated source: do not edit it independently of the master.

`NmTputty.App.csproj` embeds the ICO into every application executable.
`package.ps1` supplies the same ICO to Velopack for Setup and compares a
pixel-normalized 32-pixel hash extracted from the portable,
framework-dependent, installed-input, and Setup executables. Packaging fails
if any user-visible executable silently falls back to a generic icon. Neither
the PNG nor ICO is copied beside the published application, so portable and
installed payload inventories remain minimal.

## Shell commands and menus

New commands should be exposed as `ICommand` instances or application-service
operations. Keyboard shortcuts, menus, toolbars, tab context menus, and the
command palette must invoke the same command rather than separate handlers.

A command defines:

- a stable identifier;
- a localized display name;
- an optional default shortcut;
- an availability predicate derived from current state;
- one asynchronous execution path;
- whether it changes persisted state;
- whether it requires confirmation.

Availability predicates must be side-effect free. Long-running commands must
support cancellation and prevent overlapping execution where re-entry would be
unsafe.

`ShellCommandDescriptor` is the Core-owned metadata boundary. Identifiers and
all user-facing fields are normalized and length-bounded. The catalog is
limited to 256 unique commands, search input to 128 characters, and output to
100 deterministic results. Search requires every token to occur across the
name, category, description, keywords, identifier, or shortcut. Unavailable
commands remain in results for discoverability and supply a reason; the
palette's Run action stays disabled.

`MainWindow.BuildCommandPaletteCommands` currently projects 35 existing shell
operations. Each registration delegates to the same action used by its menu,
toolbar, status, tab, or hotkey entry point. The palette never implements
connection, persistence, confirmation, or dialog behavior itself.

`ShellPreferences.ToolbarCommandIds` persists only stable command IDs. The
normalizer keeps at most eight unique IDs in user order. A missing legacy
property receives the six-action default; an explicit empty collection remains
empty. Invalid IDs are dropped, while syntactically valid IDs not present in
the current catalog are preserved so an optional future command can return
without losing the user's choice.

`ToolbarActionsWindow` edits that bounded sequence and makes unknown entries
visible and removable. `MainWindow` projects the saved IDs into themed buttons,
retains the default buttons' established Automation IDs, and renders an unknown
ID as a disabled placeholder. Each click resolves a fresh registration and
rechecks availability before delegating to the shared operation; the toolbar
does not retain a stale execution delegate or invent a fallback command.

## Settings evolution

Persisted settings are versioned data, not an object dump. A new setting needs:

1. a safe default in the model;
2. normalization with explicit bounds;
3. forward-compatible JSON behavior;
4. migration coverage from every supported schema version;
5. recovery behavior for malformed values;
6. documentation in the relevant user-facing feature page.

Unknown future properties are ignored. A document whose schema version is
newer than the application supports must not be overwritten.

## Plugin boundary

In-process third-party binary plugins are intentionally not a release-one
feature. They would run with the same authority as saved credentials and
terminal processes, making the security and support boundary too broad.

Customization in the first stable release is source-level and data-driven:

- replaceable adapters registered by the application composition root;
- themes selected from packaged resource dictionaries;
- configurable terminal executables and launch options;
- versioned import/export data;
- bounded automation scripts;
- command and layout preferences.

If binary plugins are introduced later, they require a separate threat model,
signed package metadata, explicit capability grants, version negotiation, and
preferably out-of-process isolation. They must not receive credential leases or
raw native handles by default.

## Review checklist

Before accepting an extension, verify:

- core remains independent of WPF and Win32;
- the extension has one small contract and a replaceable test double;
- cancellation, timeout, and disposal behavior are defined;
- inputs are bounded before allocation or recursion;
- persisted changes use normalization and atomic storage;
- attached processes cannot be terminated accidentally;
- secret-bearing values are disposable and diagnostics are redacted;
- no behavior relies on foreground focus or global input;
- capability-dependent UI is disabled when unsupported;
- unit tests cover success, failure, cancellation, and malformed input.
