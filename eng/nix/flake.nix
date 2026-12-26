{
  description = "FileCat for NixOS and other x86_64 Linux systems";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-26.11";

  outputs = { self, nixpkgs }:
    let
      system = "x86_64-linux";
      pkgs = import nixpkgs { inherit system; };
      releaseInfo = builtins.fromJSON (builtins.readFile ./release.json);
      filecat = pkgs.callPackage ./appimage.nix { };
      # Releases after 1.2.0 have the launch service of FileCat's Flatpak.
      hasFlatpakBridge = releaseInfo ? flatpakBridgeHash;
      filecat-flatpak-bridge = pkgs.callPackage ./flatpak-bridge.nix { };
      nixosTest = import ./test.nix {
        inherit filecat pkgs;
        module = self.nixosModules.default;
      };
    in
    {
      packages.${system} = {
        inherit filecat;
        default = filecat;
      } // pkgs.lib.optionalAttrs hasFlatpakBridge { inherit filecat-flatpak-bridge; };
      nixosModules.default = import ./module.nix;
      checks.${system} = {
        desktop = nixosTest { };
        appimage = nixosTest { directAppImage = true; };
      } // pkgs.lib.optionalAttrs hasFlatpakBridge {
        flatpak-bridge = import ./test-flatpak-bridge.nix {
          inherit pkgs;
          module = self.nixosModules.default;
        };
      };
    };
}
