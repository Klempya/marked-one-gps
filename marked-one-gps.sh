#!/usr/bin/env bash
# Launches Marked One GPS (Linux version).
# Usage: ./marked-one-gps.sh [--port N] [--lang en] [--open] [--help] ...
set -euo pipefail
DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN="$DIR/dist/marked-one-gps"

if [[ ! -x "$BIN" ]]; then
    echo "Executable not found: $BIN" >&2
    echo "Build it with: ./build.sh   (requires the .NET 10 SDK)" >&2
    exit 1
fi

# ptrace warning: reading the game's memory requires ptrace_scope=0 (or root).
if [[ "$(cat /proc/sys/kernel/yama/ptrace_scope 2>/dev/null || echo 1)" != "0" && "$(id -u)" != "0" ]]; then
    echo "Note: kernel.yama.ptrace_scope is not 0 — reading the game's memory" >&2
    echo "      may fail (permission denied). Run once:" >&2
    echo "        sudo sysctl -w kernel.yama.ptrace_scope=0" >&2
    echo "      (or install 99-marked-one-gps.conf into /etc/sysctl.d/), or start" >&2
    echo "      this app with sudo." >&2
fi

exec "$BIN" "$@"
