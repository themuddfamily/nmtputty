# Contributing

## Development loop

Build the full solution and run the core checks before submitting changes:

```powershell
dotnet build nmtputty.sln -c Release
dotnet run --project tests/NmTputty.Core.Tests/NmTputty.Core.Tests.csproj -c Release --no-build
```

Keep platform-neutral behavior in `NmTputty.Core`. Keep P/Invoke, the Windows
Registry, and WPF types in `NmTputty.App`.

## Safety rules for terminal automation

- Never use system-wide `SendInput`, `SendKeys`, simulated keyboard devices, or
  foreground-window switching.
- Keyboard hooks may observe configured shortcuts but must ignore injected
  events and must verify the foreground process belongs to the application
  before consuming anything.
- Never assume the currently focused window belongs to NMT PuTTY.
- Every delivery mechanism must address a specific session owned by the app.
- Integration tests that interact with windows must run on an isolated desktop
  or CI worker, never a contributor's active desktop.
- Never store passwords in the workspace or include them in process arguments.

## Quality bar

- warnings are errors
- public behavior needs an executable check
- external processes must have bounded startup waits and explicit ownership
- cancellation and teardown must not leak PuTTY processes
- schema changes require a migration and backward-compatibility fixture
- unrelated user configuration must never be modified during tests
