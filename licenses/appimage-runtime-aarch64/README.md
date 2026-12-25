# AppImage wrapper notices (aarch64)

This frozen snapshot belongs to FileCat's aarch64 AppImage. It retains the original
type2-runtime root LICENSE and the exact libfuse, squashfuse, musl, zstd, zlib and
mimalloc source license texts of the versions that runtime contains. `index.json`
records their byte hashes, the source archives they come from (with their hashes)
and the exact runtime input SHA-256. FileCat keeps that runtime input in its
repository (`eng/linux/appimage-runtime/runtime-aarch64`).

FileCat built this runtime itself, by the owner's decision of 18 December 2026, from
the sources of its corresponding-source bundle (type2-runtime commit fedfad51,
libfuse 3.15.0, squashfuse 0.5.2) with `rebuild.sh --arch aarch64`: upstream's own
aarch64 build of that commit has no public build log. The index records the build
host, the arm64 image of the Alpine 3.21 base image, the package versions installed
in the build container and the build's complete log; three builds from freshly
pulled base images gave the same bytes. The package tool verifies the runtime and
this snapshot before copying this directory into the AppImage payload.

Alpine 3.21 had updated zlib to 1.4, zstd to 1.6.0 and musl-dev to 1.2.5-r12 by the
time of the build, so the zlib and zstd texts here are those of zlib 1.4 and zstd
1.6.0, taken from the source archives Alpine 3.21 builds those packages from (checked
against its APKBUILD sha512sums). Their bytes are the same as those of zlib 1.3.2 and
zstd 1.5.6 in the x86_64 snapshot (`licenses/appimage-runtime`).

The runtime statically links libfuse 3.15.0, licensed under LGPL-2.1. Every FileCat
aarch64 AppImage release therefore also publishes
`FileCat-<version>-linux-arm64-appimage-runtime-source.tar.gz`, the same bundle as the
x86_64 AppImage's: the sources exactly as published, both package lists, this build's
log, a README and `rebuild.sh`.

This snapshot does not establish legal eligibility, and it is not a qualified release
candidate; the open items are those of the x86_64 snapshot. Review and update the
runtime bytes, the build record, the source bundle and these notice texts together.
