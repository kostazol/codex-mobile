# Design

Keep the existing bounded, source-ordered timeline and media identity/cache rules.
A presentation projection can collapse preceding work inside a completed turn;
expansion restores the same stable event keys in source order. User boundaries
must never be hidden. Running/unknown turns remain expanded. Because this BFF
does not yet carry the original aggregate IDs/counts/duration, only the contiguous
work before the last assistant message of a completed turn is eligible. Mark
partial counts with +; do not invent an exact upstream count or elapsed time.

User text remains literal, selectable text. Use a right-aligned blue bubble with
an approximately 78% width cap from the original capture; images belong outside
it in a two-column grid. Assistant Markdown retains native selection, links and
code copy. Compact tool rows remain individually expandable; subagents retain
their verified child destinations. Do not generate new commands while observing.

The original grouping uses rbk0.l -> sxk/lxk -> pkm.b; the original can fetch more
preceding content. Our existing bounded page loader remains explicit and separate
until the original aggregate-to-source mapping is proven. See the reference note.
