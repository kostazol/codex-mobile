# Design

- Generic PC wrapper around Adapter.history/events. New opt-in history query
  `view=grouped`; standard endpoints remain compatible with 0.11.17. Production
  HistoryCodex advertises historyGroups. Mock defaults to legacy for the existing
  compatibility suite; a dedicated native scope enables the actual new capability.
- HistoryPage turns optionally embed an outline TimelinePage. TimelineEvent adds
  group nodes with opaque ID, stable UI key, work/actions kind, underlying count,
  partial flag and supported action categories. Root outlines contain user/final/
  question messages and one outer-work descriptor. Intermediate bodies are absent.
- Root persistent nodes inside the work span carry foldedBy=outer ID. Expanding
  that outer group replaces these shadows with their original ordered positions
  in its body, without duplicating follow-ups/questions. Outer children contain
  commentary and inner action descriptors. Commands appear only on inner expand.
- PC scans completed source event pages locally; bounded single-flight builds,
  two concurrent builders, per-turn/global byte/page/time ceilings and LRU TTL.
  Cache is scoped by native source epoch/thread/turn/summary fingerprint. Stable
  opaque group IDs are bound to that scope; group continuation binds revision,
  thread, turn, group and offset. Cached bodies never contain raw RPC/arguments.
- Root pages remain <=60 nodes/128 KiB; opened groups aggregate up to 512 nodes
  within the same byte budget, rather than preserving tiny source page boundaries.
  History remains <=10 turns/128 KiB.
  PC cache expiry/restart permits a bounded rebuild of a verified turn. Unknown or
  failed indexing returns a persistent-only outline with an honest unknown-count
  descriptor; expand/retry can rebuild. Never silently fetch legacy hidden bodies.
- Native installs embedded outlines into its existing timeline windows. Completed
  grouped turns do not poll legacy event pages. Older-turn summaries can display
  across explicit collapsed spans; upper history pagination fetches metadata pages.
- Selected-chat group windows are volatile and bounded with existing reading data;
  no full group bodies in persisted snapshots. Opening loads exactly that group;
  collapse/reopen reuses it. Restored-open groups load on demand. Lifecycle/source
  generations, cancellation and backoff guard stale/duplicate responses. Loaded
  group events participate in authenticated media/detail/child lookup.
- Native scopes: legacy full signed-upgrade compatibility plus dedicated actual
  grouped-capability HTTP/signed-upgrade checks, request-count JVM/HTTP regression,
  many-page PC aggregation, independent nested expansion, retry, restart/cache
  eviction, source/device revocation and visible anchoring.
- Deploy the BFF wrapper preserving state and ordinary Desktop, then publish a
  matching signed native update; do not restart/navigate Desktop or touch pairing,
  queues, proxies, Firebase or relay. Follow current operational tooling.
