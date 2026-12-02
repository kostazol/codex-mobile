# Design

Published reasoning summaries supply a short current step; raw reasoning is never
exposed. Current-turn participant events must join explicit direct-parent source
metadata. History discovery remains lazy. Existing activity budgets and polling
govern these additive fields.

The installed Desktop exposes destructive full-state queue replacement but no
audited atomic append. A durable device/account-scoped mobile queue therefore
lives in the BFF's private state and is labelled Mobile queue. It never replaces
Desktop's queue. Existing owner availability, idle phase and an empty native queue
are required before dispatch; the adapter rechecks them immediately before its
owner-directed request. The legacy owner protocol has no atomic idle condition;
concurrent Desktop submissions at that final boundary remain a documented limit.
Each dispatch is durably reserved before sending and is never replayed after an
unknown result or restart. Uncertainty/known failure blocks subsequent entries.
Revocation/account changes discard pending content. Attachments retain their TTL.
The queue is capped by entries, devices, threads and encoded bytes. Revision and
operation IDs protect edits, order and removal from concurrent mobile updates.

Mobile Stop persists a pause for this device/account's remaining chat queue before
requesting interruption; the pause survives a failed interrupt and requires
explicit Resume. It cannot withdraw an already claimed or in-flight owner request.
Desktop Stop is not an audited pause signal for this separate queue. An empty
paused queue stays visible and can resume once an actual entry exists.

Only the current active source/owner turn contributes questions. Incomplete
receipt coverage cannot establish that a historical question is still pending.
Skip dismisses an exact chat/turn/question locally across process recreation;
Close only hides its modal. Dictation targets that answer and uses lifecycle and
identity guards, preserving the main composer and requiring explicit Send.
