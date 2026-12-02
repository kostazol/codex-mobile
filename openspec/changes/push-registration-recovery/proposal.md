# Conditional push registration recovery

## Why
Notification settings always show Retry, including for a healthy registration.
The existing retry can reuse a pending proof without sending a new one. Server
registration loss and a delayed proof are not distinguished from test failures.

## What Changes
- Check the paired server status while settings are resumed.
- Hide retry setup for healthy and ordinarily pending registrations.
- Offer fresh proof after a registration failure, lost registration or expired verification.
- Keep status-read/test errors separate, retain Android permission handling and permanent pairing.
- Clarify Retry setup / Send test labels. No PC BFF, Worker or Firebase changes.

## Delivery
The owner explicitly deferred publication on 2026-11-08. Keep this change local
until the owner authorizes publication again; do not bump/publish an app version.
