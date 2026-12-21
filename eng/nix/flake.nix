{
  description = "FileCat for NixOS and other x86_64 Linux systems";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-26.11";

  outputs = { self, nixpkgs }:
    let
      system = "x86_64-linux";
      pkgs = import nixpkgs { inherit system; };
      filecat = pkgs.callPackage ./appimage.nix { };
      nixosTest = import ./test.nix {
        inherit filecat pkgs;
        module = self.nixosModules.default;
      };
    in
    {
      packages.${system} = {
        inherit filecat;
        default = filecat;
      };
      nixosModules.default = import ./module.nix;
      checks.${system} = {
        desktop = nixosTest { };
        appimage = nixosTest { directAppImage = true; };
      };
    };
}
