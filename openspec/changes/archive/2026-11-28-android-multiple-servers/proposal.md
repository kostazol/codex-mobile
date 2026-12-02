# Save multiple PC servers on Android

## Why

The Android app needs to keep the first PC available when a second PC is paired
and allow additional PCs to be paired the same way.

## What Changes

The phone can pair with and return to multiple PC servers from Settings. Two
servers are the immediate use case, and the list supports adding more. The
selected server owns foreground navigation, commands and notifications. Each
saved connection keeps its own pairing and private chat state.

Upgrade the previous single-server state in place. Use the existing API v1
enrollment and session routes for each server.
