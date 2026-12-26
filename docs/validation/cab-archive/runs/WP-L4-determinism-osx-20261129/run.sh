#!/bin/bash
set -euo pipefail
ROOT={mac-home}/FileCatValidation/cab-lzx-ff598-20261129
mkdir -p "$ROOT/reports"
export DOTNET_ROOT={mac-home}/.dotnet
export PATH="$DOTNET_ROOT:/usr/bin:/bin:/usr/sbin:/sbin"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1
export FILECAT_CAB_CORPUS_DIR="$ROOT/cab-corpus-six"
cd "$ROOT/source"
"$DOTNET_ROOT/dotnet" test tests/FileCat.Core.Tests/FileCat.Core.Tests.csproj -c Release -m:1 \
  -p:NuGetAudit=false --filter 'FullyQualifiedName~CabLzxEncoderTests' \
  --logger 'trx;LogFileName=cab-lzx-mac-ff598.trx' --results-directory "$ROOT/reports" \
  >"$ROOT/reports/encoder-test.log" 2>&1
cat "$ROOT/reports/encoder-test.log" | tail -n 15
