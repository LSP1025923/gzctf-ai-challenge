#!/bin/sh
set -eu

root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
image=${COLLECTOR_IMAGE:-gzctf-ai-collector:smoke}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT INT TERM

docker build -t "$image" -f "$root/Dockerfile" "$root"
mkdir -p "$work/log" "$work/state"
: > "$work/log/ai-connect.log"
cat > "$work/config.json" <<'EOF'
{
  "baseUrl": "https://ctf.example.test",
  "collectorId": "container-smoke",
  "logPath": "/work/log/ai-connect.log",
  "statePath": "/work/state/state.db",
  "startAtEnd": true,
  "providerDomains": ["openai.com"],
  "mappings": {
    "smoke-user": {
      "gameId": 1,
      "participationId": 1,
      "userId": null,
      "attributionAmbiguous": true
    }
  }
}
EOF

docker run --rm --user 0:0 -v "$work:/work" --entrypoint sh "$image" -c \
  'chown -R 65532:13 /work/state && chown root:13 /work/config.json /work/log/ai-connect.log && chmod 640 /work/config.json /work/log/ai-connect.log'
docker run --rm \
  -e GZCTF_API_TOKEN=container-smoke-token \
  -v "$work:/work" \
  "$image" --config /work/config.json --once
test -s "$work/state/state.db"
echo "container smoke test passed"
