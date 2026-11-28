#!/bin/sh
# 把 GZCTF 注入的动态 flag 落盘到 /flag，并保留环境变量（FlaskPIN 兼容双路径）。
set -eu

if [ -n "${GZCTF_FLAG:-}" ]; then
    printf '%s\n' "$GZCTF_FLAG" > /flag
    chmod 600 /flag 2>/dev/null || true
fi

exec "$@"
