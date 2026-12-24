#!/usr/bin/env bash
# Starts a Cantus image on an empty volume and signs in with the join code from its log.
# Usage: scripts/docker_smoke_test.sh <image>
set -euo pipefail

image="${1:?Usage: $0 <image>}"
name="cantus-smoke-$$"
volume="${name}-data"

cleanup() {
  status=$?
  if [ "$status" -ne 0 ]; then
    docker logs "$name" 2>&1 | tail -50 || true
  fi
  docker rm -f "$name" >/dev/null 2>&1 || true
  docker volume rm "$volume" >/dev/null 2>&1 || true
}
trap cleanup EXIT

fail() {
  echo "FAIL: $1" >&2
  exit 1
}

start_container() {
  docker run -d --name "$name" -p 127.0.0.1::5000 -v "$volume:/app/data" "$image" >/dev/null
  url="http://$(docker port "$name" 5000/tcp | head -n 1)"
  for _ in $(seq 60); do
    if curl -fsS -o /dev/null "$url/api/health" 2>/dev/null; then
      return
    fi
    sleep 0.5
  done
  fail "the server did not become healthy"
}

code_from_log() {
  docker logs "$name" 2>&1 | sed -n 's/.*Join code: \([A-Z0-9]*\).*/\1/p' | tail -n 1
}

create_session() {
  curl -sS -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
    -d "{\"displayName\":\"smoke\",\"joinCode\":\"$1\"}" "$url/api/auth/local"
}

start_container
code="$(code_from_log)"
[ -n "$code" ] || fail "the log has no join code"
[ "$(create_session "wrong-code")" = 401 ] || fail "a wrong join code was accepted"
[ "$(create_session "$code")" = 200 ] || fail "the join code from the log was refused"

docker rm -f "$name" >/dev/null
start_container
[ "$(code_from_log)" = "$code" ] || fail "a new container on the same volume changed the join code"

echo "OK: the join code from the log works and survives a new container"
