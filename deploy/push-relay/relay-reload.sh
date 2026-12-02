#!/bin/sh
set -eu
# Certbot can invoke deploy hooks for several lineages. Never reload another app.
if [ "${RENEWED_LINEAGE:-}" = /etc/codex-mobile-relay/acme/live/codex-mobile-relay ]; then
    /usr/bin/systemctl reload codex-mobile-relay-nginx.service
fi
