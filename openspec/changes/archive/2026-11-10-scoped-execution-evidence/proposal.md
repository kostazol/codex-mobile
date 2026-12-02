# Preserve executed checks across delivery and collector changes

The 0.11.39 audit found repeated functional work after delivery/report fixes and
security freshness changes. Split execution inputs, immutable raw execution,
derived collection and final security. Keep default impact selection, explicit
broad rechecks and every accepted assertion. Track the full owner request through
APK and server readbacks. This tooling change does not publish or alter production.
