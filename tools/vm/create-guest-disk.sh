#!/usr/bin/env bash
# Thin wrapper around tools/vm/create-guest-disk.py (see that file for the disk layout and requirements).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
exec python3 "$ROOT/tools/vm/create-guest-disk.py" "$@"
