#!/bin/bash
# Terminal gate 1: stops a running gate1_trace.py trace (SIGINT: it stops what it started on its way out).
for p in $(pgrep -f "[g]ate1_trace.py --work"); do kill -INT "$p"; done
sleep 4
pgrep -af "[g]ate1_trace.py --work" || echo "no trace running"
