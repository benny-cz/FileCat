#!/usr/bin/env bash
set -euo pipefail
base={mac-home}/FileCatValidation/cab-535a8957
export PATH="{mac-home}/.dotnet:$PATH"
cd "$base"
packet_hash=$(shasum -a 256 source.tar.gz | awk '{print $1}')
test "$packet_hash" = e2690fa381c224830a434da3b9e87949a429ceaa593cab6c070e52d906e81009
packet_commit=$(set +o pipefail; gzip -cd source.tar.gz | git get-tar-commit-id)
test "$packet_commit" = 535a8957e7d89854d4fe4667b03e0ec75a425e46
mkdir -p source results
tar -xzf source.tar.gz -C source
cd source
dotnet restore tests/FileCat.Core.Tests/FileCat.Core.Tests.csproj --locked-mode -p:NuGetAudit=false > "$base/results/restore.log" 2>&1
dotnet build tests/FileCat.Core.Tests/FileCat.Core.Tests.csproj -c Release --no-restore -m:1 -p:NuGetAudit=false -v:q > "$base/results/build.log" 2>&1
dotnet test tests/FileCat.Core.Tests/FileCat.Core.Tests.csproj -c Release --no-build --no-restore \
  --filter 'FullyQualifiedName~CabLzxCodeTests' \
  --logger 'trx;LogFileName=lzx-codes-macos.trx' --results-directory "$base/results" \
  > "$base/results/lzx-codes-macos.log" 2>&1
FILECAT_CAB_CORPUS_DIR={mac-home}/FileCatValidation/cab-corpus-six \
  dotnet test tests/FileCat.Core.Tests/FileCat.Core.Tests.csproj -c Release --no-build --no-restore \
  --filter 'FullyQualifiedName~CabLzxEncoderTests.Output_is_identical_across_runs_and_platforms' \
  --logger 'trx;LogFileName=lzx-determinism-macos.trx' --results-directory "$base/results" \
  > "$base/results/lzx-determinism-macos.log" 2>&1
echo PASS
