# Embedded CAB host-reader short-chain finding

The `cab-host-reader` Linux fuzz run on candidate
`c97ec65089670bab72db616716d3aef70e6d12a1` found an MSI stream whose
directory entry declared 7,602,176 bytes but whose FAT chain ended after the
initial eight 512-byte sectors. The retained [20,626-byte input](runs/WP-E2-host-reader-fuzz-finding-20261130/cab-host-reader-short-chain.bin)
has SHA-256
`9e0940759b53c09b67b5bd55b23dc70b36bdd687c90d275893fda63ad384db0d`.
The old host reader validated only the CAB header, retained the short chain,
and listed a member using the false declared size. The fuzz oracle rejected
that metadata and produced a crash artifact after 324.595 CPU seconds.

`CompoundFileReader.RetainStream` now checks that every retained physical or
mini stream has enough chain entries for its declared size. For mini streams,
it also checks that every referenced mini-sector byte is backed by the root
physical chain. A short chain is rejected before the host reader lists the
candidate. The existing generic `OpenStream` behavior is unchanged.

The corrected [focused TRX](runs/WP-E2-host-reader-fuzz-finding-20261130/host-reader-focused.trx),
SHA-256 `1b0dbbcc0a5caf7cbadb433ea3d7b7a59df8070d9e45833ca89f43650bfb9351`,
records 42 passes, zero failures and zero skips for the compound-file and
embedded-host reader tests. Two new cases cover a short regular chain and a
mini stream whose root physical chain ends early, each alongside an intact
cabinet. The rebuilt harness's [replay report](runs/WP-E2-host-reader-fuzz-finding-20261130/replay-after-fix.json),
SHA-256 `f5ad77bfaee9b6938a4e60c9754382e6d4dc9a01797231744bb2c14db281abe6`,
records the original input as one refusal, zero acceptances, zero failures.
The same 42-case selection passed on [macOS arm64](runs/WP-E2-host-reader-fuzz-finding-20261130/host-reader-focused-macos.trx),
TRX SHA-256 `8523c91ae0c017903be8d16e5461cb362ec071128f2c552036a3768d73ff539b`,
and [Linux x64](runs/WP-E2-host-reader-fuzz-finding-20261130/host-reader-focused-linux.trx),
TRX SHA-256 `6e9b9b921dc10abbc897e1309cc1da2a9357e1b4fb5c9caa8dba99ec0c263f09`,
with zero failures and skips on each.
The new `9139963aafb1d02eb913b4e3a4c66b12f89d7228` Ubuntu candidate's
uninstrumented harness likewise recorded one refusal and zero failures in its
[Linux replay report](runs/WP-E2-host-reader-fuzz-finding-20261130/replay-linux-after-fix.json),
SHA-256 `a6d930f9bc9d58d1c2d17fdfc53145f2557fc9fd92f9bcd37294673113599888`.
The instrumented image is exercised through its native driver; the direct
`replay-corpus` command used the same candidate checkout's uninstrumented
Release harness.

The old candidate's interrupted `cab-host-reader` floor is not evidence for
G-EMB (c). A fresh source-bound image and clean target run are required.

The fixed-source full Core suites also passed on
[Windows x64](runs/WP-E2-core-full-win-x64-913.json) (11,827 passed, 1,493
skipped) and [macOS arm64](runs/WP-E2-core-full-osx-arm64-913.json) (12,698
passed, 617 skipped), each with zero failures. The first Mac attempt used an
SSH shell without `dotnet` on `PATH`; all 18 resulting failures were child
launch errors. Its corrected full rerun used the baseline runner's PATH and
passed.
