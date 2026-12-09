#!/bin/bash
# Compatibility wrapper; use CopyGameDataToMobile.sh ios for the unified entry.
set -euo pipefail
PROJ="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
exec "$PROJ/CopyGameDataToMobile.sh" ios "$@"
