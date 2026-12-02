# Desktop conversation hierarchy — 2026-10-31

The user's four Desktop captures select the history hierarchy as the new target,
superseding the original Android layout for this scope. Composer, connected queue,
push and pairing keep their existing references. No upstream UI code is shipped.

Read-only installed package check: Windows Desktop 26.1027.3384.0. Three files
were extracted privately from its original app.asar, without starting, restarting
or navigating Desktop:

| Asset | SHA-256 |
| --- | --- |
| inline-followup-markdown-4c23df21794a.js | f3bb69b4716c906cb8d5a3e02d4c5fb9c20188b9fa04575eb00315567e27bcce |
| collapsed-turn-disclosure-60796455ae54.js | d28586e6d11c5d42fa7ec8d2bce9b8e634c405622ce96e56b7cc4886556f88c0 |
| subagent-activity-chip-group-6fb64417b5f0.js | f5210b6e18772d165d509a9f1559cf0ee91012706f628e4f70ae48e2c1bbc4bf |

The formatted private activity asset from the earlier audit has unchanged names.
`nM` partitions collapsible/persistent units around the final assistant message;
`rM` keeps pending user input and selected user boundaries persistent. `uM` prevents
ordinary automatic turn collapse without a final answer or after cancellation.
`mM` counts a group's underlying items, rather than counting its header as one.
`gM` renders the disclosure before its children. The disclosure asset exports the
previous-messages label, duration alternative and directional chevron.

In the original grouping helper, `M` flushes consecutive groupable activity into a
group whose key derives from its first source item (`N`). Standalone items break
the run. `Ge` unwraps ordinary singleton summaries; `Ke` selects active versus
summary presentation. `Oe` orders action summaries (integrations, edits,
exploration, commands, web searches). `Cb`/`Db` localize leading/following phrases.
`Lj` renders a group separately from `qj` standalone items. Command blocks have
bounded scrolling and independent command/output copying.

The mobile contract already supplies immutable event IDs, source turn time in
milliseconds, stable adapter titles and separate authenticated command details.
This change uses those fields without changing wire/cache projections. Known
Terminal, File changes and Web search titles originate in the adapter, not parsed
command text. Other tool types remain standalone: the mobile projection does not
publish Desktop's parsed command taxonomy, complete integration metadata, diff
statistics/undo authority or all upstream interactive widgets. Do not fabricate
these from strings. Image thumbnails, questions and child links retain their own
existing components. Failed/running/unknown tools are never hidden in a new tool
group, and unknown/interrupted/no-final turns are not automatically folded.

The existing bounded contiguous window and top-only paging remain. Counts cover
loaded source items and retain the partial marker; they are not claimed to equal
Desktop's whole-turn count before earlier pages load. Expansion inserts rows below
each header and anchors that header in the reverse list. This is native behavioral
implementation against source/supplied captures, not a pixel-equivalence verdict.
Unlike Desktop's complete input list, Mobile prepends bounded completed-turn pages.
Its finished group keys therefore use the last source item, while live group keys
use the first item to survive append. This keeps an open finished group and source
rows stable when an earlier page extends the same run.
The outer fold covers intermediate work throughout a completed turn, including
work before a later accepted user follow-up. All user messages and question cards
remain source-ordered persistent boundaries. Expanding restores the complete
loaded chronology rather than moving user follow-ups or grouping across them.

Verification: the original missing-group regression failed before the change;
the later multi-input regression also failed before its correction. Final checks
pass 303 backend/tooling tests, 204 JVM tests, 24 strict OpenSpec items and lint
(zero errors; fourteen existing warnings). The full native signed upgrade from
0.11.16 passes the real reverse-list and authenticated synthetic BFF scenario,
including exact command/output copying, independent expansion, navigation and
activity recreation. Existing history, question, image, attachment, paging,
queue/composer, pairing and recovery checks pass as well. Actual final multi-input
collapsed/expanded captures were inspected. Candidate APK SHA-256:
`91ff1699a6c238c85842ff3fb07c8291836b94f7b68e57715f2da58c5547d228`.
Private receipts are under `.local/desktop-history/`; none enters Git/releases.
