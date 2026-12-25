# FileCat on NixOS

The [public NixOS page](https://www.filecat.eu/nix/) provides the desktop flake, its launch-guard module, and instructions for running the original AppImage. The public 1.1.1 flake was installed into a fresh Nix profile, and its versioned URL resolved to the same release.

The x86_64 desktop flake extracts the FileCat AppImage, links it with NixOS libraries, and installs its desktop entry, icons, and AppStream metadata. Its NixOS module manages the shared launch guard through systemd-tmpfiles. The package keeps the native loader and its libraries within FileCat's existing worker sandbox boundary. The native package opened the desktop and rendered a PDF in the confined worker on NixOS 26.11. The module's option `programs.filecat.flatpakBridge.enable` turns on the launch service of FileCat's Flatpak ([flatpak-bridge.nix](flatpak-bridge.nix)), which releases after 1.2.0 have; [test-flatpak-bridge.nix](test-flatpak-bridge.nix) starts it in a virtual machine and takes the launch locks as an ordinary account. This service has not run on NixOS yet. The [website guide template](index.html) also covers launching the original AppImage with FUSE and `nix-ld`. The FHS environment provided by `appimage-run` failed the desktop's shared-lock check.

Run the integration checks with Nix's build sandbox enabled.

```bash
nix --extra-experimental-features 'nix-command flakes' build \
  "path:$PWD/eng/nix#checks.x86_64-linux.desktop" \
  "path:$PWD/eng/nix#checks.x86_64-linux.appimage"
```

For a release after 1.2.0, `release.json` also holds `flatpakBridgeHash`, and the flake has a third check, `flatpak-bridge`.

Generate a website deployment after the release manifests and AppImage have been verified. The builder checks the Linux asset manifest, `SHA256SUMS`, and the local AppImage before generating the web page and stable and versioned flake archives.

```bash
python3 eng/nix/build_website_flake.py \
  --version 1.1.1 --release /path/to/site/releases/1.1.1 --out /path/to/nix-deployment
python3 eng/website/upload_site.py --site /path/to/nix-deployment --allow-update-files
```

The [source package prototype](nixpkgs/README.md) covers the terminal application for Nixpkgs review.
