#!/bin/bash
# Terminal gate 1: starts gate1_trace.py detached in ~/fc-gate1 on the test VM (it checks the device's identity itself).
# usage: start-trace.sh OUTNAME DEVICE loop|stick [SERIAL]  (the console goes to runs/OUTNAME.console)
cd ~/fc-gate1 || exit 1
out=$1 device=$2 kind=$3 serial=${4:-}
rm -rf "runs/$out"
extra=()
if [ -n "$serial" ]; then extra=(--serial "$serial"); fi
setsid nohup timeout 14400 python3 -I gate1_trace.py --work "$HOME/fc-gate1" --device "$device" --kind "$kind" "${extra[@]}" \
  --out "$HOME/fc-gate1/runs/$out" > "$HOME/fc-gate1/runs/$out.console" 2>&1 < /dev/null &
echo "started $out"
