# Approved VM setup and one-writer activation

**Unselected historical proposal.** The owner's explicit 2026-11-06 decision
(ADR 067) keeps the existing Cloudflare Worker/D1/Firebase and applies C# only to
the PC BFF/Windows Bridge. Do not execute this VM setup, change ports/services/IPs
or treat it as a migration prerequisite. It is retained for investigation history.

These instructions prepare the public push relay only. They do not install the
future Linux BFF host. Do not run them against an unapproved target, interrupt an
existing listener, or combine them with a Windows BFF switch. The package does
not execute these instructions automatically.

## Inspect and prepare

Record the actual project, instance, external address, SSH identity, current
listeners, services and firewall before changes. Preserve the existing VPN on443.
The VM address must be reserved or otherwise stable before it becomes the fixed
edge origin; any reservation, cost and ingress rule need the deployment approval.
TCP80 already allowed on a target does not imply TCP8443 is allowed. Restrict any
new8443 rule to this instance; never apply a broader rule to unrelated instances.

Verify the package's manifest checksum from the build host, every file digest,
runtime-components.json and current security acceptance. Stage a new root-owned,
immutable release directory under `/opt/codex-mobile-relay/releases/RELEASE_ID`.
Reject linked/reused paths. Resolve both REPLACE_RELEASE occurrences in the relay
unit to this exact directory; do not execute a writable user's release as a service.

After approval, install Ubuntu's Nginx package and Certbot's official snap5.4 or
newer. Prevent the package's default `nginx.service` from starting during installation;
do not stop, mask or replace a pre-existing service. Re-observe ports80/8443 and
refuse setup if owned. Our unit is `codex-mobile-relay-nginx.service`, with its
own config, PID/runtime directory and listeners, not `/etc/nginx/nginx.conf`.
Create the static unprivileged `codex-mobile-relay` user/group without a login.
Create `/etc/codex-mobile-relay` root-owned0700, the ACME webroot0755 and the final
relay state directory owned by that user0700. A nonempty state directory must
never be cleared, merged or replaced automatically.

Copy the reviewed units under `/etc/systemd/system/` and the reload hook to
`/usr/local/libexec/codex-mobile-relay-reload` (root-owned0755). Copy relay.env,
Firebase credential and separate gateway file into the private config directory
as root-owned0600 regular files. Neither credential is an environment value or
command argument: systemd supplies read-only per-unit copies via LoadCredential.
Keep `Relay__Enabled=false` until the consistent state transfer is complete.
Validate resolved units with `systemd-analyze verify` before daemon-reload.

## Public certificate and renewal

Copy `nginx-acme.conf.example` to `/etc/codex-mobile-relay/nginx.conf` first;
start only the dedicated Nginx unit. Prove that the HTTP80 challenge path is
reachable externally and other HTTP paths return404. Do not manufacture a
self-signed production certificate or disable TLS verification at the edge.

Use the selected stable address for IP below. `certonly` avoids the Nginx plugin
rewriting another application's configuration. Private ACME config/work/log roots
are explicit and separate from any existing Certbot certificate:

```sh
sudo /snap/bin/certbot certonly --staging --non-interactive --agree-tos \
  --register-unsafely-without-email --preferred-profile shortlived \
  --webroot --webroot-path /var/lib/codex-mobile-relay-acme --ip-address IP \
  --cert-name codex-mobile-relay \
  --config-dir /etc/codex-mobile-relay/acme-staging \
  --work-dir /var/lib/codex-mobile-relay-certbot-staging \
  --logs-dir /var/log/codex-mobile-relay-certbot-staging
```

Only after staging succeeds, repeat without `--staging` using the corresponding
roots without `-staging`. No staging certificate may be installed into public
TLS. Install `nginx.conf.example` as the dedicated config and run `nginx -t -c
/etc/codex-mobile-relay/nginx.conf`, then reload only our unit. Verify public
certificate chain, IP SAN, expiry and HTTPS8443 with normal certificate checks.
The bootstrap listener remains80, TLS remains8443, and443 is untouched.

Enable `codex-mobile-relay-renew.timer` after a real
`certbot renew --dry-run --run-deploy-hooks` with the exact production config,
work/log roots and deploy hook from the renewal service. This timer checks twice
daily and catches missed runs after boot. It renews only the separate relay
lineage. The hook ignores all other lineages; our Nginx unit validates config
and certificate before signalling its existing master. Check the timer's next
run and renewal journal; failure must remain visible. Snap's ordinary global
renewal job does not discover this custom configuration directory.

IP certificates last six days. Automatic renewal and a successful reload are
deployment acceptance, not optional later housekeeping. Recheck after reboot and
after certificate renewal. See the official
[IP procedure](https://letsencrypt.org/2026/03/11/shorter-certs-certbot/) and
[Certbot renewal instructions](https://eff-certbot.readthedocs.io/en/stable/using.html#renewing-certificates).

## Activate exactly one business writer

Prepare the transport-only edge configuration for the existing Workers.dev name,
with its exact fixed HTTPS origin and ingress credential in the provider's secret
store. Dry-run is local preparation, not approval to deploy. Preserve the old
Worker version, D1 identity, schedules and its current secret configuration for
recovery; remove business D1/scheduled bindings from the replacement transport.

After explicit cutover approval, close old Worker admission and its schedule,
drain admitted work and install the prepared DB fence. Capture all five tables
with the complete exact fence, then prepare/verify the fresh private SQLite copy.
Retain uncertain outcomes of an FCM operation that could already have started;
never resend them. Compare counts and record hashes again before activation.
Do not activate an unfenced inspection copy or a fresh empty database.

With both business writers stopped, place the verified transferred state in the
reserved state directory, retaining safe ownership/mode and all records. Set
Relay__Enabled=true; the fixed unit's command-line LoadCredential paths override example
credential paths. Start the relay unit, validate signed status through local
ingress, then deploy the edge transport with no remaining old business schedule.
Verify fixed-origin Worker egress, unchanged public origin, active existing
binding, replay behavior and actual phone delivery. Never split traffic between
two independent writable databases. Keep the Windows BFF untouched until its
own separately approved switch.

## Stop, update and recover

Use `systemctl stop codex-mobile-relay.service`; allow its75-second stop budget
for the host's65-second drain. Do not force-kill it, remove a live lease or copy
an open SQLite database. Preserve private state, credentials and the immutable
previous release separately. An update resolves the unit to another verified
release while stopped and reuses the current state; it never restores an old DB.

An approved rollback to the old Worker must first stop edge admission, drain
and stop C#, then transfer its **current** records back to the still-fenced D1
and verify them before old admission/schedules are reopened. Keep all delivery
outcomes, including unknown/uncertain ones. Do not thaw D1 using the pre-switch
snapshot. Until that reverse-transfer rehearsal and final acceptance exist,
production cutover remains pending. Reverting only the Worker code is unsafe.
The repository's `server-relay-rollback-prepare` and `server-relay-rollback-check`
commands prepare and verify private provider-bound batches from the existing C#
offline backup. They perform no cloud writes or activation. Follow
`docs/reference/csharp-relay-rollback-20261106.md` in the source checkout, including
fresh stopped-source hash checks; never treat a local binding test as a remote
REST transaction guarantee.
