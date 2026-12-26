#!/bin/bash
set +x
set -euo pipefail
umask 077
contents=$(CDPATH= cd -- "$(/usr/bin/dirname -- "${BASH_SOURCE[0]}")/.." && pwd -P)
package=$(CDPATH= cd -- "$contents/../.." && pwd -P)
exec /usr/bin/osascript -l JavaScript "$contents/Resources/Bridge.js" "$package"
