# Design

The component boundary is the bottom conversation input area and its queue tray:
draft, attachments/plugins, model and supported reasoning effort, recording,
send/stop/queue/steer controls, queued rows and their menus/edit transitions.
The original application's observed screen is authoritative for appearance and
interaction. A screenshot of Mobile, PWA or OpenChamber is not original Android
evidence. Specific user requirements take precedence over inferred design choices.

Static identity is independent of runtime acceptance. The inspector verifies every
APK's publisher, package and consistent split version, hashes immutable bytes and
reports changes. It cannot establish that a screen was run or that a feature is
available to an account. Changed packages are candidates, never automatic baselines.
Inputs and the trust baseline remain read-only. No new tool dependency is required.

An observed baseline must include app version, device/OS/ABI/density/font scale,
locale/theme/IME, connected host version, account capability labels without secrets,
capture time, exact state/gesture transitions and original versus candidate evidence.
Rollout differences remain unknown unless observed. Static source evidence can
explain a transition but cannot replace its capture. Model values come from the
actual capability catalog. Model/effort are not permission presets or Plan/Default.

Before runtime redesign, create a native prototype using the same composable and
state reducer intended for production with synthetic data. Compare matching original
states, including keyboard and queue menus. Candidate-generated screenshots cannot
promote themselves into an original baseline. Unknown actions remain investigation
items; the current Mobile-only queue cannot be relabeled as shared original behavior.

Release acceptance has separate package, visual, interaction, real integration and
signed-upgrade results. Missing original captures or unresolved core queue behavior
blocks a parity claim even when unit and emulator tests pass. The process is a
repeatable maintenance contract, not an assertion of perpetual automatic equality.
