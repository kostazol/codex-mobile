# Owned native process exit

The broad post-handoff aggregate ran712 C# cases and reported one failure in
`RealSyntheticDaemonCommandsEnforcePrivatePipeBoundsDeadlinesAndOwnedCancellation`
for `start-timeout`: its post-command PID lookup observed a live process.
`.local/csharp-handoff-aggregate-before.log` and
`.local/csharp-foundation-failure.log` retain that failure. This does not prove
whether that PID was still the original command or had already been reused.

Inspection found a genuine cleanup gap: the shared owned-process helper called
`Kill` and immediately disposed its handle. Termination is asynchronous. It now
requires OS exit within a fixed five-second bound before releasing the handle,
and reports failure if that join does not finish. It still kills only the
specific owned process, never a process tree or the shared native daemon.
Managed startup and stdio cleanup join private pipe drains in nested `finally`
blocks even when process termination fails. Version admission, command output
budgets and the original test's9s/15s bounds are unchanged.

The synthetic provider now records PID, process incarnation and command before
the original call record. The five existing failure/cancellation cases require
an exact count/order/PID/command match and still refuse a live original process;
an unrelated later process with the same PID is distinguished. Windows uses OS
creation time. Linux uses raw kernel starttime from `/proc/<pid>/stat`, field22,
avoiding cross-process wall-clock conversion. The official
[Process Linux implementation](https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/Process.Linux.cs)
and [boot-time conversion](https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/src/native/libs/System.Native/pal_time.c)
explain why independently computed .NET StartTime values are unsuitable for an
exact Linux incarnation comparison.

The new `OwnedNativeProcessCleanupJoinsExitBeforeReleasingTheProcessHandle` case
retains an independent handle to each actual child. A READY handshake follows
completed fixture file writes, so teardown cannot mask the assertion. Before
termination the exact captured incarnation must be alive; after cleanup the
retained handle must report exit. The targeted pre-fix run with that handshake
passed; it is not a deterministic reproduction of the aggregate failure. The
original broad failure and the source-level missing join remain distinct
evidence. The mandatory aggregate now requires this named case and at least713
passed, unskipped C# results.

Independent review checked caller cleanup and identified a draft test's
non-portable Linux wall-clock comparison. That comparison was replaced by raw
kernel identity before final acceptance. Current full aggregate acceptance is
recorded separately; none of these synthetic commands starts or stops the user's
Codex or production BFF.
