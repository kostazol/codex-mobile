# Per-user Windows tray host

Use a small native Windows notification-area app to supervise the same portable
BFF inside the signed-in user's session. Keep source recovery, authentication,
queues and journals in the shared backend. Keep Windows application activation,
notification-area UI and optional current-user login registration at the host
boundary. Linux can reuse the backend and portable supervisor tests later.

The user explicitly requires parallel acceptance. The first candidate uses port
8789 and private preview state. Existing port 8787, permanent phone binding,
reverse proxy, startup and the stopped service remain untouched until the user
confirms a concrete final cutover. No goal fork or automatic Desktop restart is
part of this change. Launching a closed Desktop is an explicit tray action.

Hosted CI runs only compilation, synthetic host/backend checks and security.
Native tray interaction and real source access are local acceptance steps.
