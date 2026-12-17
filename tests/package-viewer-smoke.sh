#!/usr/bin/env bash
# Run under xvfb-run on an isolated runner with port 48173 free.
set -euo pipefail
package=$(realpath "${1:?pass the extracted Linux bundle directory}")
fixture=$(mktemp -d)
viewer=
agent=
cleanup() {
    if [[ -n $viewer ]]; then kill "$viewer" 2>/dev/null || true; fi
    if [[ -n $agent ]]; then kill "$agent" 2>/dev/null || true; fi
    rm -rf "$fixture"
}
trap cleanup EXIT
export XDG_CONFIG_HOME="$fixture/config" TAILWATCH_TAILSCALE="$fixture/tailscale"
cat >"$TAILWATCH_TAILSCALE" <<'EOF'
#!/bin/sh
[ "$*" = "status --json" ] || exit 1
if [ -f "$XDG_CONFIG_HOME/stopped" ]; then
    echo '{"BackendState":"Stopped"}'
else
    echo '{"BackendState":"Running","CurrentTailnet":{"Name":"test","MagicDNSSuffix":"test.ts.net"},"Self":{"ID":"test-self","HostName":"workstation","OS":"linux","TailscaleIPs":["100.64.0.1"]}}'
fi
EOF
chmod +x "$TAILWATCH_TAILSCALE"
mkdir -p "$XDG_CONFIG_HOME"
"$package/Tailwatch" &
viewer=$!
wait_for_count() {
    for _ in {1..100}; do
        kill -0 "$viewer"
        if window=$(xdotool search --onlyvisible --name "^Tailwatch .* $1 reporting$"); then return; fi
        sleep .25
    done
    echo "Viewer did not show $1 reporting machines" >&2
    exit 1
}
wait_for_count 1
agent=$(pgrep -P "$viewer" -x tailwatch-agent)
[[ $(readlink "/proc/$agent/exe") == "$package/tailwatch-agent" ]]
touch "$XDG_CONFIG_HOME/stopped"
wait_for_count 0
rm "$XDG_CONFIG_HOME/stopped"
wait_for_count 1
xdotool windowfocus "$window" key ctrl+q
for _ in {1..40}; do
    if ! kill -0 "$viewer" 2>/dev/null; then break; fi
    sleep .25
done
if kill -0 "$viewer" 2>/dev/null; then echo "Viewer failed to quit" >&2; exit 1; fi
wait "$viewer"
viewer=
if kill -0 "$agent" 2>/dev/null; then echo "Viewer left an orphan agent" >&2; exit 1; fi
agent=
echo "Linux viewer reported live metrics, recovered from disconnect and stopped its helper."
