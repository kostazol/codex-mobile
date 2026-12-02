#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
tools="${CODEX_MOBILE_TOOLS:-$root/.tools}"
command="${1:-doctor}"
if [ "$#" -gt 0 ]; then shift; fi
node_bin="$(command -v node || true)"
if [ -n "$node_bin" ] && ! "$node_bin" -e 'const [m,n]=process.versions.node.split(".").map(Number);process.exit((m===22&&n>=18)||m===24?0:1)'; then node_bin=''; fi
if [ -z "$node_bin" ]; then
  node_bin="$tools/node/bin/node"
  if [ ! -x "$node_bin" ]; then
    [ "$command" = bootstrap ] || { echo 'Compatible Node missing. Run scripts/mobile.sh bootstrap.' >&2; exit 1; }
    [ "$(uname -m)" = x86_64 ] || { echo 'Only x86_64 Linux is pinned.' >&2; exit 1; }
    read -r platform version url checksum < <(awk '$1 == "linux" {print}' "$root/scripts/node-bootstrap.lock")
    mkdir -p "$tools/downloads"
    archive="$tools/downloads/node-bootstrap.tar.gz"
    curl --fail --location --retry 2 "$url" --output "$archive"
    printf '%s  %s\n' "$checksum" "$archive" | sha256sum --check -
    mkdir -p "$tools/node"
    tar -xzf "$archive" -C "$tools/node" --strip-components=1
  fi
fi
exec "$node_bin" "$root/scripts/mobile.mjs" "$command" "$@"
