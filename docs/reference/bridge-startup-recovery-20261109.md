# Bridge startup and recovery, 2026-11-09

The later same-day sign-in incident supersedes the scheduled-task installation
below. The exact task-based package remains a rollback artifact. Current startup
uses a per-user Startup shortcut and native supervisor after reproducing an older
Windows session interfering with task activation. See
[the follow-up evidence](bridge-logon-source-recovery-20261109.md).

The owner reported a stopped production Bridge and requested a durable Windows
autostart repair. The active production runtime and permanent device state are
selected by `.local/csharp-production-launch.json` and `.local/bff`.

## Cause and evidence

The former updater used Node `spawn` with `detached` and ignored standard handles.
CLI bootstrap used `Process.Start` with `UseShellExecute`. Both retained the
launcher's Windows kill-on-close job. A real isolated job test reproduced the
failure in both paths. Closing the job killed Bridge even after its control
channel reported success. The historical production exit had no retained host
failure record, so the exact trigger of that particular termination is unrecorded.
Windows documents inherited child-job membership and kill-on-close behavior.
[Windows job objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)

The existing HKCU Run command measured 390 characters. Windows documents a
260-character command-line limit for this mechanism. Run also provides a logon
trigger without a crash-restart policy.
[Run and RunOnce registration](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys)

## Implementation

`WindowsBridgeLauncher` delegates to the exact enabled startup task, or to the
interactive desktop Shell broker on an STA thread. It launches the fixed sibling
Bridge with explicit validated settings. The handoff adapter uses CLI `bootstrap`
instead of directly spawning a resident process. Bootstrap verifies the returned
host executable against its sibling package before accepting it.

`WindowsBridgeStartup` registers a state-scoped logon task and a short recovery
task using the current user's interactive token and least privilege. The resident
task starts at sign-in, permits on-demand start, ignores concurrent instances,
has unlimited execution time and permits battery operation. Every minute, the
recovery task checks whether the resident task has exited with failure and starts
that exact task again. Recovery probes have a 30-second execution limit. Source waiting
and ordinary successful Quit retain their existing lifecycle. The task name and
owner marker bind the state scope. Modifications require the exact executable,
settings arguments, working directory and user. Preview registration is refused.
The matching old Run command is removed only after both tasks are registered.
[Task registration and interactive logon](https://learn.microsoft.com/en-us/windows/win32/taskschd/taskfolder-registertask),
[repeating task triggers](https://learn.microsoft.com/en-us/windows/win32/taskschd/repetitionpattern)

Crash acceptance also exposed the limit of `RestartOnFailure`. Both exit code 1
and forced termination with code -1 left the resident task stopped. Windows'
protocol defines this policy for failed start conditions and action launch.
The separate repeated recovery probe handles the completed process's nonzero
outcome. Launch failures retain three one-minute scheduler retries.
[RestartOnFailure protocol](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-tsch/2ff4aa5a-7bc4-449f-bbb1-27475645867f)

Host diagnostics now retain bounded start, normal-stop and failure events with
exception type and exit code. WinForms background failures reach the host's
failure boundary. Credentials, configuration contents and native transcripts are
excluded from those records.

## Validation and operation

The CLI regression first failed with inherited job membership and a dead host.
It retains the direct-spawn positive control and exercises brokered launch,
concurrent bootstrap, preview refusal, idempotent task enable, foreign-command
refusal, task policy readback, automatic crash recovery and successful explicit
quit. Runtime acceptance uses an isolated state directory and the actual packaged
Bridge and C# server. Production activation preserves permanent keys, drains the
verified old owner and records an offline snapshot before starting the replacement.

The isolated packaged runtime recovered from a forced host termination in 56
seconds with a replacement Bridge and C# process, preserved synthetic permanent
keys, ready storage and bounded lifecycle records. Its native source was explicitly
disabled. The CLI regression also observes a complete recovery interval after
successful Quit to verify that automatic checking preserves the stopped outcome.

For an approved package upgrade, read the current descriptor and startup status.
Disable a registered old task through its own CLI before draining that exact host.
Register the replacement task using its explicit settings, then bootstrap through
the replacement CLI and verify readiness and public HTTPS. On a failed activation,
restore the previous startup command and runtime against current state. Preserve
the offline snapshot as recovery evidence.

```powershell
$launch = Get-Content .local/csharp-production-launch.json -Raw | ConvertFrom-Json
& $launch.cli --settings $launch.settings startup status
& $launch.cli --settings $launch.settings status
```

The selected task starts in the signed-in user's Windows session. A real reboot
or sign-out is a separate acceptance step because the current Desktop work stays
active during this repair. Production receipts live in the ignored
`.local/bridge-startup-repair-20261109` directory.
