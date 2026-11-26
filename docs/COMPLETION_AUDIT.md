# Completion audit

Audit date: 2026-08-08

## Decision

The original objective is not yet complete. The current source and packages
implement the MTPuTTY-style workflows and the requested maintainability and
customization seams, but the remaining release evidence includes physical
input, mixed-DPI, clean-user installation, and signed-release checks that
cannot be replaced by narrower unit or adapter tests.

## Proven current state

| Requirement | Current evidence | Decision |
|---|---|---|
| Modern maintainable implementation | .NET 8 solution with UI-independent Core policy, WPF/Win32 adapters, warning-free Release build, and documented dependency direction | Proven |
| MTPuTTY workflow parity | The feature-by-feature [product matrix](PRODUCT.md) and [parity matrix](PARITY.md) link Core, adapter, exact-package, and isolated-desktop evidence for profiles, trees, tabs, native hosting, reconnect, docking, automation, credentials, import/export, themes, and packaging | Proven except the explicit hardware/environment rows below |
| Source-level customization | Bounded command, connection-source, credential-provider, automation-directive, and terminal-engine catalogs are composed at application roots; themes, toolbar actions, hotkeys, terminal paths, and layout preferences are data-driven | Proven |
| Script files | Strict UTF-8 (optional UTF-8 BOM only), 1 MiB byte/character limits, exact line endings, no-BOM save, unique same-directory staging, flush-before-replace, cancellation/failure preservation, and staging cleanup | Proven headlessly |
| Current build and tests | Formatting; 29 Core scenario groups; 30 named Core checks; all Windows adapter checks; manual-recorder verifier self-test and headless cancel/preflight; isolated full-solution Release build with zero warnings/errors; source-safety scans | Proven |
| Current distribution | Current `dist/` portable, framework-dependent, and Velopack `0.1.15` artifacts with a 17-payload recursive manifest and release-input identity; packaging retains the stable Setup path, pins SDK 9.0.316 and locked dependencies, and rejects changed inputs under a reused version | Proven structurally |
| Tree context targeting and properties | A real WPF tree regression selects a server, context-targets a different folder through its header, and proves that the folder becomes the sole target. It also proves type-specific actions: saved servers expose **Properties…**, while folders expose **Folder properties…** (name and colour tag; previously **Rename folder…**, **UI changed in design pass; re-verification pending**). The Properties action reuses the live-verified profile editor and atomic save path | Proven at the WPF adapter boundary; profile persistence live verified |
| Canonical protocol labels | The exact `0.1.11` portable EXE exposed `SSH, Telnet, Rlogin, Raw, Serial` in both Quick Connect and Server Properties, with no `Ssh` item. The same run completed profile create/edit/restart/delete without changing stored protocol semantics | Proven on an isolated desktop |
| Compact session bar | The exact `0.1.8` portable EXE rendered the session bar at 33 px, exposed zero visible `Connected` subtitle text elements, retained `Connected` as `ItemStatus` on both tabs, and left no new PuTTY/NMT process | Proven on an isolated desktop |
| Sidebar default, flash-free launch, and terminal refocus | The exact `0.1.10` portable EXE persisted the new 320-pixel sidebar default. The exact `0.1.13` package kept all four owned PuTTY windows hidden until embedded. Its corrected regression began with the server search box holding both WPF and native focus, delivered PuTTY's native child-click notification, proved the search box lost focus, and required both input queues to name the exact PuTTY HWND. The selected-tab and explicit-command paths repeated this before and after restart; all processes cleaned up normally | Proven on an isolated desktop |
| Close confirmation | The exact `0.1.6` portable EXE exposed **Don't warn me again** on the close prompt. A checked **No** left the setting enabled; a checked **Yes** persisted both close preferences; and a fresh-process close skipped the prompt, ended only its owned PuTTY process, removed the tab, and left no new PuTTY/NMT process. The immediately preceding exact package also proved native `WarnOnClose=1` suppression and mixed ownership | Proven on an isolated desktop |
| Current-package G20/G21 desktop routing | The exact portable EXE repeated selected/broadcast `_SLEEP`/`_KEY` delivery, dynamic PuTTY/KiTTY Settings composition, launch, two reconnect replacements, terminal settings, and external attach/detach/reattach on isolated desktops. Three passing summaries record the package hash, normal cleanup, and no global input, foreground activation, or desktop switch | Proven |

Current exact artifact identities:

- portable EXE: 72,141,776 bytes,
  SHA-256 `27EDC6FD6A3EE443A7504B3F2E6238B154E41BA0F86E43318CFD84C0B8C5B1E2`;
- portable ZIP: 66,738,779 bytes,
  SHA-256 `76A98710D668DDBEC3EDE08E2AF94D74AAE011243AFDCF587316576A232B6B59`;
- unsigned Setup: 74,027,041 bytes,
  SHA-256 `4AF9FACE8B57D9726F8414A13139521B35A95D7E63DD02880B3E3DF3B7044FBB`;
- full installer package: 69,514,785 bytes,
  SHA-256 `C871616158ECF359ABEC1EEBEDE2EBB412AD3525E97E88F1E4D1FDEAFE7E47E7`.

## Remaining evidence blockers

| Blocker | Why existing evidence is insufficient | Required environment |
|---|---|---|
| Literal pointer workflows | Accessible commands and shared transactions prove behavior, but do not prove physical main-window edge/corner resize, pointer previews/hit-testing for tree move, tab reorder, middle-click close, docking, or splitter resize | Dedicated desktop with authorized physical pointer input |
| Physical hotkey chord | Router and focus adapters reject foreign/injected input and target the correct HWND, but no literal hardware chord has been recorded | Dedicated desktop with authorized physical keyboard input |
| Mixed-DPI movement | Same-DPI multi-monitor placement and removed-monitor repair are live verified; cross-DPI transition behavior remains unmeasured | Windows machine/VM with mixed effective DPI monitors |
| Clean-user installer lifecycle | Package structure is verified, but install, upgrade, launch, uninstall, shortcut cleanup, and per-user residue have not run as a clean standard user | Disposable clean-user Windows VM |
| Release signature | The generated binaries are intentionally unsigned development artifacts | Authorized code-signing certificate/service |

The passive [physical-input acceptance recorder](MANUAL_ACCEPTANCE.md) now
stages the exact package and automatically observes the remaining pointer,
hotkey, and monitor transitions without injecting input. It reduces the next
attended desktop session to the literal actions themselves; it does not replace
the required operator witness or create evidence until that session is run.

## Classification

No known functional source gap remains in the current parity matrix after the
strict script-file service and current-package G20/G21 desktop passes. The
outstanding items are:

- literal physical-input or mixed-DPI hardware evidence;
- clean-user installer evidence; or
- external signing authority.

They must remain pending. The goal can be marked complete only after each row
above has exact current-package evidence (or an explicitly approved scope
change), every resulting artifact is re-hashed, and the final requirement
matrix contains no pending row.
