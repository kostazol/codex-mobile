# Identify the chat in native notifications

Users cannot prioritize accumulated generic completion/input notices. Include
the observed chat title and event observation time inside the existing encrypted
payload. Show the title, reason and event time in the Android notification while
retaining separate events and the exact paired-session navigation target.

This is an additive v1 event change. Keep the relay, signing identity, enrollment,
permanent pairing, event deduplication and expiry bounds. No transcript text or
cloud-readable title is introduced. Old outbox messages remain readable.
