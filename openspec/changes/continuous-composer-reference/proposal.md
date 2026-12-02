# Continuous original-composer maintenance

## Why
The reconstructed model chip was always shown on a separate row. Opening it hid
the keyboard, and recording was added above the editor. Candidate-only tests
passed these invented arrangements. Original Android 1.2026.293 screenshots now
show a compact single row, an expanded shared action row, an effort menu over the
keyboard, and a recording strip replacing the editor.

## What Changes
- Make original parity a recurring update/release obligation with versioned,
  independent original evidence, explicit unknowns and a fail-closed evidence gate.
- Correct compact/expanded model placement and keyboard/menu transitions.
- Reconstruct recorded-input presentation without losing draft, queue-edit or
  question targets. Distinguish original Stop (insert text) from the explicit
  Send arrow; never infer send intent from starting/stopping capture or retrying.
- Record the four supplied original states and keep queue integration limitations
  separate from visual acceptance.

## Impact
Native composer, its production-component prototype/tests, reference tooling and
maintenance instructions. No Desktop navigation, source modifications, account
binding, credential resets or changes to the sibling web application.
