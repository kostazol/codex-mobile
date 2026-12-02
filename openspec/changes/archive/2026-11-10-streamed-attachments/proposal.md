# Remove accidental file admission limits

The native client and BFF independently impose a two-MiB file limit. Sent history
also consumes a lifetime 32-file/32-MiB device quota. An affected production scope
already has 32 files, despite only about 16 MiB across all scopes. These are Mobile
restrictions, not demonstrated upstream limits. Keep native UI and ordinary
Desktop routing. Stream selected files in retryable authenticated chunks and
retain sent history without treating it as a draft quota.
