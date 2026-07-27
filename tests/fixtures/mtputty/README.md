# MTPuTTY compatibility fixtures

These files are sanitized interoperability fixtures, not user backups.

`mtputty-1.7-complete.xml` follows the complete version 1.7 configuration
shape publicly shown in the MTPuTTY configuration-dump discussion, including
the global, server, internal-cache, and hotkey sections. Hosts, names, commands,
and the credential value are synthetic. The credential canary exists only to
prove that migration does not return secret-bearing data.

`mtputty-exported-tree.xml` exercises the tree-only `Servers/Putty` envelope
documented by NMT PuTTY's compatibility boundary.

Do not replace these fixtures with a real configuration unless it has been
reviewed and irreversibly sanitized.
