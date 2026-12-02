# Historical router ingress with an intermediary proxy

This reference describes an earlier Windows Bridge deployment behind a router
and an intermediary Nginx proxy. For a direct router-to-Bridge deployment, see
the [direct ingress operation record](direct-mobile-ingress-20261107.md).

## Request path

```text
Android app -> router HTTPS termination
            -> Windows TCP forwarder restricted to the router
            -> loopback-only Nginx listener
            -> Windows Bridge
```

A router that rewrites the upstream `Host` header requires a dedicated proxy
listener instead of a hostname-based virtual server on a shared listener.
Restrict the Windows firewall and TCP forwarder to the intended interface and
the router's address. Keep the Nginx listener on loopback and forward only
`/v1/` and `/healthz`. Strip `X-PC-Admin` from ingress, disable request logging
and caching, and preserve the Bridge's authentication and request-size limits.
The Android client uses the router's HTTPS origin with normal certificate
validation.

## Verification

Use the deployment's own HTTPS origin to check `/healthz` and confirm that
`/v1/session` denies an unauthenticated request. Verify the public connection
from outside the LAN, then check pairing, session identity, catalog, history
and revocation using a temporary device. Shared proxy applications should
continue to answer on their existing listeners.

When switching a mobile device to another origin, save any unsent drafts
before signing out. Sign-out clears local drafts and snapshots. Issue a
short-lived enrollment secret with `node scripts/mobile.mjs pair` and pair
against the new origin. Enable Push again for the new pairing as needed.

## Scoped rollback

Inventory the Windows mapping, firewall rule and proxy publication before
making changes. Remove only the confirmed ingress mapping, firewall rule and
dedicated proxy listener. Back up the current proxy configuration and validate
its replacement before reloading. Preserve the running Bridge, its state, other
forwarding rules and the versions of the existing proxy services.
