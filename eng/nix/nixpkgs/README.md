# filecat-tui for Nixpkgs

This package builds the FileCat 1.2.0 terminal application from the source archive on FileCat.eu. It uses `buildDotnetModule`, the Nixpkgs .NET runtime, and the NuGet archive hashes in `deps.json`. The build targets x86_64 Linux. The installed files include the compatible `filecat-tui` apphost, manual page, launch-guard tmpfiles rule, and dependency notices.

## Runtime and source inputs

The recipe requires .NET Runtime 10.0.16 or later. It built with the Nix sandbox enabled against Nixpkgs revision `46f08df550251a3c0ba75ddf2e75eef73ca147de`, using its SDK 10.0.405 and Runtime 10.0.16. The published terminal lock lists the same 38 package versions as `deps.json`. The vendored SSH.NET build still warns that its `Microsoft.Extensions.Logging.Abstractions` dependency resolved to 11.0.0.

A fresh NixOS test VM verified the installed manual page, notices, and tmpfiles rule. In a regular user session, the wrapper reported 1.2.0, used the pinned runtime, held the machine launch guard until exit, and performed a reviewed copy with matching bytes.

Build the package from the repository root with a suitably updated Nixpkgs checkout.

```bash
nix-build --expr 'let pkgs = import /path/to/nixpkgs {}; in pkgs.callPackage ./eng/nix/nixpkgs {}'
./result/bin/filecat-tui --version
```

For upstream review, place `default.nix` as `pkgs/by-name/fi/filecat-tui/package.nix` and copy `deps.json` alongside it. Confirm the public archive hash and review the dependency license metadata. On NixOS, add the package to `systemd.tmpfiles.packages` and run the installed application from a regular login session with its private `/run/user/<uid>` directory.

## Desktop dependencies

The checked Nixpkgs revision packages Avalonia 11.3.13 and builds PDFium 158.0.8110.1 from source. The [desktop trial recipe](desktop.nix) builds FileCat with the exact hash-pinned Avalonia 12.1.4 NuGet packages and its original PDFium 147.0.7690 dependency. The resulting app reported version 1.1.1 as an ordinary user. A desktop source submission still needs worker qualification for its framework-dependent runtime and compatibility checks before switching to the archive's PDFium library.

The derivation and qualification work used AI assistance. An accountable contributor must review the package and its verification before submission and write the submission prose themselves. Nixpkgs documents its contribution policy and a Discourse route for patches from contributors without a GitHub account.

[Nixpkgs contribution policy](https://github.com/NixOS/nixpkgs/blob/master/CONTRIBUTING.md#automationai-policy) · [Discourse Patches category](https://discourse.nixos.org/t/about-the-patches-category/477)
