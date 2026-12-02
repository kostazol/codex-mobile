# Portable C# push relay package

This directory contains the same server as the Windows Bridge, published for
Linux x64 with its .NET runtime. Node, npm, the SDK and a machine-wide .NET install
are not required. Ubuntu 24.04 x64 still needs the normal native .NET prerequisites
(libc, ICU, OpenSSL, zlib and their platform dependencies). Consult the official
[Ubuntu prerequisites](https://learn.microsoft.com/dotnet/core/install/linux-ubuntu-install)
for the target OS; packaging never installs them on a remote machine.

`manifest.json` identifies the source inputs and SHA-256 of every packaged file.
Compare the manifest checksum supplied by the build host and verify all file
hashes before use. Keep release files separate from private state and credentials.
No Firebase credential, phone token, production DB, VM address or SSH key belongs
in this directory. `relay.env.example` is disabled and contains placeholder paths.

Run the native executable from the release's runtime directory:

```sh
cd runtime
chmod 700 CodexMobile.Server
./CodexMobile.Server --push-relay
```

The host reads the `Relay__` environment variables. An unconfigured process
listens on loopback 8791 and returns `503 push_unconfigured`. Enabling requires
an explicit private Firebase credential file, exclusive private state and protected
state exclusions. Use the existing five-table relay SQLite schema. Never initialize
empty state as a replacement for the live binding/receipt database.

The included dedicated systemd units and [operator procedure](OPERATIONS.md) cover
the public relay's supervised lifecycle, separate ACME/TLS ingress and certificate
renewal. They require reviewed absolute release paths and explicit approval.
This package does not install a Linux service, expose a port, configure TLS/proxies,
load credentials, export D1, start a process or switch production. Public ingress
must be approved and verified separately, including real client-IP rate isolation,
authenticated origin access and existing endpoint compatibility. Forwarding headers
are untrusted by default. Do not expose loopback with an unrestricted proxy.

For an approved public ingress, set `Relay__IngressKeyFile` to a separate private
file containing64 lowercase hexadecimal characters (32 random bytes). It is read
without following links, before state opens. C# then requires a loopback proxy,
exactly one `X-Codex-Relay-Key` and one canonical `X-Codex-Relay-IP`. Missing,
duplicate, invalid or unauthenticated forwarding fails before Core rate admission.
The incoming key is compared in constant time; it is never a phone/FCM credential.
Do not add a generic trusted-forwarding middleware or accept direct CF/XFF headers.

`nginx.conf.example` describes a separate TLS listener8443 and HTTP80 ACME-only
listener. It does not bind443, replace another proxy, start automatically or install
anything. Validate the resolved configuration/certificates with the actual target's
`nginx -t`. Preserve Core's exact admission order through streaming request proxying.
Let’s Encrypt supports IP certificates using its shortlived profile; Certbot5.4+
supports IP webroot validation. See the official
[IP certificate procedure](https://letsencrypt.org/2026/03/11/shorter-certs-certbot/).
Certificate issuance, reliable automatic renewal and a reload hook require their
own approved operational setup; this template does not prove them.

The existing Workers.dev address can remain the transport ingress using
`services/push-relay/edge.ts`. Configure its fixed verified HTTPS endpoint through
`RELAY_ORIGIN`. Store the matching32-byte ingress credential in Cloudflare's
secret store under `RELAY_GATEWAY_KEY`. The module is an import-free transport;
storage, signature verification, proof checks, rate limits and FCM delivery remain
in the C# host.
It replaces caller forwarding authority with the provider peer and secret,
forwards opaque bytes once, refuses redirects and bounds safe API replies.
All business behavior runs in the C# host. The old Worker remains live until an
explicitly approved state-preserving cutover; do not gradually split traffic
between independent databases or leave its old scheduled writer active afterward.

Before cutover, establish the target's identity/access, inspect its current workload,
stage the package beside that workload, arrange private persistent state and TLS,
drain/freeze the old relay's writes, transfer and verify bindings/challenges/limits/
requests/events, then activate one writer and validate delivery/replay behavior.
Preserve the old deployment for rollback using current state, without replaying
uncertain deliveries or restoring an obsolete database snapshot.

Package inspection is not a Linux runtime test, live FCM test, native-phone
acceptance or authorization to deploy. See the repository's C# migration inventory
and push relay reference for the remaining gates.
