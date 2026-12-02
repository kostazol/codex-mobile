# Local account synchronization after Desktop sign-in changes

## Incident and source evidence

After changing the Desktop account, the phone still read local sessions/messages,
but transcription, quota and sending failed. A fresh local proxy connection to
native 0.166.0 returned its former credential. Its quota request failed with HTTP
401 and `token_revoked`. The current managed auth file selected another account.
`account/read` with refreshToken=true did not adopt that changed account.

The exact upstream tag `rust-v0.166.0` resolves to
`593389380740f7b4762771573c447ccfdc59742f`. In login/src/auth/manager.rs,
AuthManager retains a cached snapshot and its managed refresh uses
reload_if_account_id_matches. Cross-account changes are deliberately not admitted
by that refresh path. The app-server account processor exposes the separate
external-token login and refresh contract. The
[App Server authentication reference](https://learn.chatgpt.com/docs/app-server)
documents these operations. Source and schema copies remain private under
.local/account-switch; none are shipped in the APK.

## Fix and boundaries

Only the local proxy follows this PC's managed sign-in. A separate native stdio
reader loads and refreshes the current managed credential; it never loads, resumes,
or commands a thread. A bounded 256 KiB credential-file fingerprint detects both
account changes and same-account credential replacement. No credential is parsed
from the file into a mobile response or persisted in BFF journals. Auth data comes
from the native reader, must match native workspace routing and JWT account/expiry,
and is handed directly to the existing native daemon using account/login/start
with chatgptAuthTokens. This preserves daemon execution ownership and loaded
threads instead of restarting a daemon or Desktop. Unchanged input does not repeat
the handoff. Concurrent synchronization shares one pending task per connection.
The validated token's expiry also bounds the fast path: it refreshes through the
managed reader one minute before expiry even if the auth file is unchanged.
An exact native refresh broadcast shares one result across local proxy clients,
avoiding independent refresh-token rotation for each receiver. That short-lived
PC-only result is removed after ten seconds. These expiry/broadcast cases failed
their new checks before the follow-up correction.

Native unauthorized refresh requests use that same managed source. A refresh for
the former account cannot receive a newly selected account's token. This is a
narrow native-to-native bridge, not a generic HTTP RPC or token-export endpoint.
The configured remote shared-server transport retains its own account authority.
API-key and other account modes still require a separately audited stable identity.
The live incident used the managed file store; keyring-only account-switch
detection has not been established by this evidence.

Source identity now includes workspaceRouting.chatgptAccountId. The former native
account schema supplies email but no account.id, so two workspaces under the same
email previously produced the same epoch. Existing host pairing identity remains
stable; source caches invalidate, local saved rows pause, and uncertain command
receipts are never replayed automatically.

## Verification and limitations

The two initial regression checks failed before implementation: missing native
auth synchronization and equal epochs for different workspaces under one email.
Permanent checks now exercise stale native auth, same-account re-login, concurrent
handoff, racing/invalid credentials, remote authority isolation, native refresh
account boundaries and actual bounded file-change detection with a native-reader
test double. Existing pairing, dictation, quota and command checks remain intact.

Live native verification adopted the current managed account and returned quota.
Authenticated BFF HTTP returned quota and transcribed the known synthetic WAV
exactly. One gpt-6-luna/low message completed in the already-existing isolated
synthetic branch; repeating the HTTP operation created no second turn. The branch
was archived after completion, with no new fork or work-chat message. A separate
loaded-thread before/after measurement passed for account observation.

The old Desktop synthetic test thread no longer advertises a Desktop IPC owner
and its foreign writer rejects direct resume. That failed probe was retained;
it is not evidence of a successful send and no writer was seized. The user clarified
that their affected chat is the current development chat. A read through the
actually running BFF confirmed its real owner path, canSend/canStop=true and quota
available, without sending a test message into that work chat. The temporary
diagnostic device was revoked immediately and permanent phone pairing remained.

The final installed BFF separately returned the current chat's quota and allowed
send/stop controls, and its actual transcription matched the known phrase. State
and Desktop/daemon preservation checks passed after replacing only the BFF process.
Emulator/backend receipts and deployment state checks are recorded in handoff.md.
379 Node checks, JVM/lint and current-source targeted status/dictation/project-send
native profiles passed. The broader UI run failed the unchanged external file
reader's second-open check; an unchanged isolated run passed, but the initial cause
is unknown. That failure is retained and the aggregate APK gate is not declared
green. There is no new APK publication in this PC-only fix.
The current APK's protocol and UI are unchanged; no replacement APK is required.
