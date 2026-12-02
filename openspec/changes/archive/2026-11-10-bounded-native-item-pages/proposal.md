# Bound native media-heavy item pages

## Why
Several inline image-generation results make a native item page exceed 16 MiB,
disconnecting the shared observer. Retry repeats the same failing read.

## What Changes
- Admit only correlated item-read envelopes up to 64 MiB on the shared proxy.
- Reduce oversized pages at the original cursor and source generation.
- Preserve whole events, native continuation and existing projected budgets.

## Impact
C# RPC/proxy/source observation and read consumers. No APK or external relay change.
