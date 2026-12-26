#!/usr/bin/env bash
# Writes the pacman repository's indexes: eng/arch/build-indexes.sh OUTPUT_DIRECTORY SIGNED_PACKAGE...
set -euo pipefail

output=${1:?pass an existing output directory}
shift
(( $# > 0 )) || { echo 'Pass the signed pacman packages.' >&2; exit 64; }
build=$(mktemp -d)
trap 'rm -rf -- "$build"' EXIT

repo-add --include-sigs "$build/filecat.db.tar.gz" "$@"
cp -L -- "$build/filecat.db" "$build/filecat.files" "$output/"
