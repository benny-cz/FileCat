# Flatpak app and summary signature fixture — 16 December 2026

## Scope and host

This checks Flatpak's two independent trust decisions with a tiny **transport probe**, not a FileCat binary or a release candidate. The owner has not selected a feature candidate or approved Flatpak publication. Source was `codex/post-1-1-implementation` at `ad4eb5abdcc93666c49179bbb6241b5a2a7b11f1` plus the uncommitted [fixture script](../../eng/validation/flatpak-bridge-signature-fixture.sh), SHA-256 `763e5ef6857262153364082ae0dec8877c00f5c45447babad3bdde3ef77927fb` at the final run.

A task-named disposable Ubuntu Base 24.04.5 WSL2 x86_64 VM ran kernel `6.18.58.1-microsoft-standard-WSL2` and Flatpak `1.14.6`. Its [official Ubuntu Base archive](https://cdimage.ubuntu.com/ubuntu-base/releases/24.04/release/ubuntu-base-24.04.5-base-amd64.tar.gz) matched SHA-256 `e77b6f10c2590cef872b33ee9f635a0e3fd1f57fb074c0e52b5c7f56147a0c86`. The installed `org.freedesktop.Platform/x86_64/25.08` runtime commit was `a567a7c84ac71e89f5a42ccfb49b9c9ba82290878b91f76de4d70206e55d283b`. The probe used root's private `flatpak --user` installation in that VM. It did not use a graphical session or an ordinary user's profile.

## Checks

The fixture generated two one-day QA OpenPGP keys in a private temporary directory. The trusted fingerprint at the final run was `B30183E3FD7DA4433243F09FCE9375544059094C`; the wrong-key fingerprint was `484223519BA2233D56BFC556B187A6A8C76361A8`. All three repositories contained the same tiny `app/org.filecat.SigningProbe/x86_64/dev` payload. The positive app commit was `90b193d5d1b29832f66f5e1fb68dee9de607da0c78968543212b76c4bab3393c`. The remote imported **only** the trusted public key.

| Repository | App commit | Summary | Result |
| --- | --- | --- | --- |
| Valid control | Trusted key | Trusted key | `flatpak --user install --no-deps` exited 0; `flatpak info` reported the commit; uninstall exited 0. |
| Bad summary | Trusted key | Wrong key | `flatpak --user remote-add` exited 1 with `public key not found`; no remote or app was admitted. |
| Bad app | Wrong key | Trusted key | Remote add exited 0, proving the summary passed; install exited 1 while pulling the app commit with `public key not found`. No app remained installed. |

The script's final invocation exited 0. A separate post-run check found no random-named fixture remote, installed probe app or temporary key directory. The three summary-signature SHA-256 values were `91859ba8a42c563b1d71e92ea5ccba29c7f07e9d8558aaa4668b63e650ccf65c` (valid), `c7c12ece22d94df9bf1aea3663ecc05a6b93af930433686e8e82a732bbf63120` (wrong-key summary) and `5f4f31b090530e0be566ef350893a0e42a73e44fb9c7e537b96434e1f1ee601f` (wrong-key app). These are independent wrong-key tests, not byte-tampering controls.

## Remaining gate

Repeat GPG verification, both negative cases, install and upgrade with the **actual selected FileCat Flatpak** and release repository on a supported stock desktop, using an ordinary account. The host bridge package, signed candidate, portal journeys, supported installed native peer and archive worker retirement are separate open J gates. This fixture does not enable the development bridge or publish an app.

The task VM's dynamic VHDX occupied 1,463,812,096 bytes before cleanup. The disposable VM, its VHDX, archive, generated keys and repository files were removed after this run; the two pre-existing WSL distributions were left intact.
