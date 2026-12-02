# Design

Discover actual parent-child source metadata and validate the runtime filter before
using it. A normal agent-created chat is not necessarily a subagent. Do not infer
relationships from titles, directories, current activity text or recent ordering.

The list returns metadata only within 64 KiB. Child transcript requests use the
existing bounded ten-turn / 128 KiB route only after explicit selection. Reading
never resumes, starts, acquires ownership, sends or marks a conversation read.
Unsupported source coverage must be reported honestly rather than an empty list.

Use a compact Subagents action in the current chat menu and a native sheet with
source names/status. Opening a child preserves a bounded parent navigation frame;
the back action returns to the parent draft and reading position. Nested viewing
uses at most four retained parent frames, within eight MiB encoded history total. Persistent state
contains only bounded navigation metadata and scroll anchors, not extra transcripts.
Account/server changes clear the path and all in-memory frames. Child sessions are
view-only in this preview, retaining Desktop's execution ownership.

Retain and revalidate the visible list through ordinary transient failures. Cancel
or ignore replies for a different parent, child or account. Process recreation
restores the selected child and a safe path back using existing encrypted state.
