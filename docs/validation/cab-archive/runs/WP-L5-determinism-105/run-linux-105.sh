#!/usr/bin/env bash
set -euo pipefail
export PATH="{linux-home}/.dotnet:$PATH"
base={linux-home}/FileCatValidation/cab-final-f7755c9
source="$base/source-105"
test "$(git -C "$source" rev-parse HEAD)" = 105280f58fc93d79ec5e4a48d7849a4ce9be22e5
results="$base/results-105/lzx-determinism-linux-fixed"
test ! -e "$results"
mkdir -p "$results"
cd "$source"
FILECAT_CAB_CORPUS_DIR={linux-home}/FileCatValidation/cab-lzx-ff598-20261129/cab-corpus-six \
  nice -n 10 dotnet test tests/FileCat.Core.Tests/FileCat.Core.Tests.csproj -c Release --no-build \
  --filter 'FullyQualifiedName~CabLzxEncoderTests.Output_is_identical_across_runs_and_platforms' \
  --logger 'trx;LogFileName=lzx-determinism-linux-105.trx' --results-directory "$results" \
  > "$results/lzx-determinism-linux-105.log" 2>&1
tail -n 6 "$results/lzx-determinism-linux-105.log"
