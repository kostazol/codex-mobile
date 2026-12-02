# Project chat creation

## Why
The project browser and current chat menu cannot start a separate task in the same project.

## What Changes
- Add an explicit authenticated project creation command and durable creation receipts.
- Add native New chat controls in project folders and the current chat header menu.
- Retain prior drafts and unresolved creation IDs across process recreation.

## Impact
- Affected spec: session-composer.
- Additive API v1 capability and route; no Desktop navigation or restart.
