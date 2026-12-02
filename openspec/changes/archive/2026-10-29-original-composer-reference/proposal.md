# Original composer and queue reference

## Why
Functional tests validate the current implementation, but do not establish that
its composer and queue match ChatGPT Android Remote. An unopened model menu was
treated as evidence for hiding controls, the APK was never run, and no paired
original/candidate prototype exists. The user requires the original UI and
interaction, with a repeatable upstream update process.

## What Changes
- Pin the original Android package identity and state the limits of static evidence.
- Add an offline signed-package inspection command using the existing toolchain.
- Establish the original-app acquisition, observation, prototype and comparison
  workflow, including model/reasoning controls and all observed queue actions.
- Require state-by-state original evidence before claiming visual/behavior parity.
- Record current gaps rather than treating passing mock tests as original parity.

## Impact
Development instructions, reference metadata, tooling and verification policy.
This change does not redesign runtime screens, migrate queues, launch the original
app, change Desktop selection or claim that current Mobile matches the original.
