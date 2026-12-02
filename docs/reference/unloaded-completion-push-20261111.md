# Completion Push after native unload

The reported Desktop chat had a final turn in its journal. The corresponding
event digest was absent from both local Push
admission receipts and the outbox. A read-only query to the existing Cloudflare
D1 database found no delivery row for either registered binding. A previously
admitted completion for the same phone remained present as a positive control.
The owner received the investigation's question Push.

## Source evidence

The installed package reported source/storage ready and zero background failures.
A read-only probe referenced its exact Infrastructure/Core/Contracts DLLs and
attached to the same selected managed daemon. It found the reported chat within
the first 24 catalog entries and read its complete empty queue successfully.
Its latest turn was completed. Fresh Desktop IPC independently reported resumed,
idle, no pending input and the same completed turn with current authority guards.
The native metadata reported `status.type = notLoaded`. An active control chat
reported `active` and `inProgress`.

NativePushReader reused the general catalog phase projection, which classified
notLoaded as unknown. NativePushSubscriptions therefore invalidated the prior
runtime state instead of emitting its successful completion transition. A prior
native baseline also owns completion and suppresses duplicate Desktop completion
events. This state produces no exception, explaining the zero failure counter.
The snapshots establish the valid completed/unloaded source state. They do not
retain the production observer's historical in-memory callback ordering.

## Correction and checks

NativePushReader now retains an explicit unloaded state. The protocol audit
establishes that notLoaded is process-local, so it cannot assert global idle.
A valid current Desktop observation owns the completion stream for its chat.
Native baselines and process-local state updates cannot erase that observed
transition. The native path continues to observe chats without a Desktop owner.
Same-event observations refresh the pending frame without resetting settling.
If a Desktop callback arrives while native polling checks authority outside its
lock, that poll is discarded instead of overwriting the newer Desktop frame.

For Desktop-owned or unloaded completion, verification checks the native newest
turn, obtains an independent read-only Desktop snapshot and rechecks the native
newest turn. It repeats this compound proof after queue acquisition and at durable
admission. Desktop must be resumed/idle with no requests or active turns, the exact
completed turn and matching current owner identities on the original and fresh
clients. Completed turns can be in the current array or the history entity map.
History map order does not establish recency: the native newest summary must
still identify the same successful turn with idle or explicit unloaded metadata.
Captured owner/account/source guards must remain valid after the last read.
Each fresh read has an eight-second budget, cancellation and owned drain. It
preserves the live subscription's baseline. Startup/gap baselines, settling,
complete empty queue, unknown metadata and new-work/source fences remain required.

Initial parser, fake-RPC reader and full observer regressions reproduced three
failures. Review added mixed-authority callback ordering, idle metadata patches
and independent Desktop owner/latest-turn proof cases. All 109 focused tests then
passed, including the existing oracle-backed PushObserver cases. Controls cover
loaded idle, active/unknown/missing runtime, no turn, startup/read gaps,
deduplication, malformed status, newer completed work, owner/account replacement
and shutdown. History-only cases cover both entity insertion orders, successful
double proof and newer native work. Retained Desktop proof frames stay within the
existing 32-chat observation budget. The multi-client IPC fixture routes replies to their
requesting stream. Both fresh confirmations must succeed. The impact matrix
explicitly selects NativePushReaderTests and DesktopPushVerificationTests.
The concurrent callback case was reproduced as a failing observer regression
before the native poll reference guard was added; it then passed with one
completion, two fresh proofs and no duplicate delivery.

The frozen candidate was then attached read-only to the real managed daemon and
Desktop owner for the reported chat. Both independent verification calls returned
true (80 and 67 ms). Native metadata remained explicitly unloaded, with
Known/Idle both false. The original Desktop source/idle guards remained valid and
its callback count stayed one. Copied/loaded assembly hashes and source identity
were sealed before and after. No Push was sent and no production observer was
replaced during this proof; physical-phone receipt remains untested for this fix.

Private evidence is under `.local/push-missing-20261111`, including source times,
exact event/delivery checks, live source shapes, installed assembly hashes and
separate before/after regression captures. IDs, phone material and transcripts
remain outside repository fixtures. Candidate validation and any separately
authorized production activation require their own current receipts.
