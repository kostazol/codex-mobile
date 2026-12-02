# Design

References are pinned in docs/remote-design-reference.md. Use their interaction
patterns while retaining independently implemented Kotlin/Compose and narrow BFF.

The header separates a full navigation drawer from a bounded recent-chat picker.
Projects use explicit Desktop assignments/native IDs, never working-directory
inference. Project lists and filtered chats are server-paginated independently
from the recent list. Projectless and unavailable membership remain distinct.

The same editor expands with focus and preserves its draft. A labeled context
sheet contains attachment and plugin entry points. Selected plugins remain
individually visible/removable. Model and reasoning effort share one sheet.
Default/Plan is absent from the UI; no permission selector is invented. Omission
of mode on a new command leaves the owner mode unchanged. Old pending payloads
remain replay-compatible.

Activity projections include source reasoning.summary, tool names/status and
bounded summaries only. Raw reasoning.content, arbitrary tool arguments and full
outputs are excluded. The selected-chat activity endpoint revalidates bounded
current state; history can carry per-turn activity. The UI distinguishes actual
work, waiting, failure and stale observations, and does not infer reasoning from
elapsed time. Existing source items have stable IDs to avoid duplicate blocks.

All projections obey authentication, identity/generation guards, count/byte limits
and no-read-side-write rules. New cache data is private and identity-scoped.
Upgrade uses the existing signing key and additive encrypted schema defaults.
