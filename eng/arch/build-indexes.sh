#!/usr/bin/env bash
set -euo pipefail

package=${1:?pass the signed pacman package}
output=${2:?pass an existing output directory}
build=$(mktemp -d)
trap 'rm -rf -- "$build"' EXIT

repo-add --include-sigs "$build/filecat.db.tar.gz" "$package"
cp -L -- "$build/filecat.db" "$build/filecat.files" "$output/"
