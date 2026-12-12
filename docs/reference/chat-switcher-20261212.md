# Android chat switcher, 2026-12-12

## Evidence and scope

The owner supplied two dark-theme phone captures of the Codex list with All
and one PC selected. The Android reference was the latest version listed on
[APKPure](https://apkpure.net/ru/chatgpt/com.openai.chatgpt/download) during
this check, ChatGPT 1.2026.335 (2633521), package `com.openai.chatgpt`.
The XAPK SHA-256 was
`eaef41ab1dda17ab974bdcb1cdbac53029a8377b4eb2fccad28a9b56eac3509d`.
The package check verified the signatures of all 20 APKs against the known
signer, also listed by [OpenAI](https://chatgpt.com/.well-known/assetlinks.json).
No account or original app runtime was used. Store rollout, feature flags
and the exact build in the phone captures remain unknown.

Static anchors in `classes4.dex` informed an independent Compose implementation.

- `etn1.f` and `t1q.invoke` classify by local calendar day. They use Today,
  Yesterday, the preceding 7 and 30 day cutoffs, then localized months with
  the year when needed. Android treats a missing date sentinel as Older.
  The Bridge supplies epoch milliseconds in the existing chat summary.
- `itn1.e` renders a section label and chevron. `rtn1.b/f/g` supply
  single-line titles, 16 dp side insets and an 8 dp vertical inset.
  `rtn1.c/e` pair a 16 dp icon with an ellipsized label.
- `plp.d/e` and `blp.invoke` supply the host strip. Its regular version
  uses 44 dp pills with 16 dp side padding, 8 dp gaps and 6 dp status dots.
- `hhq.e` draws an unread marker independently of status in `hhq.c`.
  The Android client only receives phase and queue state. Its small exclamation
  mark indicates a waiting chat. Running and queued chats retain distinct
  indicators and the row announces its status.

The switcher only lists actual saved PCs. All stays reachable while scrolling
through the machines. Browse a PC remains the entry to projects and older
pages. The title returns to the mounted conversation, as does Back.
The switcher adds no network calls beyond its existing observation lifecycle.

## Verification

The synthetic Russian scenario uses a font scale of 1.15, two PCs and a long
title and project. The previous UI retained the PC label after filtering and
wrapped the title. The new test checks the text layout, scope, collapsible
sections and search. A separate light-theme scenario checks calendar months,
status accessibility and single-source search. The existing five-PC scenario
covers duplicate chat IDs, an unavailable PC, paging and per-PC drafts.
The UI tests use synthetic catalogs. Phone and live-account acceptance are
separate from this evidence.

## Follow-up checks

The comparison also covers the conversation, header menu, copy submenu and a
different conversation opened from the title. The synthetic PC supplies a
grouped outline for every turn, as required by the Android history reader.

An ordinary Markdown link to a workspace HTML file did not supply the
source-backed visualization descriptor. The current public C# reader returns
`application/octet-stream` for that file. Android previously offered only
the external application for this response. The extra interactive action
keeps ordinary previews inert until tapped. It opens the local isolated
viewer for this attachment and byte array. System Back restores the file.
The dedicated visualization action remains unchanged.

The original pairing scenario correctly failed when it looked for the old
literal Recent heading. It still checks that label on a baseline install.
The current path checks the first recent section label against the frozen
fixture timestamp in the emulator's calendar, and its first visible chat.
