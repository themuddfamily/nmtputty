# Server-tree UI fixtures

`sort-and-sidebar.nmtptree.json` is a deterministic, secret-free transfer used
to verify mixed folder/profile ordering, nested expansion, sidebar placement,
width, visibility, and restart persistence. Its hosts use the reserved
`.invalid` domain and must never be connected during UI acceptance.

`duplicate-session.nmtptree.json` targets the acceptance-only loopback listener
on port 62530. It verifies that one saved Raw profile can own several
independent embedded PuTTY sessions and that wrapper duplication preserves the
profile's startup script without copying credentials.
