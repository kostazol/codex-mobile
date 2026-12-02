# Design

Use the web project's mobile chat and composer as read-only visual references.
Implement native Compose primitives with a dark neutral palette, clear user and
assistant roles, accessible touch targets and scrollable secondary-control sheets.
Keep the app's own identity; no remote frontend or Desktop artwork is required.

Theme is a device preference with dark as the initial value. It survives logout
and upgrade while private chat data remains server/account scoped and encrypted.
Preserve pairing and the signing key; increment versionCode for an in-place update.

Composer options come from the actual BFF catalog and capability flags. Per-chat
selections and attachments must not leak across navigation/account generations.
The BFF validates the chosen options again at submission. Commands use operation
IDs and acknowledgements; uncertain delivery must not create an automatic duplicate.
Reading history still never resumes or takes ownership of a session.

Platform dictation is explicitly started by the user, exposes listening/error/cancel
state, and returns text to an editable draft. It never sends automatically. Handle
missing recognition providers and microphone denial. File access uses a system
picker, bounded authenticated upload, visible progress and recoverable failures.

Validate the new flow with synthetic fixtures and the actual emulator. Exercise
real catalog/read integration independently; any live command test is restricted
to a dedicated disposable session, never an existing work conversation. Keep source
evidence and unsupported capabilities explicit in the handoff.
