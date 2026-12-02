# Emulator memory comparison correction — 2026-11-08

The 0.11.38 candidate completed both controlled modes, then the delivery consumer
rejected their runtime contexts solely for memTotalBytes: 2593214464 versus
2593210368, exactly 4096 bytes. All four method pairs had this difference. Both
emulator logs configured 2560 MB; build, API, CPU, ART, compilation and every
other runtime field matched. The original raw reports and traces are preserved
privately. A repeated complete measure mode was used for this APK delivery under
the original strict comparison; this source-only correction follows publication.

AndroidX records memTotalBytes from MemInfo, which reads /proc/meminfo. This is
usable memory reported by the kernel, distinct from the requested emulator RAM.
See the [AndroidX implementation](https://android.googlesource.com/platform/frameworks/support/+/2393a0815b41648b946e70e452b0a62e240be484%5E%21/)
and [Linux MemTotal definition](https://docs.kernel.org/filesystems/proc.html).
The particular kernel reservation responsible for the observed step was not
identified; equal emulator settings and the one-page report difference are direct
evidence from these runs.

The consumer now tolerates at most one aligned 4096-byte step only for the owned
API 35 emu64x / Android SDK built for x86_64 context. Every other control remains
exact, including additional fields. Larger, unaligned, unknown or invalid memory
differences and physical/other/unidentified devices do not get this tolerance.
Payload/source/APK bindings, raw-file hashes, compiler equivalence, all methods,
iterations, metric budgets and diagnostic-only emulator labeling are unchanged.
No producer report, source identity or raw measurement is rewritten or relabeled.

This changes only delivery comparison and its Node regression checks. The native
measurement driver and the already published application remain unchanged. A new
application version, another functional Android release or production restart is
not needed for this test-tool correction. Validate the focused delivery suite and
replay this comparison over the preserved real contexts as diagnostic evidence.

Verification: the focused performance-delivery Node suite passed 13 tests. The
consumer comparison also accepted all four original preserved context pairs
without changing either report. This is context-only diagnostic replay, not
replacement delivery evidence. The already published 0.11.38 APK had passed the
original strict comparison using a fully repeated, exactly matching mode.
