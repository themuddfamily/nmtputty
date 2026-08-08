# Security model

NmTputty is a terminal-window manager. It does not implement SSH, validate host
keys, decrypt terminal traffic, or inspect terminal output. PuTTY or the selected
compatible client remains the security boundary for protocols and terminal
authentication.

MTPuTTY includes optional password and post-login automation, so feature parity
requires an explicit secret-handling design before implementation.

## Assets

- Saved server and folder configuration
- Optional username and credential reference
- Optional password or token stored by the operating-system vault
- Post-login scripts, which may themselves contain sensitive text
- PuTTY/KiTTY process handles and window handles
- Workspace layout, theme, and application preferences

Passwords, tokens, private keys, and terminal contents are never ordinary
workspace fields.

## Threats

The design addresses:

- accidental secret persistence in workspace JSON, backups, quarantine files,
  portable bundles, logs, exceptions, crash dumps, or clipboard payloads;
- process-list disclosure through command-line arguments;
- sending automation to the wrong window;
- stale HWND reuse after a terminal exits;
- global keyboard injection affecting whichever application has focus;
- malicious or malformed imported profile/script data;
- launch metadata that could be reinterpreted as a PuTTY option;
- unbounded scripts, delays, payloads, or reconnect loops;
- another local process reading this process's memory or sending window
  messages; and
- accidental deletion or replacement of credentials during bulk operations.

The following cannot be fully prevented by an ordinary desktop wrapper:

- compromise of the current Windows account;
- administrative/debugger access to process memory;
- a malicious replacement PuTTY executable;
- a compromised remote host; or
- screen capture/keylogging elsewhere on the machine.

NmTputty must make these boundaries clear rather than claim stronger protection.

## Credential storage

The preferred Windows adapter uses Windows Credential Manager with a generic
credential target derived only from an application namespace and stable profile
ID. The workspace stores the non-secret reference, never the secret.

Rules:

1. Vault use is opt-in per profile.
2. Saving a profile and saving its credential are separate operations with
   explicit failure handling.
3. A workspace export contains references but no vault contents.
4. Portable mode never copies or exports credentials. On another account or
   machine, the user is prompted again.
5. Deleting a profile asks separately whether its vault entry should be
   deleted. Cancellation leaves both unchanged.
6. Bulk credential updates use a preview, explicit confirmation, bounded
   selection, and rollback reporting.
7. Vault identifiers and usernames may be logged only after ordinary
   user-data redaction rules; secrets are never logged.
8. A retrieved secret is held in a disposable mutable buffer, used once, and
   cleared immediately afterward.
9. Automatic login is a separate, disabled-by-default per-profile choice. Its
   workspace fields contain only the opt-in flag and bounded readiness delay.

No fallback may store plaintext or reversible application-wide encryption keys
beside the workspace. If the operating-system vault is unavailable, the safe
fallback is prompting for the current connection.

The Core secret boundary is implemented as
`NmTputty.Core.Security.ICredentialVault` and `CredentialLease`.
`ICredentialProvider` adds only bounded non-secret identity/display metadata;
`CredentialProviderCatalog` accepts at most 16 unique registrations and
requires an explicit default. The shell receives that catalog at construction
and captures the selected descriptor instead of owning a Windows vault. All
credential UI text follows that descriptor, and a source scan rejects a
hard-coded built-in provider name outside its adapter.

