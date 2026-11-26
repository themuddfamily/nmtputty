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
Views consume semantic resources rather than literal colors. Theme selection
lives in one place, Settings > Appearance (System, Light, Dark and Custom as a
themed single-selection list, plus **Customize…** for the palette editor).
Tools > Settings, `Ctrl+Shift+,`, the command palette (`tools.appearance`)
and the View > Theme submenu all reach the same normalized value. Saving
applies the selection and the shell visibility preferences in one persistence
transaction; a failed save restores the prior palette, shell projection and
every other Settings category.

### Resource dictionary layout

`App.xaml` merges one aggregate, `src/NmTputty.App/Themes/Theme.xaml`, which in
turn merges (in this order):

| File | Contents |
| --- | --- |
| `Themes/Brushes.xaml` | Design-time default brushes (light values), semantic tokens and folder colour tags. |
| `Themes/Typography.xaml` | Font-size scale, icon font, implicit `TextBlock` style and named text styles. |
| `Themes/Spacing.xaml` | Spacing scale, inset and gap thickness helpers, icon button sizes. |
| `Themes/Controls/Window.xaml` | `AppWindowStyle` and `WindowCaptionButtonStyle` (custom chrome). |
| `Themes/Controls/Buttons.xaml` | Implicit `Button` style, `AccentButtonStyle`, `IconButtonStyle`, `IconButtonSmallStyle`. |
| `Themes/Controls/Inputs.xaml` | `TextBox`, `PasswordBox`, `ComboBox`, `CheckBox`, `Label`, `GroupBox` templates. |
| `Themes/Controls/ScrollBars.xaml` | `ScrollBar` templates. |
| `Themes/Controls/Lists.xaml` | `TreeView`, `ListBox` and `ListBoxItem` templates. |
| `Themes/Controls/DataGrid.xaml` | `DataGrid`, headers and cells. |
| `Themes/Controls/Menus.xaml` | `Menu`, `MenuItem`, `ContextMenu` and `MenuSeparatorStyle`. |
| `Themes/Session.xaml` | Session-specific styles: `TabStatusDotStyle`, `FolderTagSwatchStyle`. |

Brushes are always referenced with `DynamicResource`; `StaticResource` is used
only within a single dictionary (typography and spacing values). The brush
values in `Brushes.xaml` are design-time defaults. At runtime `ThemeService`
writes frozen brushes under the same keys into `Application.Resources`, which
takes precedence over the merged dictionaries. A new control style belongs in
the matching `Themes/Controls/` file, not in `App.xaml` or a view.

### Brush tokens

The brush keys below are the complete theme-owned set (`ThemeService.BrushKeys`).
A custom theme provides every one of them. Palette property names (in the
workspace JSON, camel-case) are shown in parentheses.

```text
Base colours
WindowBrush              (window)
SurfaceBrush             (surface)
SurfaceAltBrush          (surfaceAlternate)
BorderBrush              (border)
TextBrush                (text)
MutedTextBrush           (mutedText)
AccentBrush              (accent)
AccentHoverBrush         (accentHover)
SuccessBrush             (success)
WarningBrush             (warning)
DangerBrush              (danger)

Semantic tokens (workspace schema 11)
OnAccentBrush            (onAccent)            text and glyphs drawn on Accent
TerminalBackdropBrush    (terminalBackdrop)    backdrop behind embedded terminals
SelectionBrush           (selection)           selected rows and items, under Text
FocusRingBrush           (focusRing)           keyboard focus indicator
HoverSurfaceBrush        (hoverSurface)        interactive surface under the pointer
PressedSurfaceBrush      (pressedSurface)      interactive surface while pressed
DisabledTextBrush        (disabledText)        disabled foreground
TabActiveIndicatorBrush  (tabActiveIndicator)  stripe on the active session tab
```

Control state must use these tokens: hover and pressed use `HoverSurfaceBrush`
and `PressedSurfaceBrush`, keyboard focus uses `FocusRingBrush`, disabled
content uses `DisabledTextBrush`, and text on accent fills (the accent button,
checked boxes) uses `OnAccentBrush`. Session state dots use `TabStatusDotStyle`
with `AccentBrush`, `SuccessBrush`, `WarningBrush` and `DangerBrush`; the
broadcast banner, targeted-tab bars and pane outlines use `WarningBrush`.

### Palette tokens, derivation and contrast

- **Derivation.** A palette saved before schema 11 has the eight semantic
  tokens derived from its base colours on load
  (`ThemePaletteValidator.DeriveSemanticTokens`): `onAccent` is the more
  legible of white or near-black on `accent`; `terminalBackdrop` is the fixed
  `#101318`; `selection` blends accent into surface (30 %); `focusRing` is the
  accent when it has at least 3:1 contrast against the window colour, otherwise
  the accent hover colour; `hoverSurface` is the alternate surface;
  `pressedSurface` blends border and alternate surface; `disabledText` blends
  muted text toward the window colour; `tabActiveIndicator` is the accent.
  An individually invalid token in a newer palette is repaired the same way,
  from that palette's own base colours, so a light custom palette never gains
  dark-theme tokens. Invalid base colours fall back to the dark defaults.
- **Contrast checks.** The theme editor reports (does not block) pairs below
  WCAG AA for normal text (4.5:1): `Text` on `Window` and `OnAccent` on
  `Accent` (`ThemePaletteValidator.CheckContrast`).
- **Render-time repair.** Saved palettes are never rewritten for contrast.
  `ThemePaletteValidator.EnsureReadable` returns a copy for rendering in which
  a `Text` or `OnAccent` colour below 4.5:1 is replaced by the more legible of
  white or near-black.
