#!/usr/bin/env bash
set -euo pipefail
root=/mnt/e/FileCat/.tmp/worktrees/post-1-1-implementation
qa="$root/.tmp/post-1-1-tests/mint-o-qa-20261216"
cd "$root"
dotnet publish src/FileCat.App/FileCat.App.csproj -c Release -r linux-x64 --self-contained true \
    -p:PublishReadyToRun=false -p:FileCatEcryptfsStateQualification=true \
    -p:Version=1.2.0-dev.post11.mint -o "$qa/dev-app"
tar -C "$qa/dev-app" -czf "$qa/dev-app.tar.gz" .
sha256sum "$qa/dev-app.tar.gz" "$qa/dev-app/FileCat" "$qa/dev-app/FileCat.Core.dll"
