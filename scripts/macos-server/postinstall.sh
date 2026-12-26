#!/bin/sh
set -eu
# Finder convenience on the current system only. Never replace any existing
# item, including a broken link. Pass the parent directory to ln so the
# last path component is created with symlink(2), even in a creation race.
[ "$3" = / ] || exit 0
app='/usr/local/libexec/codex-mobile/Codex Mobile.app'
shortcut='/Applications/Codex Mobile.app'
[ -d /Applications ] && [ ! -L /Applications ] || exit 0
[ -d "$app" ] && [ ! -L "$app" ] || exit 0
[ ! -e "$shortcut" ] && [ ! -L "$shortcut" ] || exit 0
/bin/ln -s "$app" /Applications/ || exit 0
