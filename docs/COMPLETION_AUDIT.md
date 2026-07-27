# Completion audit

Audit date: 2026-07-26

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
| Current build and tests | Formatting; 28 Core scenario groups; 30 named Core checks; all Windows adapter checks; manual-recorder verifier self-test and headless cancel/preflight; isolated full-solution Release build with zero warnings/errors; source-safety scans | Proven |
| Current distribution | Exact `0.1.0-script-files-final` portable, framework-dependent, and Velopack artifacts with recursive manifest; pinned Docker build/runtime image | Proven structurally |
| Current-package G20/G21 desktop routing | The exact portable EXE repeated selected/broadcast `_SLEEP`/`_KEY` delivery, dynamic PuTTY/KiTTY Settings composition, launch, two reconnect replacements, terminal settings, and external attach/detach/reattach on isolated desktops. Three passing summaries record the package hash, normal cleanup, and no global input, foreground activation, or desktop switch | Proven |

Current exact artifact identities:

- portable EXE: 72,109,045 bytes,
  SHA-256 `01238B553DDD54BEDC11054695C221F2093EDCA046F9046D30AEA7878085B6EB`;
- portable ZIP: 66,705,714 bytes,
  SHA-256 `3E41A0B7E9232B8DA73A84498E0A25EB7506026E074254FC69A8BB17FDEF42B3`;
- unsigned Setup: 73,993,867 bytes,
  SHA-256 `89D4966C3EAA48BDFDAE6E7F3129E90E85D95554C0F4296EEACC5A93BAE105D4`;
- Docker image `nmtputty:script-files-final`,
  `sha256:e293fad7833a465e32747fa2667ac762545cff3a26b0fa68968737308cea53b0`.

## Remaining evidence blockers

| Blocker | Why existing evidence is insufficient | Required environment |
|---|---|---|
| Literal pointer workflows | Accessible commands and shared transactions prove behavior, but do not prove pointer previews/hit-testing for tree move, tab reorder, middle-click close, docking, or splitter resize | Dedicated desktop with authorized physical pointer input |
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
