# Selected Desktop chat settings recovery

The owner reported that Android could not send to the current work chat and kept
showing "Current session settings are not fully available. Refresh before queueing."
The previous project-membership correction remains committed as a5d95b4; this is a
separate observer/queue preparation correction.

## Cause

NativeQueues requires the original owner's complete collaboration mode so it can
preserve custom instructions while applying the selected model and effort. The
model-settings RPC alone does not include that mode. It is supplied by the bounded
Desktop stream snapshot.

DesktopSubscriptions.Track previously ignored a new interest when all 32 slots
were occupied. OwnerSettingsAsync could still discover its owner and read the
model, then return without collaborationModeObservation. Repeated phone refreshes
could not create the missing subscription. An initial snapshot arriving after a
settings read and a stream revision gap produced the same incomplete preparation.

A read-only control against the real ordinary Desktop reproduced this for the
reported chat: 32 interests, selected chat absent, collaboration observation absent.
A fresh isolated subscription received the actual 108-byte collaboration object
with explicit null developer instructions. No oversized instruction limit or
invented default was needed. Raw history and instructions were not saved.

## Correction

A successful foreground owner discovery now reserves a slot for the requested
chat, yielding the least recently foreground-read interest and draining its owned
follow. Ordinary background catalog tracking retains its existing 32-interest
bound and does not evict on every list refresh. Captured scopes for an evicted
interest become invalid; a recently selected chat takes precedence over cold ones.

If its accepted summary is missing, foreground settings reads share a serialized,
bounded read-only snapshot recovery. They await an in-flight follow, and if still
needed use the existing fresh-follow sequence rather than waiting forever for
background backoff. A healthy cached summary causes no repeat history download.
Connection, owner, cancellation and final writer checks remain. The upstream
collaboration mode, instructions, service tier and permissions remain authoritative.
An actually missing/invalid collaboration object still fails closed.

This changes neither Android payloads nor native message dispatch. Recovery does
not resume a thread, update its execution settings or replay a queued message.
The source correction therefore requires a PC server update, not new APK bytes.

## Evidence and retained recovery

All four initial regression tests failed before the correction. The focused
Desktop/queue/composer checks then passed, including the retained original adapter
fixtures. The same saturated-cache read against the real Desktop subsequently
returned the selected chat, its real collaboration object and service tier while
remaining at 32 interests. Additional observer checks cover healthy cache reuse,
concurrent cold reads, revision gaps, cancellation and owner replacement.

The private .local/composer-settings-repair-20261109 directory retains controlled
metadata, regression outputs and final validation/activation receipts. Android
journeys cover its retained send/queue behavior against the actual C# API with a
synthetic upstream; they are not physical-phone acceptance or a real work-chat send.

An old composer_settings_unavailable refusal happened before message queue
admission. Android may have retained it as uncertain. Preserve the original saved
operation and its draft: the existing "I checked the conversation" / "Я проверил
чат" review explicitly clears that attempt before a fresh user send. Do not
rewrite old receipts, clear phone storage, re-pair the device or automatically
resend an uncertain request as part of server repair.

The state-preserving handoff retains the existing Desktop membership journal,
permanent phone keys, port and external relay. A verified offline snapshot precedes
activation. Current source-bound admission and actual activation receipts, not
this note alone, establish deployment status.

The explicit impact base is a5d95b447f646e6212024a82bb153de15e70c017, the fully
admitted and activated PC server package 63454b7f. Its admission, activation and
sealed runtime assembly were checked and retained privately before the new run.
The published APK baseline is unchanged. The checked impact matrix still selects
all affected source consumers and the positive composer/queue Android journeys.