- **Built-in themes.** `ThemeService.LightPalette` and `DarkPalette` supply
  every token; `ThemePalette` property defaults are the dark theme.

### High Contrast

When `SystemParameters.HighContrast` is on, `ThemeService` ignores the requested
theme (including Custom) and maps every brush to a `SystemColors` value; the
requested theme is restored automatically when High Contrast is turned off.
`ThemeService` also listens to `SystemParameters.StaticPropertyChanged` and
`SystemEvents.UserPreferenceChanged`, so contrast, colour-scheme and System
light/dark changes apply at runtime; `App.OnExit` calls
`StopWatchingSystemTheme`.

| Token | System colour |
| --- | --- |
| Window, Surface, TerminalBackdrop, Selection | Window |
| SurfaceAlt, HoverSurface, PressedSurface | Control |
| Border, Text, MutedText, Danger | WindowText |
| Accent, Success, FocusRing, TabActiveIndicator | Highlight |
| AccentHover, Warning | HotTrack |
| OnAccent | HighlightText |
| DisabledText | GrayText |

Selection stays on the window colour because list text keeps `WindowText`;
selected list, combo and grid items instead carry an accent outline so
selection remains visible.

### Folder colour tags

Folders carry an optional colour tag (workspace schema 12): None, Red, Orange,
Yellow, Green, Blue or Purple, edited in the Folder properties dialog.
Each tag maps to a fixed mid-tone brush token chosen to read on light and dark
surfaces. These tokens are not part of the custom palette and are not changed
by the theme editor:

```text
FolderTagRedBrush      #D13438
FolderTagOrangeBrush   #CA5010
FolderTagYellowBrush   #C19C00
FolderTagGreenBrush    #498205
FolderTagBlueBrush     #0078D4
FolderTagPurpleBrush   #8764B8
```

Views never reference these brushes directly. They bind a `ColorTag`
(`FolderColorTag`) to `FolderTagSwatchStyle`, a `Border` style that is
collapsed for untagged items and otherwise takes the matching brush. It draws
the stripe on session tabs and in the Sessions navigator and the swatch in the
server tree. Servers and subfolders inherit the nearest tagged ancestor.

### Typography

`Themes/Typography.xaml` defines a scale anchored on the 13px Segoe UI body
size set by `AppWindowStyle`. Use the named `TextBlock` styles instead of raw
`FontSize` values.

| Style | Size | Weight | Use |
| --- | --- | --- | --- |
| `TextCaption` | 11 | Normal | Secondary metadata: tab subtitles, shortcuts, row details |
| `TextBody` | 13 | Normal | Body text |
| `TextBodyStrong` | 13 | SemiBold | Emphasised body text |
| `TextSubtitle` | 16 | SemiBold | Section headings and dialog prompts |
| `TextTitle` | 20 | SemiBold | Dialog and pane titles |
| `TextDisplay` | 28 | SemiBold | Hero text on empty and start pages |

The size values are also resources: `FontSizeCaption`, `FontSizeBody`,
`FontSizeSubtitle`, `FontSizeTitle`, `FontSizeDisplay` and `FontSizeIcon` (14).
The implicit `TextBlock` style sets only `Foreground` to `TextBrush`.
`IconGlyph` renders Segoe Fluent Icons with a Segoe MDL2 Assets fallback
(`IconFontFamily`), centred; it deliberately does not inherit the implicit
style so the glyph follows its parent's foreground (for example an icon
button's hover, pressed or disabled colour). Glyphs are decorative: the owning
control carries the accessible name.

### Spacing and button styles

`Themes/Spacing.xaml` defines a 4px scale; prefer it over ad-hoc margins.

| Resource | Value |
| --- | --- |
| `Space1`, `Space2`, `Space3`, `Space4`, `Space6` (double) | 4, 8, 12, 16, 24 |
| `Inset1`, `Inset2`, `Inset3`, `Inset4`, `Inset6` (Thickness) | uniform 4, 8, 12, 16, 24 |
| `GapRight1`, `GapRight2`, `GapLeft2`, `GapTop2`, `GapBottom2` | one-sided 4 or 8 gaps between siblings |
| `IconButtonSize`, `IconButtonSmallSize` | 28, 22 |

Button styles (`Themes/Controls/Buttons.xaml`): the implicit `Button` style is
the standard bordered button (hover, pressed, focus-ring and disabled states
from the tokens above); `AccentButtonStyle` is the primary call to action
(accent fill, `OnAccentBrush` text; one per dialog or toolbar);
`IconButtonStyle` is a square borderless button for a glyph with
`HoverSurface`/`PressedSurface` states, `DisabledText` foreground and a
two-pixel `FocusRing` shown only for keyboard focus; `IconButtonSmallStyle` is
its 22px variant for dense rows. Icon buttons must set an
`AutomationProperties.Name`.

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

Application-owned controls and popups must use the semantic brushes above and
contain no literal colours. `SystemColors` appears only in `ThemeService`'s
High Contrast mapping; do not introduce it in views, literal light/dark
surfaces, or stock control templates that ignore dynamic resources. Confirmation, warning, error, and
recovery prompts use `AppMessageBox`; native `MessageBox.Show` is a theme and
chrome regression. Native open/save pickers are the exception because they are
owned and themed by Windows.

When adding a semantic colour, update `Themes/Brushes.xaml`, the built-in
palettes and High Contrast mapping in `ThemeService`,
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

`ToolbarActionsEditor` (hosted in Settings > Toolbar) edits that bounded
sequence and makes unknown entries visible and removable. `MainWindow` projects the saved IDs into themed buttons,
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