The default Windows adapter uses the generic-credential APIs in
`NmTputty.App.Services.WindowsCredentialManagerProvider`, validates the returned
blob, and clears managed and unmanaged temporary buffers. The Session menu exposes
explicit prompt-only, store-and-send, send-stored, and forget actions. Delivery
captures the selected session ID and lifecycle operation generation before any
delay; every retry, reconnect, or host replacement advances the automation
generation and invalidates the old target. Profile deletion asks
separately whether matching vault entries should be retained or forgotten and
does not touch the vault if workspace persistence fails. Checked-server bulk
replacement previews every target and is limited to 64 unique profiles. It
retrieves all prior entries before the first write and restores attempted
targets in reverse order after a cancellation or write failure; the result
separately reports an incomplete rollback. A Windows-only adapter regression
round-trips a random generic-credential target and deletes it in `finally`.
Packaged loopback acceptance additionally covers prompt store/send, stored
send, automatic post-restart delivery, script ordering, explicit forget, and
missing-entry behavior. A second packaged run covers checked-server preview,
two independent vault targets, two-profile automatic delivery, canary-free
workspace/process metadata, and explicit cleanup. Core failure injection still
covers partial-write rollback, rollback failure, and cancellation; the Windows
adapter suite additionally bulk-updates and cleans two random targets. A stored
credential is sent after connection only when that profile explicitly enables
automatic login.

Server-tree transfer uses a separate versioned envelope that includes only
folder and profile structures. Open sessions, layouts, shell preferences, and
vault payloads are excluded; size/depth/count bounds and secret-like property
rejection run on both export and import. Export and import both force
`AutoLoginEnabled` to false so a transferred profile ID cannot arm delivery of
an existing local vault entry. Private-format clipboard paste also remaps IDs
and forces the setting off. Duplicating a saved profile or folder creates new
profile IDs and likewise disarms automatic login. Scripts and host metadata may
still be sensitive user data, so exported tree files and clipboard payloads
must be treated as private configuration even though they contain no vault
secret.
The private clipboard/legacy JSON exchange path applies the same typed field
bounds, rejects unknown and secret-shaped properties before typed
materialization, uses strict UTF-8 for files, and caps both serialized output
and streaming input. Its file export uses a unique same-directory temporary
path and checks cancellation before replacement.
File transfer uses strict UTF-8 and bounded streaming reads. Export writes and
flushes a same-directory temporary file, checks cancellation before commit, and
atomically replaces the destination. Encoded buffers are cleared, and failure
to remove a temporary file is surfaced rather than silently ignored.

Legacy MTPuTTY XML is a separate, import-only compatibility boundary. The
reader prohibits DTDs and external entities and bounds bytes, depth, elements,
fields, folders, and profiles. It reads only the `Servers/Putty` tree and maps
structured connection fields. Password-like elements, free-form `CLParams`,
scripts, automation delays, application settings, layouts, and internal PuTTY
cache nodes are skipped and counted without being copied into the result. The
importer does not implement MTPuTTY password decryption and never creates a
vault entry. Its typed result still passes through the normal explicit
merge/replace preview and atomic workspace save.

## Credential entry

Credential entry uses a password-capable control whose value is not data-bound
to a long-lived view model string. The UI passes a short-lived buffer directly
to the vault or one-shot automation operation, then clears it.

Reveal-password controls, clipboard copy, drag/drop, undo history, telemetry,
and diagnostic serialization are disabled for secret fields. Paste may be
supported only as an explicit user action into the password control; NmTputty
must not read the system clipboard in the background.

`CredentialEntryWindow` and `BulkCredentialUpdateWindow` use unbound
`PasswordBox` controls. On explicit confirmation, the shared conversion
boundary copies from `SecurePassword` through a zero-freed unmanaged allocation
into a temporary cleared character array and then a disposable
`CredentialLease`. Closing or cancellation clears the control. Results and
previews render only non-secret options and target names; callers dispose the
lease after vault/send completion.

When a user deletes profiles and requests credential removal, schema 9 persists
only their GUIDs in a bounded cleanup queue in the same transaction as the tree
removal. Credential Manager deletion then runs independently per ID. Completed
IDs are removed atomically; failures remain retryable after restart. Neither
credential contents nor usernames are written to the queue. Load, merge, save,
and cleanup retry all reconcile the queue against live profile IDs before any
deletion, so re-importing a stable profile ID cannot delete that profile's new
credential.

## Terminal automation

