# Unopened recent-chat activity

The reported switcher showed active chats without their work indicator until the
owner opened each chat. Android renders unselected rows from the catalog; current
selected activity can override only the selected row. No Android change is needed.

The C# recent adapter discarded native `thread/list.status` and used only the
Desktop observation. A read-only live probe of ten recent IDs confirmed a native
active/list-active chat with an unknown Desktop phase, as well as a running
Desktop chat whose independent native reader reported unknown/interrupted. The
two sources are complementary; persisted turn status is not current activity.
Private bounded phase-only evidence is in `.local/session-activity`.

The recent adapter now retains native running/waiting/idle status when Desktop
has no known phase. Known Desktop phases and observed queue markers keep their
precedence. Background follow registration starts unknown so a native fallback
cannot become a sticky Desktop running phase. The existing cache, pagination,
source fences, activity coverage and byte budgets remain. No per-chat history,
resume, writer acquisition, extra native read or APK update is introduced.

Before the implementation change, the new precedence regression failed two of
five cases with unknown instead of running. All eleven final activity cases passed,
including the real ASP.NET HTTP catalog transition idle/running/idle and ETag
change without opening the chat and an active-first read with owner discovery
held. All 874 selected C# cases passed. These are synthetic upstream tests, separate
from installed HTTP and physical-phone evidence. Final impact admission and
installed package/readback are recorded by the normal validation and activation
receipts, not inferred from this focused pass.
