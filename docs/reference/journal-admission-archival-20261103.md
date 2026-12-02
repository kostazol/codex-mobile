# Protected journal admission — R01/R05 follow-up

Final review of R08 found an interaction not covered by the earlier journal
tests. With 256 protected hot operations and an existing archive, the next save
could select its own new row as the only cold candidate. Archive-first ordering
then exposed a refused, never-dispatched command as unknown on its exact retry.
For forks, successful admission could remove the row before perform() accessed
its dispatch/checkpoint state. Both were reproduced with synthetic callbacks,
real private files and the actual SQLite worker; no native/API work was sent.

The two initial probes record zero new dispatches, a 503 followed by unknown for
the command, and a TypeError for the fork. Five regression tests fail on the
unchanged original code. Exact original source, tests and raw results are saved
privately in .local/review-remediation/r05-active-archival-red/observation.json.

Select cold rows only from prior committed state, excluding the currently
committing key as well as active work and pending settlements. The hot target
remains 256 ordinary rows plus protected work; after completion it compacts
normally. Do not clear real unknown outcomes, retry an owner automatically,
introduce a capacity rejection or change source/payload binding to fix admission.

The new controls cover active command saturation, copied-file reopen, failed
storage-only settlements, successful fork checkpoints and failed fork admission.
They preserve all previous journal assertions. This follow-up changes BFF
internal ordering only. Final candidate native/performance/security receipts
must be regenerated against its new source; the archived f36 measurement pair
continues to prove only its original snapshot.

Current status: all five original-code regressions now pass along with 72
unchanged journal/storage/HTTP/branch controls (77 total). Both independent
original probes also pass: repaired command admission dispatches exactly once;
the new fork retains its destination and succeeds once. Five additive mandatory
checks retain all earlier 518 behavior/check objects (523 current). Full current
verification passes 594 Node cases, 45 strict OpenSpec items and 341 JVM cases
with lint. This is local component acceptance; exact final security, performance,
four native profiles, signed upgrade and production rollout remain separate.
No production server replacement, publication or physical-device installation
has occurred.
