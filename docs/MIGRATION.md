# Migrating from MTPuTTY

NMT PuTTY can import the common server-tree structure from an MTPuTTY XML
configuration or exported tree. This is a compatibility reader, not a claim
that MTPuTTY has a published or stable interchange schema.

The official MTPuTTY
[FAQ](https://ttyplus.com/multi-tabbed-putty/faq/) says its configuration is
stored in `mtputty.xml`, normally below the user's TTYPlus application-data
folder or beside the executable in portable mode. The official
[changelog](https://ttyplus.com/multi-tabbed-putty/changelog/) records the
addition of tree import and export in version 1.5. MTPuTTY does not publish a
schema, so NMT PuTTY recognizes only these observed structures:

- a complete configuration with `MTPutty/Servers/Putty`;
- an exported tree with `Servers/Putty`;
- nested `Node` elements whose `Type` is `0` for a folder or `1` for a server.

## What is imported

- folder names and hierarchy;
- server display name, host, username, protocol, and port;
- the referenced PuTTY saved-session name;
- fresh NMT PuTTY IDs for every imported folder and profile.

Connection type values are mapped to Raw, Telnet, Rlogin, SSH, and Serial.
Profiles with no explicit connection type default to SSH and are counted in the
preview so they can be reviewed before connecting.

## What is deliberately not imported

- `Password`, `PlainPassword`, or other credential-like fields;
- `CLParams` or other free-form command lines, because they can contain a
  password switch or arguments whose meaning cannot be safely reconstructed;
- scripts, script delays, or login automation;
- MTPuTTY window layout, hotkeys, application preferences, or open sessions.

NMT PuTTY never decrypts an MTPuTTY password. If a migrated profile needs a
saved credential, set it explicitly afterward; it will be stored through
Windows Credential Manager and not in the workspace.

## Import procedure

1. In MTPuTTY, export the server tree, or make a private backup of
   `mtputty.xml`.
2. In NMT PuTTY, choose **Server → Import / Export → MTPuTTY saved
   sessions…** and select the XML file. The separate **PuTTY saved sessions…** item reads PuTTY's Windows
   registry and is not the MTPuTTY migration path. The picker starts at
   `%APPDATA%\TTYPlus\mtputty.xml` when the normal per-user configuration is
   present; browse elsewhere for a portable configuration or exported tree.
3. Review the compatibility summary. It reports imported items, ignored
   sensitive fields, skipped nodes, and protocols that defaulted to SSH.
   The imported mixed folder/server encounter order becomes the initial manual
   tree order. Replace reproduces that order; merge keeps existing items in
   place and appends newly imported siblings in their MTPuTTY order.
4. Choose a merge mode. “Merge and remap collisions” preserves the current
   tree and assigns fresh IDs to colliding imported items.
5. Review migrated profiles before connecting, especially profiles reported as
   having a defaulted protocol.
6. Re-enter any optional saved credentials through NMT PuTTY.

The live workspace is not changed by parsing or previewing. Applying a preview
uses the normal atomic workspace-save path; a save failure restores the
previous in-memory tree.

## Parser safety boundary

The compatibility reader:

- accepts at most 2 MiB of XML;
- prohibits DTDs and external entity resolution;
- limits XML depth, element count, folder count, profile count, and field
  length;
- rejects duplicate structured fields and malformed numeric values;
- ignores MTPuTTY sections outside `Servers/Putty`, including the internal
  PuTTY-session cache;
- creates no credential-vault entries and returns no imported secret text.

The Core scenario suite includes sanitized complete-configuration and tree-only
fixtures under `tests/fixtures/mtputty`. They exercise the file reader as well
as field mapping, fresh identifiers, ignored internal-cache data, and
credential/command/script exclusion. The fixtures contain no user data or real
credential ciphertext.

Because scripts, hostnames, usernames, and server names may themselves be
sensitive, keep both the source XML and any NMT PuTTY tree export private.

## Upgrading an existing NMT PuTTY workspace

Workspace schema 13 adds `shellPreferences.showSendBar`, which shows the
Quick Send bar below the terminals. Toggle it from the status bar, the
command palette (`view.toggle-send-bar`) or Settings > Appearance. Schema 12
and older workspaces load with the Send bar hidden and every other preference
unchanged (fixture `tests/fixtures/workspace/schema-12-shell-preferences.json`).
The first successful save writes schema 13.

Workspace schema 12 adds an optional colour tag to each folder (`color`:
`red`, `orange`, `yellow`, `green`, `blue` or `purple`), edited in the Folder
properties dialog. Servers and nested folders inherit the nearest tagged
folder; the tag is shown as a stripe on session tabs and the Sessions
navigator and as a swatch in the server tree. Schema 11 and older folders load
untagged, and untagged folders omit the field, so server-tree exports without
tags stay readable by earlier versions (fixture
`tests/fixtures/workspace/schema-11-folder-tree.json`). Copy/paste, duplicate
and tree export/import carry the tag.

Workspace schema 11 adds eight semantic tokens to custom theme palettes:
`onAccent`, `terminalBackdrop`, `selection`, `focusRing`, `hoverSurface`,
`pressedSurface`, `disabledText` and `tabActiveIndicator`. A custom palette
saved with schema 10 or older has them derived from its base colours on load
(see [Customization](CUSTOMIZATION.md#themes-and-appearance)), so an existing
light or dark custom theme keeps its character. Invalid tokens in a schema 11
or newer palette are repaired the same way, and saved colours are never
rewritten for contrast; only the rendered copy is adjusted. Fixture:
`tests/fixtures/workspace/schema-10-custom-theme.json`. The first successful
save writes the current schema.

Workspace schema 10 adds an independent startup-script delay and optional
global fixed-interval reconnect. Older workspaces retain zero script delay
and keep global reconnect off. Existing profile reconnect choices continue
to apply. Credential changes made in Server Properties stay in the configured
credential provider and are rolled back if saving the profile fails.
Layout saving remains enabled independently of session restoration, and tabs
remain at the top until a different position is selected in Settings > Appearance.

Schema 10 also adds up to 20 recent connections containing endpoint metadata
and optional saved-profile IDs, without credentials, usernames, arguments or
scripts. History starts empty and can be cleared on the Start page. Servers
and Open sessions tool panes save their pin, auto-hide, float and dock choices.
Existing server-pane side and width settings remain in effect. New shortcut
actions are added without changing existing assignments; unassigned actions
can be configured in Settings > Hotkeys. Ctrl+` now toggles application/terminal focus,
and Apps (also accepted as WinMenu) opens the integrated terminal menu when a
terminal has focus.

Workspace schema 5 added the per-tab Send Script target choice. Schema 6 adds
optional `connectionSourceId` and `connectionSourceItemId` provenance to saved
profiles. Schema 7 adds the stable-ID manual tree-order sequence. Schema-6 and
older workspaces remain readable: every legacy tab keeps the safe checked
default, every legacy profile initially has no invented source identity, and
an older workspace keeps its existing selected sort until the first manual
drag captures the displayed order.

Schema 8 increases the initial session-sidebar width from 280 to 320 pixels.
An existing schema-7 workspace using the exact old default is upgraded once;
any non-default width selected by the user remains unchanged.

Schema 9 adds a bounded `pendingCredentialDeletionProfileIds` queue. Existing
workspaces receive an empty queue. It contains only stable GUIDs and is used to
retry an explicit credential-forget request after a provider failure.

When the user explicitly refreshes a built-in PuTTY or KiTTY source, a legacy
profile with the same compatible backend and saved-session name can be adopted
and stamped with that source's stable identity. Sources with the same item ID
remain independent. Refresh updates source-owned endpoint metadata but preserves
the local profile name, arguments, script, automatic-login and reconnect
settings, batch choice, credentials, and tree placement.

The first successful workspace save writes the current schema (13) atomically. No profile,
folder, layout, active-tab, or credential-vault data is removed by this
migration.
