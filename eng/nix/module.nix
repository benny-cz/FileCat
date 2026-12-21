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
  };

  config = lib.mkIf cfg.enable {
    environment.systemPackages = [ cfg.package ];
    systemd.tmpfiles.rules = [
      "f /run/lock/filecat-launch-v1.admission 0644 root root -"
      "f /run/lock/filecat-launch-v1.active 0644 root root -"
    ];
  };
}
