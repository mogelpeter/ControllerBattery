#!/bin/sh
# Starts a built app without a controller: command line, autostart and 15 s of tray. Usage: unix/smoke.sh <executable>
set -eu
exe=$1
once=$("$exe" --once)
echo "$once"
"$exe" --autostart on
case $(uname) in
Darwin) entry="$HOME/Library/LaunchAgents/com.mogelpeter.controllerbattery.plist"; plutil -lint "$entry" ;;
*) entry="${XDG_CONFIG_HOME:-$HOME/.config}/autostart/controllerbattery.desktop"; grep '^Exec=' "$entry" ;;
esac
"$exe" --autostart off
test ! -e "$entry"

log=$(mktemp)
"$exe" >"$log" 2>&1 &
pid=$!
sleep 15
if ! kill -0 $pid 2>/dev/null; then echo "tray app exited early:"; cat "$log"; exit 1; fi
kill $pid
cat "$log"
if grep -qiE 'exception|failed' "$log"; then exit 1; fi
echo "smoke test passed: $exe"
