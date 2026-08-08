# Terminal lifecycle contract

Terminal process and window ownership must be governed by one explicit,
cancellable state machine. WPF controls presentation; it must not infer
lifecycle from whether a native child happens to be visible.

## States

| State | Meaning |
| --- | --- |
| `Created` | Session metadata exists; no start or attach attempt has begun |
| `Starting` | An owned terminal process is being launched |
| `DiscoveringWindow` | Waiting for the eligible top-level terminal HWND |
| `Hosting` | The known HWND is parented into its NmTputty host |
| `Running` | Process and hosted window are healthy enough for user operations |
| `Reconnecting` | A bounded replacement attempt is in progress after an unexpected exit |
| `Detached` | The HWND is a standalone top-level window and no longer hosted |
| `Exited` | The terminal ended normally and no retry is scheduled |
| `Failed` | Startup, discovery, hosting, or retry exhausted with a diagnostic |
| `Disposing` | Ownership-specific cleanup is running exactly once |
| `Disposed` | No further operation is legal |

`Running` means process/window readiness, not proof that an SSH login succeeded.
NmTputty must not scrape terminal output or guess protocol authentication state.

## Ownership

Every session has immutable process ownership:

- `Owned` — NmTputty launched the process and may close it according to the
  configured close policy.
- `Attached` — NmTputty adopted an existing HWND and must default to detaching,
  not terminating, when the tab closes.

Ownership does not change when the view is moved between layout panes. A user
can explicitly detach either kind of session; reattaching must preserve the
original ownership record.

The Windows adapter exposes this immutable fact as
`ITerminalHost.OwnsProcess`. `PuttyHost.CloseProcess()` restores and detaches an
external HWND instead of posting `WM_CLOSE`; only an owned host may close or
terminate its process. Close-tab and application-quit prompts describe these
two outcomes separately.

## Events and transitions

| Current | Event | Next | Required action |
| --- | --- | --- | --- |
| `Created` | Start owned | `Starting` | Validate executable/profile and create linked cancellation |
| `Created` | Attach orphan | `Hosting` | Revalidate PID, class, title, and HWND before reparenting |
| `Starting` | Process created | `DiscoveringWindow` | Begin bounded polling without blocking the UI thread |
| `DiscoveringWindow` | Eligible HWND found | `Hosting` | Capture original parent/style before mutation |
| `Hosting` | Parent/style/size applied | `Running` | Publish ready state exactly once |
| Start/host state | Timeout or process exit | `Failed` | Restore what was mutated and retain a user-facing diagnostic |
| `Running` | Detach requested | `Detached` | Restore top-level styles/parent and safe visible bounds |
| `Detached` | Attach requested | `Hosting` | Revalidate the same process/HWND |
| `Running` | Normal exit | `Exited` | Apply normal-termination tab policy |
| `Running` | Unexpected exit | `Reconnecting` or `Exited` | Evaluate configured policy and retry budget |
| `Reconnecting` | Replacement hosted | `Running` | Reset transient failure state |
| `Reconnecting` | Cancelled/exhausted | `Exited` or `Failed` | Stop all timers/tasks and expose final reason |
| Any live state | Dispose | `Disposing` | Cancel first, then apply ownership close/detach policy |
| `Disposing` | Cleanup complete | `Disposed` | Release handles/subscriptions exactly once |

All transitions must be serialized per session. Late callbacks from a previous
start attempt carry an operation generation and are ignored after cancellation
or replacement.

## Termination policies

Normal and unexpected termination are configured independently:

- `CloseTab`
- `LeaveTab`
- `Reconnect` (unexpected termination only)

The normal-exit setting selects `CloseTab` or `LeaveTab`. If automatic reconnect
is disabled for a profile, the independent unexpected-exit setting selects the
same two actions; otherwise `Reconnect` takes precedence. These policies apply
after a process exit, when no live window can remain.

Explicit close is a separate ownership decision: an externally attached window
is detached and left running, while an owned process is ended through the
lifecycle coordinator. Attached sessions never opt into reconnect without a
saved launch profile.

Every launched owned process is also assigned to a private Windows job with
`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`. This is the fallback for installer-forced
termination or a manager crash, where the WPF close path cannot run. A
successful explicit detach clears that policy and closes the job handle before
the terminal is treated as external. Attached processes never enter the job.

Owned PuTTY/KiTTY launches suppress the terminal's duplicate close warning by
cloning the selected saved session (or Default Settings) to a uniquely named,
marked temporary session and setting `WarnOnClose=0` only on that clone. The
structured launch arguments load the clone, which is deleted after native
window discovery. A later launch removes only marked stale clones left by a
hard crash. The user's real saved-session value is never modified; if the
registry is unavailable, launch remains functional and PuTTY retains its own
warning.

Explicit close and detach first persist the projected remaining tab order,
active session, legacy profile list, and normalized dock tree. A failed close
or detach restores the previous durable projection; a successful operation
therefore cannot be resurrected by a later abnormal manager exit.

