# Design

Reserve `/v1/` with an nginx prefix location inside the existing HTTPS server.
Use `proxy_pass` without a URI suffix so API paths and cursors reach the BFF intact.
The Docker Desktop example targets `host.docker.internal:8787`; other deployments
must choose a reachable private upstream without exposing the BFF to the internet.

The location inherits the virtual host's TLS and network restrictions. It forwards
Bearer credentials but strips unrelated web cookies and the PC admin header.
Only `/v1/` goes to the BFF; `/internal/`, `/healthz`, web authentication, IPC and
assets retain their previous routing. The web passkey session remains separate
from mobile pairing. Failed BFF requests cannot fall back to the web application.

Validate the candidate configuration before installation. Back up the exact
existing virtual-host file, compare its digest immediately before replacement,
run `nginx -t`, then reload gracefully. Restore the backup on validation failure.
Check baseline and candidate responses, including authenticated pairing/session,
query-bearing pagination and revocation without printing credentials or chat data.
Removing the single location and reloading restores the previous routing.
