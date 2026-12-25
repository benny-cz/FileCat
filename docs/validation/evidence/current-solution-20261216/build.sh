#!/usr/bin/env bash
set -uo pipefail
root=/mnt/e/FileCat/.tmp/worktrees/post-1-1-implementation
out="$root/.tmp/post-1-1-tests/current-solution-20261216"
[[ $(id -u) -eq 1000 ]] || exit 2
cd "$root"
mkdir -p "$out"
{
    date -u '+start_utc=%Y-%m-%dT%H:%M:%SZ'
    id
    uname -a
    dotnet --version
} > "$out/build-host.txt"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export MSBUILDDISABLENODEREUSE=1
nice -n 10 ionice -c 3 dotnet build FileCat.slnx -m:1 \
    -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false \
    -p:FileCatEcryptfsStateQualification=false --nologo --verbosity quiet \
    > "$out/build.log" 2>&1
rc=$?
printf '%s\n' "$rc" > "$out/build-exit.txt"
date -u '+end_utc=%Y-%m-%dT%H:%M:%SZ' >> "$out/build-host.txt"
exit "$rc"