## Reconnect policy

Reconnect must be bounded and cancellable:

- disabled by default;
- maximum attempts in the range 1–20;
- initial delay in the range 250 ms–60 s;
- exponential backoff capped at 5 minutes;
- optional jitter supplied by an injectable strategy;
- attempt counter reset only after the replacement reaches `Running`;
- immediate cancellation on close, detach, application shutdown, or a manual
  stop command.

Only one replacement process may be alive for an operation generation. A failed
process is disposed before the next attempt. Diagnostics report attempt number
and stage but never command-line secrets.

## Error model

Failures are structured rather than stored only as display strings:

- stage (`Validation`, `Launch`, `Discovery`, `Hosting`, `Runtime`, `Cleanup`);
- stable error code;
- safe user message;
- optional exception for local diagnostics;
- process ID/HWND when non-sensitive and valid;
- timestamp and retry attempt.

The UI maps codes to actionable messages: choose an executable, edit the
profile, retry, detach, or view diagnostics. Errors in one session must never
close or block unrelated sessions.

## Adapter boundary

The pure lifecycle coordinator depends on one narrow, staged native adapter:

- start the owned process;
- discover its top-level window;
- host the discovered or externally supplied window;
- detach the hosted window;
- clean up one failed attempt; and
- clean up the complete session.

Delay and clock functions are injectable, while reconnect and exit policy are
immutable inputs to the lifecycle machine.

Tests provide deterministic fakes for every adapter. Native Windows adapters
contain P/Invoke, HWND validation, style/parent restoration, and process-handle
details. The view model observes immutable lifecycle snapshots and issues
commands; it does not perform P/Invoke.

The pure transition and policy layer is implemented in
`NmTputty.Core.Lifecycle.TerminalLifecycleMachine`. It has no WPF, process, or
Win32 dependency. Deterministic scenarios for ownership, happy-path hosting,
bounded reconnect, cancellation, policy validation/degradation, invalid
transitions, and idempotent disposal are registered with the Core test runner.
Native adapter callbacks use `TryApplyForGeneration`; an event from an obsolete
launch or attach attempt is rejected atomically without changing current state.
`TerminalLifecycleCoordinator` sequences the async adapter stages,
serializes operations, cancels before disposal, applies bounded cleanup
timeouts, drives reconnect delays, and isolates observer failures. Deterministic
fake-adapter scenarios exercise launch/host, attach/detach, discovery failure,
reconnect, manual retry, and cancellation without creating a process or HWND.
`PuttyHost` implements those stages directly, and the WPF session view model
observes the coordinator snapshot as its only lifecycle source. Profile opt-in
is combined with persisted limits of 1–20 attempts and a 250 ms–60 s initial
delay, with exponential backoff capped at five minutes. Close, detach, manual
reconnect, and application shutdown cancel the active operation. The native
host records a best-effort exit kind from the process exit code; the lifecycle
machine keeps normal close/keep-tab policy independent from unexpected-exit
close/keep-tab/reconnect policy. Application shutdown passes coordinator snapshots directly to
`ApplicationQuitPlanner`, confirms one immutable plan, cancels pending work, and
then performs ownership-specific cleanup. A final ownership check covers a host
whose state changed after the plan snapshot and fails closed if an external HWND
remains attached; shutdown never bypasses a disposed coordinator to mutate the
native host directly.

Fresh compilation, the noninteractive release gate, fault-injected native
adapter checks, and the isolated-desktop cases below remain required before
lifecycle parity can be marked complete.

## Required automated cases

1. Cancel before process creation, during discovery, and during hosting.
2. Process exits before an HWND exists.
3. Discovery times out and the owned process is cleaned up.
4. Hosting fails after styles change and restores the original window state.
5. Two concurrent start commands create only one process.
6. A late callback from an old generation cannot replace a newer host.
7. Normal and unexpected exit policies remain independent.
8. Reconnect succeeds on a later attempt with deterministic backoff.
9. Reconnect exhaustion produces one final failure and no leaked process.
10. Closing during backoff cancels without another launch.
11. Closing the manager's job handle ends an owned child, while releasing the
    detach policy leaves the child running.
11. Attached-session close detaches by default and never terminates the process.
12. Disposal is idempotent from every state.
13. A failing session does not delay a healthy session.
14. Diagnostics redact executable arguments and automation secrets.
15. If an attached window vanishes or its HWND is reused before cleanup, the
    stale reference is released without reparenting or closing the replacement.

## Interactive acceptance

Native-window cases run only on an isolated desktop:

- cancel while a deliberately slow test host is starting;
- kill a running owned process and observe each unexpected-exit policy;
- detach, move/resize the window, and reattach it;
- attach an orphan, close its tab, and prove the process remains;
- restart through bounded reconnect and cancel during backoff;
- verify error banners remain scoped to their tab; and
- close the application with mixed owned, attached, detached, exited, and
  reconnecting sessions.
