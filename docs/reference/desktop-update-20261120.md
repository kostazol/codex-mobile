# Desktop update compatibility, 2026-11-20

Verdict: **compatible** for the observed Desktop and installed PC server,
including real authenticated HTTP queue admission and Desktop consumption.
The update required no product correction, PC server replacement or APK release.

## Observed components

| Component | Previous accepted input | Current observation |
| --- | --- | --- |
| Windows Desktop package | `OpenAI.Codex` `26.1111.2228.0` | `26.1111.9664.0` |
| PC server's managed native executable | `codex-cli 0.170.0` | Same version and SHA-256 |
| Native executable bundled with updated Desktop | Separate component | `codex-cli 0.169.1` |
| Installed PC server source | `ed3166e8ccdc1436e2e6324f317f1fdbd4653eee` | Unchanged |
| Installed package | `ad936c93-25ce-43d5-9af2-74d832a2c2a6` | Unchanged |
| Local validated APK | `0.11.50`, code `63` | Unchanged; not installed on the owner's phone by this check |

The managed native executable has SHA-256
`8d06dc231dba649c7d48d3eecab239c452a1ac498c41dd6492a6f301b90a22ce`.
The Desktop-bundled executable has SHA-256
`49b0ad59a400c0812791d5f5518e9cddb2a32e21e918801800655dbab29382a1`.
These executables have different ownership and are not interchangeable version
observations. `ChatGPT.exe` file version `157.0.8103.78` identifies its browser
runtime, not the Windows application package version.

Only installation/process metadata, native executable version/hash and documented
IPC/API operations were inspected. Desktop frontend bundles were not inspected.
The package version comparison is not a claim to know every upstream code change.

## Fresh read and write acceptance

A probe referencing the installed server assemblies obtained two coherent
current-owner snapshots without opening or resuming a chat. Both admitted
stream version `13`, the same owner hash and connection generation `1`, and the
existing selected queue method version `3`. Following-change version `1` and
stream-state snapshots version `13` were observed. No adaptation error occurred.
The queue mapping was then verified by an actual operation rather than inferred
from successful reads.

Live run `3153b741-5380-4adc-b331-5bcdf54b3742` used the installed server through
the existing authenticated HTTPS ingress and the current API payload. The
diagnostic lifecycle persisted the exact new idle chat ID, registered production
Push suppression and verified its TEST name before the first turn. It proved:

- A bounded harmless task started in Desktop and remained active during queue admission.
- Two distinct messages were acknowledged with their exact operation IDs;
  the acknowledged first operation's exact retry did not create another item.
- Two waiting native items retained their UUID correlation, order and text.
  Native preview text had the previously accepted single trailing LF; bounded
  original response bytes and hashes are retained.
- Desktop consumed all three inputs in distinct completed turns, in FIFO order,
  with each input/reply once and no early follow-up injection.
- The final queue was empty and known composer settings were unchanged.
- A matching automatic completion candidate appeared during an 18.148-second
  interval with no diagnostic HTTP calls across final completion.
- Native state confirmed archive of the exact diagnostic chat. The temporary
  client was revoked; permanent pairing and existing quiet registrations survived.

Authenticated history and compact activity reads succeeded separately. The
independent compact native reader still exposes the documented `notLoaded` /
`interrupted` fallback for the coordinating chat while its exact authoritative
Desktop owner and installed activity report it active. That existing boundary
is retained; this report does not claim globally interruption-free history.

A separate authenticated questions read returned HTTP 200 with schema `1`, the
exact chat identity, no questions, `canAnswer: true`, no unavailable reason and
`truncated: true`. The long active turn reaches the existing bounded head/tail
question scan; this is not proof of complete question discovery or question
answer delivery. Two initial private collector attempts incorrectly required
`truncated: false`; their failed receipts remain retained. Source/contract review
identified the established bounded behavior. The final collector validates and
reports the truncation flag explicitly. No accepted regression assertion was
changed. All read-check temporary clients were revoked with pairing readback.

## Runtime preservation and evidence boundary

Final installed readback showed the same host instance/PID, ready backend/PID,
Desktop process identity, enabled startup registration and actual `protected`
supervision by the same supervisor. Readiness returned HTTP 200. Neither Desktop
nor Bridge was restarted, and no startup-policy, cloud or network setting changed.

Private evidence is under `.local/desktop-update-20261119`: installation/native
fingerprints, installed owner stream, the immutable live-run result and bounded
queue responses, separate questions-read attempts and final runtime readback.
The private helper source hash is recorded in its live-run result. It follows
the maintained [diagnostic lifecycle](../diagnostic-chats.md).

This is fresh installed-server/real-Desktop acceptance. It is not an emulator
run, a new APK validation, a live FCM delivery or a physical-phone display check.
The quiet chat intentionally admitted no owner-phone Push. The original phone
notification-delay incident remains unresolved at that device boundary.
Unchanged implementation/negative-control coverage retains its original matching
execution evidence; it is not relabeled as a fresh upstream test.

Follow the ordinary [impact validation](../test-validation.md) for this
documentation-only closeout. It requires no server activation. Re-run the
[compatibility procedure](../desktop-compatibility.md) after another relevant
Desktop/native fingerprint change; this live proof applies to the inputs above.
