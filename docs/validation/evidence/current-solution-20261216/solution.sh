#!/usr/bin/env bash
set -euo pipefail
[[ $(id -u) -eq 0 ]] || exit 2
root=/mnt/e/FileCat/.tmp/worktrees/post-1-1-implementation
out="$root/.tmp/post-1-1-tests/current-solution-20261216"
render="$root/tests/FileCat.Rendering.Tests/bin/Debug/net10.0"
core="$root/tests/FileCat.Core.Tests/bin/Debug/net10.0/.tmp"
test -d "$render" && test -d "$core" && test -f "$render/FileCat.Rendering.Tests.dll"
mkdir -p "$out/results"
scratch=$(mktemp -d /tmp/filecat-solution-ext4.XXXXXXXX)
case "$scratch" in /tmp/filecat-solution-ext4.[A-Za-z0-9]*) ;; *) exit 2 ;; esac
chmod 0755 "$scratch"
install -d -m 0700 -o 1000 -g 1000 "$scratch/render" "$scratch/core-fixtures" "$scratch/analysis-fixtures"
cleanup() {
    if mountpoint -q "$core"; then umount "$core"; fi
    if mountpoint -q "$render"; then umount "$render"; fi
    case "$scratch" in /tmp/filecat-solution-ext4.[A-Za-z0-9]*) rm -rf -- "$scratch" ;; esac
}
trap cleanup EXIT
cp -a -- "$render/." "$scratch/render/"
for leaf in FileCat.Rendering.Tests.dll FileCat.dll FileCat.Core.dll; do
    cmp -s -- "$render/$leaf" "$scratch/render/$leaf"
done
mount --bind "$scratch/render" "$render"
mount --bind "$scratch/core-fixtures" "$core"
{
    date -u '+start_utc=%Y-%m-%dT%H:%M:%SZ'
    runuser -u marek -- id
    uname -a
    findmnt -T "$render" -no SOURCE,FSTYPE,TARGET
    findmnt -T "$core" -no SOURCE,FSTYPE,TARGET
    findmnt -T "$scratch/analysis-fixtures" -no SOURCE,FSTYPE,TARGET
    for leaf in FileCat.Rendering.Tests.dll FileCat.dll FileCat.Core.dll; do sha256sum "$render/$leaf"; done
} > "$out/solution-host.txt"
cd "$root"
set +e
runuser -u marek -- env FILECAT_TEST_ANALYSIS_FIXTURE_ROOT="$scratch/analysis-fixtures" \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 MSBUILDDISABLENODEREUSE=1 \
    nice -n 10 ionice -c 3 dotnet test FileCat.slnx -m:1 --no-build --no-restore \
    -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false \
    -p:FileCatEcryptfsStateQualification=false \
    --logger trx --results-directory "$out/results" --verbosity quiet \
    > "$out/solution.log" 2>&1
rc=$?
set -e
printf '%s\n' "$rc" > "$out/solution-exit.txt"
date -u '+end_utc=%Y-%m-%dT%H:%M:%SZ' >> "$out/solution-host.txt"
exit "$rc"
