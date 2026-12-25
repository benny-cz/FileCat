#!/usr/bin/env bash
set -euo pipefail
export PATH="{mac-home}/.dotnet:$PATH"
base={mac-home}/FileCatValidation/cab-final-f7755c9
cd "$base/source-105"
results="$base/results-105/lzx-determinism"
mkdir -p "$results"
FILECAT_CAB_CORPUS_DIR={mac-home}/FileCatValidation/cab-corpus-six \
  dotnet test tests/FileCat.Core.Tests/FileCat.Core.Tests.csproj -c Release --no-build \
  --filter 'FullyQualifiedName~CabLzxEncoderTests.Output_is_identical_across_runs_and_platforms' \
  --logger 'trx;LogFileName=lzx-determinism-macos-105.trx' --results-directory "$results" \
  > "$results/lzx-determinism-macos-105.log" 2>&1
tail -n 6 "$results/lzx-determinism-macos-105.log"
