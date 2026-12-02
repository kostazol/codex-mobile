# Protect journal admission during saturated archival

R05's archive selection can choose the new, uncommitted row when every old hot
row is protected by active work or an unsaved settlement. A failed hot write can
then expose a never-dispatched command as cold unknown. A successful fork
admission can also remove the row that its dispatch/checkpoint work requires.
Five real-file regressions reproduce these failures on the original code.

Archive only previously committed rows other than the entry currently being
committed. Retain the existing soft hot target plus protected work; do not impose
a new request/history quota. Preserve exact retry, unknown-outcome, checkpoint,
source/payload binding, durable acknowledgement and cold receipt semantics.
No mobile contract, model command, production state or APK behavior is changed.