Automation targets a terminal only after all of the following are revalidated:

- the session is in the `Running` lifecycle phase;
- the expected process is still alive;
- the HWND exists and belongs to that process;
- the native class still matches the class captured when that HWND was hosted;
- the operation generation matches the currently hosted terminal; and
- the user selected that session or explicitly included it in a bounded
  multi-session operation.

The native host repeats HWND, PID, process-liveness, and class checks immediately
before text, key, focus, visibility, resize, native-menu, or detach operations.
Text and special keys are then delivered through bounded, handle-specific
window messages with a timeout, with identity revalidated again at every
message boundary.

The direct native-settings action repeats the same identity checks. It scans a
bounded copy of the selected terminal's current system menu and requires one
unique enabled normalized `Change Settings` label; it does not trust a
hard-coded PuTTY/KiTTY command number or accept a disabled, duplicate, submenu,
or separator item. The resolved `WM_SYSCOMMAND` is posted only to that terminal
HWND. No global input or foreground activation is used.

Terminal focus is also handle-specific. After validation, the UI thread
temporarily attaches its input queue only to the selected PuTTY UI thread,
sets and verifies focus on that exact HWND, and detaches in `finally`. It does
not call a foreground-activation API, raise another window, or generate input.
Cleanup also validates an attached HWND before restoring it. If the original
window vanished or its handle was reused, NmTputty drops the stale reference
without touching the replacement window. Successful detach or owned-process
termination releases the associated process wrapper and exit subscription.
Optional terminal-title synchronization reads at most 128 characters only
after the same HWND/PID/class validation, removes control characters, and
applies the bounded unique-title policy before updating a tab.
The implementation must not use `SendInput`,
`SendKeys`, `keybd_event`, foreground-window stealing, or equivalent global
input.

Because login readiness cannot be reliably inferred without inspecting terminal
output, automatic login requires an explicit per-profile delay or a user action.
The UI must describe this limitation. Cancellation interrupts sleeps and stops
before the next payload.

Credential delivery is a separate one-shot service, not a generated script.
Prompt-only leases are sent without vault mutation; stored credentials are
retrieved only after the readiness delay. The service copies into one mutable
delivery buffer, clears temporary/retrieved buffers in `finally`, and never
retries. Results explicitly distinguish “text may have arrived but Enter
failed,” because an
automatic retry in that state could append or submit a duplicate password.
The application starts at most one post-connect automation run for a session
and lifecycle generation. Process exit, reconnect, replacement, detach, close,
shutdown, profile mutation/deletion, bulk credential replacement, and an
explicit manual credential action cancel the previous run. A configured
startup script is withheld unless automatic credential delivery completed in
full; it therefore cannot be blindly typed into a password prompt after a
missing credential or partial submit. Credential delivery and the following
script share the same immutable session ID and lifecycle generation; the script
never rebuilds its target from a newer session state.

## Scripts

- Script files and inline scripts are untrusted text.
- Maximum encoded size, line count, line length, delay, and total runtime are
  enforced before execution.
- Internal commands use a strict grammar; unknown commands fail visibly.
- Source-level directive providers have bounded stable metadata, a 32-entry
  catalog, and a 16-step expansion limit. They may emit only the existing
  text/key/delay step types.
- File includes, shell execution, environment expansion, and arbitrary plugins
  are not supported by the base script language.
- CR/LF behavior is explicit and tested, including a file without a final line
  ending.
- Script files accept only strict UTF-8 with an optional UTF-8 BOM. Save emits
  no BOM and uses bounded same-directory staging plus flush-before-replace;
  validation failure, cancellation, or commit failure preserves the prior
  destination and cleans staging residue.
- Multi-session sends snapshot the intended session IDs first and revalidate
  every target immediately before each send.
- Script previews identify the number of targets and whether secret material is
  referenced without displaying that material.

