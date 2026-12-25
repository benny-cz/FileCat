# TV-12 private server development checks

**Date:** 2026-12-15 (Europe/Prague). **Scope:** source-level remote and permissions checks on the post-1.1.0 branch. These checks do not qualify an installed feature candidate or close TV-12.

## Artifact, host and route

| Item | Tested value |
| --- | --- |
| Client source | `codex/post-1-1-implementation`, based on `d3ff2373b`, with the A–O changes through `b23de204e` and the test-harness change recorded here. The final **Release** `FileCat.Remote.Tests.dll` SHA-256 was `3ba5150e9e5a96001ea6435347dd9022e03b150fdcb79b364a1fa8a6a70a729e`; the changed `TestSshd.cs` SHA-256 was `2ac1ba4d5c132831ad76c002a6f452c83ffbf38b7514849d51f863ab34221527`. |
| Host | Existing Ubuntu 24.04.4 WSL2 x64 VM, kernel `6.18.58.1-microsoft-standard-WSL2`, ordinary `marek` UID 1000, .NET SDK `10.0.101`. The requested source worktree was mounted through 9p at `/mnt/e`; `/tmp` was ext4 on `/dev/sdd`. The separate SFTP admission fixture used UID-private `/run/user/1000` tmpfs. |
| SSH/SFTP server | Ubuntu OpenSSH `9.6p1-3ubuntu13.20` amd64 private loopback `sshd` and `sftp-server`, launched per test with generated keys and ordinary-user files. The package SHA-256 values were `5d0d5eb672ddc27601e2da4e8465c5736dc73375a21bc1cd1834fcb08fb155bf` and `111fb22cab9abf220b681f97eefa195ccfacef7d85561772ecef22e88db2d7bb`; extracted executable hashes were `95b291d957f87dd200796c4986c97b6f4d970e26ad620ec9174e69c13ec5c137` and `663f26adbb686b634be65f7c34f518a2795da044e78588830444caffdd67da35`. Extracted `libwrap0` SHA-256 package `36118b862539868408ee056411d6e470068d14c46e5296b29bfb744770f5d2ce` supplied the private runtime dependency. No system OpenSSH package was installed. |
| FTP/FTPS server | Ubuntu `python3-pyftpdlib` `1.5.9-1` package SHA-256 `5c50b89a82b24b89df0375e90fb94512c0b7b324d39adb5a8094be72a2d498ad`, extracted into the worktree and supplied through `PYTHONPATH`. Tests launched private loopback FTP, explicit FTPS and implicit FTPS instances with fixture-controlled certificates. No system Python package was installed. |

The test harness now accepts `FILECAT_SFTP_SERVER` for a separate, existing, fully qualified SFTP binary when a test needs an external subsystem. This let the extracted server supply descriptor-limited and interception fixtures without installing it under `/usr/lib`. An invalid override fails explicitly instead of silently skipping the fixture; configuration and shell punctuation are rejected. `FILECAT_SSHD` selected the extracted daemon; `LD_LIBRARY_PATH` supplied its extracted dependency. The default system-path search remains available.

## Test results

Counts are passed / skipped / failed. TRX files are retained in the worktree's ignored `.tmp/tv12-openssh/` evidence directory; each link below names the exact result.

| Run and route | Result | TRX SHA-256 |
| --- | ---: | --- |
| Reviewed `OpenSshIntegrationTests`, private real OpenSSH/SFTP server where required | **10 / 0 / 0**, exit 0. [TRX](../../.tmp/tv12-openssh/tv12-openssh-reviewed.trx) | `7200a485cd708f94a7806070f24b2b2e56f4486eb80532dd22c2cff7a9e57fa2` |
| Reviewed `SmallFileRoundTripTests` and `FtpIntegrationTests`, private real OpenSSH plus pyftpdlib FTP/FTPS | **36 / 0 / 0**, exit 0. [TRX](../../.tmp/tv12-openssh/tv12-ftp-ftps-reviewed.trx) | `c195ae4596f65ab788f8e81d55b6fbba1b02e64f0fb0657b8e0cd7e8f268b1bb` |
| Reviewed `SftpPermissionAdmissionTests`, private real OpenSSH and UID-private tmpfs fixture | **43 / 4 / 0**, exit 0. [TRX](../../.tmp/tv12-openssh/tv12-sftp-permission-reviewed.trx) | `645d9591afca3586ecaaf654109afcdf8c26967e9a8e5026d29097bfd99ce2c0` |
| Related remote recovery and permission groups, combining real-server cases with deterministic simulations | **435 / 40 / 0**, exit 0. [TRX](../../.tmp/tv12-openssh/tv12-remote-live-recovery.trx) | `6d5cd67b64b6a8496743e1eeec99b997c7768ac3af355c326da882567188c3d1` |

The reviewed SFTP admission skips explicitly require four other fixtures: an independently owned OpenSSH server-stack variation, a second-account hard-link race, a FreeBSD ZFS NFSv4 ACL export, and Windows OpenSSH. The earlier bring-up runs are retained separately: OpenSSH/roundtrip before the external SFTP binary **18 / 3 / 0** (`d82742d4e6ddca9fba741690c3e8c17beb5eddb66b7eb566163b07c541ff9eb5`), with the external binary **19 / 2 / 0** (`79a4665eecef97d282216e285420a62d2bf72a46093d7cf2165f8b0916c063bd`), pyftpdlib **36 / 0 / 0** (`64c8d2012dec15576b36c595cafea86345efcabc08f8a765d140c81b7d7fafe6`), and SFTP admission **43 / 4 / 0** (`64359d94e98ea90d887fd5e66b87f01ad839569f363f7a6936171ec76c102ebc`). They ran on a pre-reviewed harness build and are not substituted for the three reviewed runs.

These tests exercise live host-key decisions, SFTP listing and transfer semantics, small-file request counts, link handling, exact security observations, selected mode/group review and refusal paths, FTP/FTPS listing provenance and certificate/data-channel behavior, and uncertain publication/recovery controls. The 435-case group includes simulated transports and fault injection; its count must not be read as 435 live-server cases. All test servers used loopback and development source, not a packaged desktop or a remote production service.

A later [Mac OpenSSH 10.5 and Ubuntu vsftpd 3.0.5 receipt](POST_1_1_TV12_MAC_VSFTPD_2026-12-15.md) adds two live SFTP cases on macOS arm64/APFS, two live FTP cases with one FTPS-only skip, and three live explicit FTPS cases. Five opt-in external cases skip without fixture variables. Those routes use the actual FileCat connectors and remain development source checks.

## Gate and cleanup

TV-12 remains **open** for additional SFTP implementations and installed-client journeys on the actual candidate, including trust, reconnect/resume, delayed saves, origin marks and uncertain publication across the claimed routes. The owner has selected no protected candidate ref or version. The remote permissions ledger's Ubuntu OpenSSH 9.6p1 route remains the only qualified SFTP setter; these runs add branch regression evidence and do not expand that route or enable a capability. Windows OpenSSH and servers without `lsetstat` remain inspection-only. The FreeBSD ACL visibility limit remains disclosed.

The private server processes and `/run/sshd` directory were absent after the run. The task-owned SFTP admission directory under `/run/user/1000` was removed. The extracted server and Python packages were removed from the worktree after preserving the TRX files. The WSL VM was left intact; the two pre-existing Windows 11 x64 and Mac ARM64 VMs remain running and intact.
