# Building FileCat from source

This guide is for contributors and local development. The [README](../README.md)
has the short start and product overview. A local package is not an official,
signed or release-qualified artifact.

## Start with the pinned SDK

Install the .NET SDK selected by [`global.json`](../global.json). No paid
component or account is required for the ordinary source build.

On Windows, also install the Visual Studio C++ build tools with the Windows
SDK (the free Build Tools are enough). Windows builds compile two small native
programs with them: the administrator helper's entry point and
`FileCat.AdminLauncher.exe`, through which FileCat opens its administrator
window. A development build can skip the launcher with
`-p:FileCatBuildAdministratorLauncher=false`; its administrator window then
refuses to open. A Windows publish always includes it.

```sh
dotnet build FileCat.slnx
dotnet test FileCat.slnx
dotnet run --project src/FileCat.App
```

Pass a folder after `--`, or use `--left PATH --right PATH`. `--profile NAME`
chooses an independent saved profile. `--data FOLDER` keeps FileCat's saved
state, logs, journals, caches and managed scratch in that folder. Unix runtime
temporary files are separate unless `TMPDIR` is set before launch; some .NET
instance-lock files still use `/tmp`. For recovery from a source disk, place
`--data` on another disk and follow the write-location check before scanning.

## Make local packages

The package scripts write beneath `artifacts/` by default. Use a distinct
local version for experiments so the output cannot be confused with the
official preview or a future candidate.

| Host | Command | Output |
|---|---|---|
| Windows, PowerShell 7 | `pwsh ./eng/publish.ps1 -Version 1.0.0-local.1 -Runtime win-x64` | Self-contained payload, portable and framework-dependent ZIPs, and their SPDX 2.3 SBOMs |
| Ubuntu x64 | `./eng/package-linux.sh 1.0.0-local.1 linux-x64` | `.tar.gz`, `.deb`, AppImage, AppImage runtime source bundle, and SBOMs |
| Ubuntu arm64 (or x64 with `qemu-user-static`) | `./eng/package-linux.sh 1.0.0-local.1 linux-arm64` | The same for arm64, with the aarch64 AppImage |
| Ubuntu x64 | `./eng/flatpak/build.sh 1.0.0-local.1 artifacts` | The [Flatpak](../eng/flatpak/README.md) (unsigned) and its SBOM |
| Apple silicon Mac | `./eng/package-macos.sh 1.0.0-local.1` | Ad-hoc-signed `.app` ZIP and SBOM |

Linux packaging also needs `appstreamcli` (`sudo apt install appstream` on
Ubuntu/Debian). The script validates the shared
[AppStream metadata](../eng/linux/io.github.benny_cz.FileCat.metainfo.xml)
offline before packaging it in the `.deb` and AppImage. Its texts, the menu
entry's and those of the installers and the native programs are messages in
`eng/localization/messages`; the localization tool, which the build makes,
writes the files that the packages hold. The metadata's Ubuntu screenshot
is a development-source render, as recorded in the
[capture notes](screenshots/CAPTURE-2026-10-29.md), not an installed-package check.

The Windows per-machine installer is assembled from a verified published
payload, and from the texts that the publish writes beside it
(`artifacts/publish/setup-text-desktop`), with the pinned Inno Setup compiler
through [`eng/Compile-WindowsInstaller.ps1`](../eng/Compile-WindowsInstaller.ps1).
Its recipe is [`eng/installer/FileCat.iss`](../eng/installer/FileCat.iss).
Every full CI run compiles both architectures' installers. It keeps the x64
one, unsigned and versioned 0.0.0, for a week as the `windows-x64-test-setup`
artifact, so an installer change can be tried on a test machine before a
candidate is tagged.
Official packaging also records the outer asset hashes in a platform manifest;
the SBOMs enumerate the bytes inside each distinct payload and their reviewed
NuGet/runtime identities.

The portable Windows ZIP includes `FileCat.portable`: state goes in `Data/`
beside the executable. The framework-dependent ZIP requires the .NET 10
Runtime (`Microsoft.NETCore.App`) for its architecture and contains no
administrator helper. Installed builds have the separately qualified helper
route.

## Update dependencies deliberately

Normal builds and publishes restore from the tracked `packages.lock.json`
files in locked mode. A missing lock, changed request or changed package
content fails. To update dependencies, edit
[`Directory.Packages.props`](../Directory.Packages.props), regenerate every
tracked project lock, and review the complete diff:

```powershell
git ls-files '*.csproj' | ForEach-Object {
    dotnet restore $_ --force-evaluate -p:FileCatUpdateDependencyLocks=true
    if ($LASTEXITCODE -ne 0) { throw "Dependency update failed: $_" }
}
```

For a separate RID restore, use
`dotnet restore -p:RuntimeIdentifier=win-x64`. `restore --runtime`
narrows the declared multi-RID graph and is rejected. The Linux ARM64 graph
serves the arm64 packages, which the release pipeline builds and checks on an
arm64 runner.

Packaging checks the frozen notice snapshot in
[`licenses/dependencies/index.json`](../licenses/dependencies/index.json)
against the App lock and published runtime version before copying full texts.
When changing packages or the SDK, update that snapshot from verified source
bytes and resolve its recorded provenance gaps.

The AppImages embed the reviewed runtimes in
[`eng/linux/appimage-runtime`](../eng/linux/appimage-runtime) without
downloading another: `runtime-x86_64`, upstream's build, and `runtime-aarch64`,
FileCat's own build of the same sources (its log is in the source bundle).
Packaging checks the pin and the notice snapshot,
[`licenses/appimage-runtime/index.json`](../licenses/appimage-runtime/index.json)
or [`licenses/appimage-runtime-aarch64/index.json`](../licenses/appimage-runtime-aarch64/index.json),
copies the wrapper notices, verifies that the AppImage starts with the pinned
runtime and writes the corresponding source bundle
`FileCat-<version>-<rid>-appimage-runtime-source.tar.gz` (the same bytes for
both RIDs; its `rebuild.sh --arch aarch64` rebuilds the aarch64 runtime).
`APPIMAGE_RUNTIME` may only select another copy of the same bytes. Update the
runtime, pins, source bundle and notice snapshot together.

The [release dashboard](release/1.0.0/FILECAT_1_0_RELEASE_EXECUTION_REPORT.md)
is the source for candidate qualification and remaining publication gates.
