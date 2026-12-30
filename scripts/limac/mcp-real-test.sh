#!/usr/bin/env bash
# Runs the app's MCP classes against the official reference servers. It downloads them, so it is meant for the
# "MCP test" workflow on GitHub (Linux and Windows), not for a developer's computer.
set -euo pipefail

everything=2.5.1
filesystem=2.6.0
sdk=1.32.3 # its example server has the OAuth demo

root="$(cd "$(dirname "$0")/../.." && pwd)"
work="${RUNNER_TEMP:?run this in the MCP test workflow}/mcp-real"
mkdir -p "$work"
cd "$work"
npm install --no-audit --no-fund --ignore-scripts \
    "@modelcontextprotocol/server-everything@$everything" \
    "@modelcontextprotocol/server-filesystem@$filesystem" \
    "@modelcontextprotocol/sdk@$sdk"

modules="$work/node_modules"
if command -v cygpath >/dev/null; then modules="$(cygpath -m "$modules")"; fi

pids=()
stop() { for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done; }
trap stop EXIT

PORT=3101 node "$modules/@modelcontextprotocol/server-everything/dist/index.js" streamableHttp >everything.log 2>&1 &
pids+=($!)
MCP_PORT=3102 MCP_AUTH_PORT=3103 node "$modules/@modelcontextprotocol/sdk/dist/esm/examples/server/simpleStreamableHttp.js" \
    --oauth --oauth-strict >oauth.log 2>&1 &
pids+=($!)
for port in 3101 3102 3103; do
    for try in $(seq 60); do
        # Any answer will do: it only has to listen.
        curl -s -o /dev/null "http://localhost:$port/" && break
        [ "$try" -lt 60 ] || { echo "Nothing listens on port $port."; cat ./*.log; exit 1; }
        sleep 1
    done
done

export MCP_REAL_MODULES="$modules"
export MCP_REAL_EVERYTHING_URL=http://localhost:3101/mcp
export MCP_REAL_OAUTH_URL=http://localhost:3102/mcp

cd "$root"
dotnet build Axiom.Core.Tests -v q --nologo
dotnet Axiom.Core.Tests/bin/Debug/net10.0/Axiom.Core.Tests.dll -class Axiom.Core.Tests.OwnMcpRealServerTests | tee "$work/tests.txt"
# A skipped test means the servers were not used.
grep -Eq "Total: [1-9][0-9]*, Errors: 0, Failed: 0, Skipped: 0" "$work/tests.txt"
