{ config, lib, pkgs, ... }:

let
  cfg = config.programs.filecat;
in
{
  options.programs.filecat = {
    enable = lib.mkEnableOption "FileCat and its shared machine launch guard";
    package = lib.mkOption {
      type = lib.types.package;
      default = pkgs.callPackage ./appimage.nix { };
      description = "The FileCat package added to the system profile.";
    };
    flatpakBridge = {
      enable = lib.mkEnableOption "the launch service that FileCat's Flatpak needs, which this module's package does not";
      package = lib.mkOption {
        type = lib.types.package;
        default = pkgs.callPackage ./flatpak-bridge.nix { };
        description = "The package with the launch service of FileCat's Flatpak.";
      };
    };
  };

  config = lib.mkMerge [
    (lib.mkIf cfg.enable {
      environment.systemPackages = [ cfg.package ];
      systemd.tmpfiles.rules = [
        "f /run/lock/filecat-launch-v1.admission 0644 root root -"
        "f /run/lock/filecat-launch-v1.active 0644 root root -"
      ];
    })
    (lib.mkIf cfg.flatpakBridge.enable {
      systemd.packages = [ cfg.flatpakBridge.package ];
      systemd.sockets.filecat-account-bridge.wantedBy = [ "sockets.target" ];
    })
  ];
}