The Core script compiler enforces these syntactic and size/delay boundaries
before execution, including a 1 MiB aggregate compiled-text budget after
provider expansion. Provider arguments and exception messages are replaced by
stable non-secret error codes. Compiled text-step diagnostics expose only
character count; they never render the text payload.

The Core executor accepts a snapshot of session IDs and lifecycle generations.
It independently revalidates plan type, key, delay, step, total-delay, and
aggregate-text bounds, including for plans not created by the compiler. Every
sink call must revalidate process, HWND, class, and generation atomically;
target-unavailable and generation-mismatch results remove only that target.
Delivery concurrency and timeout are bounded, delays occur once per plan step,
and no execution result contains the text payload.

## Executable trust

NmTputty permits a custom terminal executable for maintainability and KiTTY
compatibility, but it must display the resolved path before first use. A future
optional policy may pin publisher/signature or file hash. NmTputty never
downloads or updates PuTTY silently.

Source-level terminal adapters have captured bounded descriptors and suggested
`.exe` file names. Their catalog is limited to 32 unique IDs and one attachable
backend per native window class. Registration copies profiles before adapter
calls, caps launch previews at 32,768 single-line characters, enforces declared
launch/attach capabilities, and rejects null lifecycle hosts. A custom
backend's executable is selected explicitly, validated as an existing `.exe`,
and persisted atomically; cancellation, invalid selection, or save failure
cannot fall back to PuTTY or another backend.

Arguments are constructed as an argument list, not concatenated into a shell
command. Passwords are never command-line arguments. Profile-controlled values
are bounded and validated for their protocol-specific role.

Workspace JSON is capped before deserialization and its collections, persisted
strings, scripts, pane data, and dock graph are validated before load or save.
Serialization itself uses a bounded stream and cannot replace the previous
workspace after crossing the output budget. Registry import reads only
allowlisted non-secret PuTTY/KiTTY endpoint values, maps them through a bounded
Core service, and skips malformed, duplicate, or excess entries. Password and
other credential-named registry values are never read; imported identity is
scoped by backend so same-named sources cannot overwrite one another.

Owned PuTTY/KiTTY startup clones the selected saved session (or Default
Settings) into a uniquely named, marked temporary registry key. It copies the
bounded session values, writes `WarnOnClose=0` only to the clone, and launches
with that clone through a structured `-load` argument. Discovery deletes it;
the next launch removes marked stale clones after a hard crash. Cleanup refuses
to delete an unmarked key, and the user's real saved session is never changed.

## Diagnostics and recovery

Structured diagnostics use stable codes and allowlisted metadata. Exception
messages, command lines, scripts, environment variables, terminal text, and
vault payloads are excluded. Workspace quarantine and backup routines operate
only on non-secret workspace data.

Failures remain scoped to one session. A vault, script, terminal, or reconnect
failure must not corrupt the workspace or block unrelated sessions.

## Release blockers

A release is blocked by any of the following:

- secret fields in workspace, clipboard, export, logs, or process arguments;
- global input or focus-stealing APIs;
- automation without PID/HWND/generation revalidation;
- an unbounded input, delay, retry, or target set;
- a credential buffer retained after its operation;
- bulk credential mutation without preview and confirmation;
- silent executable download/replacement; or
- interactive automation tested on a desktop another person is using.

## Required security tests

1. Workspace/save/export/backup/quarantine files contain no supplied secret.
2. Process arguments and diagnostics contain no supplied secret.
3. Clipboard session copies contain no vault payload.
4. Vault retrieval returns a disposable buffer and disposal clears it.
5. Missing/unavailable vault degrades to a prompt without rewriting data.
6. Deleted and recreated profiles cannot inherit an old secret accidentally.
7. HWND/PID/generation mismatch prevents every send.
8. Timeouts and cancellation stop before subsequent script commands.
9. Static scanning rejects global input and focus-stealing calls.
10. Bulk update partial failure reports exact non-secret outcomes and supports a
    safe retry.
