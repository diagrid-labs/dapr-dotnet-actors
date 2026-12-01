#!/usr/bin/env bash
# Smoke test for the actor demo: starts dapr-multiapp.yaml with `dapr run -f`, waits for the
# client to finish its calls and to see the AutoDim reminder lower the brightness (the thing
# the README tells the presenter to look for), and fails if the client log has an exception
# or an expected line is missing. Always stops what it started.
#
# Run from anywhere; the script changes to the repo root. Needs Dapr initialized (Redis on
# localhost:6379 is the actor state store).
set -euo pipefail

# Job control puts the background `dapr run` in its own process group, so the EXIT trap
# can kill the group (dapr, daprd and both apps) even when `dapr stop` can't.
set -m

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

run_file=dapr-multiapp.yaml
app_port=5008   # the only fixed port in the run file; the sidecar ports are assigned by Dapr
state_port=6379 # Redis, the actor state store in resources/actorstore.yaml
log="$root/smoke-actors.log"
run_pid=""

cleanup() {
  local code=$?
  trap - EXIT
  dapr stop -f "$run_file" >/dev/null 2>&1 || true
  if [[ -n "$run_pid" ]]; then
    kill -TERM -- "-$run_pid" 2>/dev/null || true
    for _ in 1 2 3 4 5 6 7 8 9 10; do
      kill -0 "$run_pid" 2>/dev/null || break
      sleep 1
    done
    kill -KILL -- "-$run_pid" 2>/dev/null || true
    wait "$run_pid" 2>/dev/null || true
  fi
  # When a sidecar fails to start, `dapr run` exits and can leave the app it started behind
  # (it runs in its own process group), so sweep up anything launched from this checkout.
  pkill -TERM -f "$root/(service|client)/bin/" 2>/dev/null || true
  pkill -TERM -f "daprd.*$root" 2>/dev/null || true
  if [[ $code -ne 0 && -f "$log" ]]; then
    echo "--- dapr run output (last 200 lines) ---" >&2
    tail -n 200 "$log" >&2 || true
  fi
  exit $code
}
trap cleanup EXIT
trap 'exit 143' TERM
trap 'exit 130' INT

port_open() { (exec 3<>"/dev/tcp/127.0.0.1/$1") 2>/dev/null; }

if port_open "$app_port"; then
  echo "Something already listens on port ${app_port}. Stop it first (dapr stop -f $run_file)." >&2
  exit 1
fi
if ! port_open "$state_port"; then
  echo "Nothing listens on port ${state_port}. The actor state store needs Redis (dapr init starts it)." >&2
  exit 1
fi

dotnet build Actors.sln --nologo -v q

dapr run -f "$run_file" >"$log" 2>&1 &
run_pid=$!

# Poll the log until a line matching the pattern shows up.
wait_for_line() { # <pattern> <timeout-seconds>
  local deadline=$((SECONDS + $2))
  until grep -Eq -- "$1" "$log"; do
    if ! kill -0 "$run_pid" 2>/dev/null; then
      echo "dapr run exited before this line appeared: $1" >&2
      return 1
    fi
    if ((SECONDS >= deadline)); then
      echo "Timed out after ${2}s waiting for: $1" >&2
      return 1
    fi
    sleep 2
  done
  echo "found: $1"
}

client() { grep -F "== APP - ActorClient ==" "$log" || true; }

wait_for_line "ActorClient ==.*After reset: 0" 120
# The brightness can only be updated one call at a time. A reminder tick can land between the
# reset and the end of the 10 calls, so 9 is also a valid result.
wait_for_line "ActorClient ==.*After 10 concurrent calls: (9|10)$" 60
# The AutoDim reminder fires every 20 seconds and lowers the brightness by one.
wait_for_line "ActorClient ==.*Brightness changed: [0-9]+ .* [0-9]+$" 90
wait_for_line "ActorService ==.*Auto-dimmed brightness to [0-9]+" 10

if client | grep -qi "exception"; then
  echo "The client log contains an exception:" >&2
  client | grep -i -B1 -A5 "exception" >&2
  exit 1
fi
if grep -F "== APP - ActorService ==" "$log" | grep -Eq "(^|[[:space:]])fail:"; then
  echo "The service log contains a failed log entry:" >&2
  grep -F "== APP - ActorService ==" "$log" | grep -E -A5 "(^|[[:space:]])fail:" >&2
  exit 1
fi

echo "smoke-actors OK"
