# Lazy history groups on the PC adapter

Closed groups currently require event pages to reach Android before it can fold
them. The user explicitly moves aggregation to a PC adapter wrapper: return
counts and persistent messages first; read group contents only when opened.

Add capability-gated grouped history, scoped opaque group references, bounded PC
index/cache and lazy native expansion at both hierarchy levels. Keep legacy API
behavior, active live work, read-only authority, source order and update identity.
This supersedes the prior requirement to fully load each closed source interval
before showing older turn summaries. Ordinary older-turn paging stays at the top;
an explicitly expanded group owns its own top continuation/loading/retry boundary.
