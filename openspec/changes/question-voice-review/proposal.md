# Keep voice answers in question review

The user reports a question disappearing when stopping an answer recording.
Preserve the existing insert-only contract and make its touch/admission boundary
robust. Recording uses the answer field's visual slot so its removal cannot put
Send/Skip under Stop. Refused stale Skip callbacks cannot cancel capture or close
the form. No server API, source authority, automatic reply or host switch changes.
