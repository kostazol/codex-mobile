# Bridge identity and configurable port

The owner requested an identifiable notification icon, ChatGPT Desktop connection
labels and an editable listening port with8787 as the default. The former host
used SystemIcons.Application and displayed Connected to Codex, reflecting its
internal native runtime. Desktop observation still uses the existing audited
native daemon and Desktop IPC. The product retains the Codex Mobile Bridge name.

## Implementation

The executable embeds an ICO with16,20,24,32,40,48,64,128 and256 pixel images,
derived from the Android launcher's dark rounded square and light chevrons.
The same resource supplies the Form and NotifyIcon. EN/RU ready, waiting, launch
and launch-failure messages identify ChatGPT Desktop.

The native window accepts a port from1024 through65535. Apply port uses the
existing supervisor command gate. The host validates the candidate and current
settings, then preflights loopback and any configured mobile listener before
stopping its owned backend. It starts the replacement against the same state,
awaits authenticated storage readiness with a30-second deadline and atomically
replaces its settings file. Production updates both Port and its explicit
ProtectedPort target. Preview keeps all production port/state exclusions.

Failed startup, unavailable storage or persistence restores the previous selected
port and restarts the previously wanted backend. If the previous listener has
also become unavailable, its actual Error/Conflict state remains visible.
Concurrent configuration edits are refused and retained. Unknown JSON settings
and UTF-8 BOM configurations survive a successful port change. Retired probes
retain their captured settings and cannot cross supervisor generations.

The local pipe and startup shortcut remain scoped to the same state/profile and
settings path. Reload reads the persisted port. CLI status and both Copy address
actions read the supervisor's current address. The window explains that phone,
router and firewall settings referencing the old port require updating.

## Verification

The new Windows branding regression failed on the old connection label before
implementation. All25 portable host journeys then passed. New cases exercise
preview and production persistence, source-unavailable operation, live CLI
address, reload, occupied and invalid ports, failed start, storage failure,
concurrent file edits, serialized changes, stale probes and disposed admission.
The existing hosted-runtime journey now also changes a real isolated production
listener, verifies authenticated storage readiness and unchanged devices.json,
checks the old socket closed and reloads the saved port with its lease released.
The focused three Node tests passed, including all hosted runtime modes.

The self-contained Windows app and CLI compiled with locked dependencies. The
actual isolated window showed the branded title icon, ChatGPT Desktop waiting
label, Port field and default8787. Applying8795 from8796 through the window
updated its address, persisted both port fields and retained the same host.
CLI readback confirmed the address and source-waiting state before owned Quit.
The private code-bound receipt is.local/bridge-ui-port-20261109/ui-result.json.

Final impact admission and state-preserving activation use the frozen source
and sealed package under.local/bridge-ui-port-20261109. The existing production
port remains8787 during this update. Actual Windows sign-out/reboot and physical
phone acceptance are separate from the isolated window and runtime checks.
