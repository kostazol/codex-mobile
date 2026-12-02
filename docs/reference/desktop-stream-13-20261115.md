# Desktop stream version 13 and repeated read timeouts — 2026-11-15

The owner reported bottom Retry in most chats despite new messages. Their
details dialog shows Android's transport-timeout text, and they identified one
affected native thread. The separate
[Android failure-attribution correction](independent-primary-read-errors-20261115.md)
does not resolve this server delay by itself.

## Actual failure boundary

With the owner's explicit approval, one temporary diagnostic phone measured the
installed server's existing loopback and public HTTP endpoints. Bodies were
discarded; only timings, status and size were retained privately. Existing
permanent pairing was preserved and the temporary device was revoked.

| Read | Loopback | Existing public address |
| --- | ---: | ---: |
| Session | 11 ms | 435 ms |
| Chat catalog | 12 ms | 70 ms |
| History | 41 ms | 57 ms |
| Activity | 12,945 ms | 12,964 ms |
| Questions | Timed out at 30,004 ms | Timed out at 30,016 ms |
| Queue | 26,742 ms | 26,709 ms |
| Composer | 12,938 ms | 13,954 ms |

The phone allows twelve seconds of read inactivity and fifteen seconds for an
ordinary whole call. These server delays exceed its budget before mobile
network overhead. Direct native account/project/thread/turn/item/goal/queue
reads were 1–6 ms, so generic native history slowness did not explain the result.
Private evidence is `.local/read-recovery/installed-probe.json`.

A separate read-only Desktop observer received valid
`thread-stream-state-changed` version **13** snapshots: resumed state and idle
runtime were present. The server accepted only version 11 in both unsolicited
interest admission and followed-state processing. It discarded version 13,
leaving phase unknown. Each owner-settings read waited 2.5 seconds for a summary;
the five attempts plus short pauses reproduce the measured thirteen seconds.
Questions and queue perform additional guarded owner/pending reads and wait even
longer. The observation printed only method/version/change kind and status
metadata; no frontend bundle or message content was inspected.

## Correction and verification boundary

The observer now admits exactly versions **11 or 13**. Its selective projection,
wire/retained-byte limits, owner identity, connection generation, admitted follow
sequence, patch base revision, pending-input freshness and command guards are
unchanged. Unknown versions remain rejected. No timeout is increased, no warning
is hidden and no command is replayed or ownership acquired.

The original focused C# run executed 24 cases: the three new version 13 cases
failed and the other 21 passed, including unsupported-version controls. The raw
log and TRX remain in `.local/read-recovery/stream-red`. Added framed regressions
cover background admission, idle/running/completed snapshot/patch transitions,
current pending input, owner replacement, and rejection of versions 12 and 14.
The original version 11 checks and stable names remain intact. The focused
post-correction subscription/status/frame/owner/composer/queue/Push run passed
all 85 executed cases, with none skipped.

With the corrected source assemblies, a new read-only observer against the
same actual Desktop accepted its version 13 idle snapshot: the first owner read
completed in 108 ms and the next in 1 ms, with current owner guards and known
idle phase. The original observer took 2,578/2,508 ms and remained unknown for
the same snapshot shape. This verifies live adapter compatibility, not installed
HTTP replacement. Private metadata-only evidence is
`.local/read-recovery/native-desktop-fixed-observation.jsonl`.

Live evidence establishes version 13 snapshots and the measured installed HTTP
delay. Patch and pending-form compatibility are separately verified with
synthetic framed fixtures; do not relabel them as live form/command evidence.
Final validation, isolated candidate checks, safe activation and installed HTTP
readback have their own immutable/private receipts.

The existing APK/mobile API and permanent credentials are compatible with this
server correction. Apply the admitted PC update under standing authorization
at a verified execution boundary, preserving Desktop, state, pairing, startup,
network configuration and the previous rollback package. Independent execution
does not require global idle when the shutdown path and post-switch continuity
are verified. No APK/source or cloud publication is needed for this correction.

## Installed correction

Source `34eea482c59fd8a33c69361eb36c2f365c9206b8` passed current impact admission:
634 C# cases, selected Node checks, matching JVM/lint/build evidence, all four
selected native profiles against the C# acceptance host, and fresh security.
The isolated package passed preview checks before production activation.

The owner clarified that active Desktop work should not block restarting the
mobile interaction server. Shutdown review and the exact native version's
lifecycle evidence established that independent executors survive closing the
Bridge subscriber. The final activation preserved their process identities and
the captured active native turn. The Desktop turn had finished before the final
capture, so this execution does not prove a live Desktop turn crossing restart.
An initial attempt rolled back because its private process guard mistakenly
included a Bridge-owned helper; that guard was corrected before a fresh plan.

Package `ee896e22-c6c4-42f7-ae55-2770ec33f8eb` was installed on the existing
port 8787 on 2026-11-15. The actual authenticated public reads were:

| Read | Installed correction |
| --- | ---: |
| Session | 244 ms |
| Chat catalog | 39 ms |
| History | 58 ms |
| Activity | 18 ms |
| Questions | 20 ms |
| Queue | 37 ms |
| Composer | 32 ms |

Activity/questions/queue conditional reads returned 304 in 18/19/38 ms.
The health endpoint returned 200, unauthenticated session access 401, and internal
readiness/Push diagnostics 404 through the public boundary. Permanent pairing,
private state and startup were preserved; the temporary client was revoked.
Activation, installed-readback, execution-continuity and server-delivery receipts
remain private under `.local/read-recovery/server-update`. Server readiness was
recorded against the frozen source. The current phone APK is compatible; no APK
was published or installed, and physical-phone recovery was not observed.
