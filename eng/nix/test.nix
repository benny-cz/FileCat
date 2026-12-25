{ filecat, module, pkgs }:
{ directAppImage ? false }:

let
  version = (builtins.fromJSON (builtins.readFile ./release.json)).version;
  desktopCheck = pkgs.writeShellScript "filecat-desktop-check" ''
    set -eu
    fixture=$(mktemp -d)
    "$@" > "$fixture/application.log" 2>&1 &
    pid=$!
    trap 'kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; rm -rf "$fixture"' EXIT
    for attempt in {1..60}; do
      if xwininfo -root -tree | grep -q '"FileCat'; then
        if flock -xn 9 9</run/lock/filecat-launch-v1.active; then
          echo 'The FileCat window appeared without its shared machine lock.' >&2
          exit 1
        fi
        test -d "$HOME/.config/FileCat"
        exit 0
      fi
      kill -0 "$pid" 2>/dev/null || break
      sleep 1
    done
    cat "$fixture/application.log" >&2
    exit 1
  '';
in
pkgs.testers.runNixOSTest {
  name = if directAppImage then "filecat-nixos-appimage" else "filecat-nixos-desktop";
  requiredFeatures.kvm = false;

  nodes.machine = { pkgs, ... }: {
    imports = [ module ];
    programs.filecat = {
      enable = true;
      package = filecat;
    };
    users.users.filecatqa = {
      isNormalUser = true;
      uid = 1000;
    };
    programs.fuse.enable = directAppImage;
    programs.nix-ld = {
      enable = directAppImage;
      libraries = with pkgs; [
        dbus fontconfig fuse3 glib gtk3 icu krb5 libGL libice libsecret libsm libx11 libxcursor libxi libxrandr
        lttng-ust_2_12 webkitgtk_4_1
      ];
    };
    environment.systemPackages = with pkgs; [
      dbus
      util-linux
      xvfb-run
      xwininfo
    ];
    virtualisation.memorySize = 3072;
    virtualisation.cores = 2;
  };

  testScript = ''
    machine.start()
    machine.wait_for_unit("multi-user.target")
    machine.wait_for_unit("systemd-tmpfiles-setup.service")
    machine.succeed("test $(stat -fc '%T' /run/lock) = tmpfs")
    for lock in ["admission", "active"]:
        machine.succeed(f"test $(stat -c '%u:%g:%a' /run/lock/filecat-launch-v1.{lock}) = 0:0:644")
    machine.succeed("install -d -m0700 -o filecatqa -g users /run/user/1000")
    environment = "XDG_RUNTIME_DIR=/run/user/1000"
  '' + (if directAppImage then ''
    launcher = "/var/tmp/FileCat.AppImage"
    machine.succeed(f"install -m0555 ${filecat.image} {launcher}")
    environment += " FUSERMOUNT_PROG=/run/wrappers/bin/fusermount3"
    environment += " NIX_LD=/run/current-system/sw/share/nix-ld/lib/ld.so"
    environment += " NIX_LD_LIBRARY_PATH=/run/current-system/sw/share/nix-ld/lib"
  '' else ''
    launcher = "filecat"
    machine.succeed("grep -Fx 'Exec=filecat %F' /run/current-system/sw/share/applications/filecat.desktop")
    import base64

    page = b"0 0 128 96 re f\n"
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 128 96] /Resources << >> /Contents 4 0 R >>",
        f"<< /Length {len(page)} >>\nstream\n".encode() + page + b"endstream",
    ]
    fixture = bytearray(b"%PDF-1.4\n")
    offsets = []
    for index, obj in enumerate(objects, 1):
        offsets.append(len(fixture))
        fixture.extend(f"{index} 0 obj\n".encode() + obj + b"\nendobj\n")
    xref_offset = len(fixture)
    fixture.extend(b"xref\n0 5\n0000000000 65535 f \n")
    for offset in offsets:
        fixture.extend(f"{offset:010d} 00000 n \n".encode())
    fixture.extend(f"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xref_offset}\n%%EOF\n".encode())
    encoded = base64.b64encode(fixture).decode()
    machine.succeed(f"printf %s {encoded} | base64 -d > /tmp/filecat-fixture.pdf")
    worker = "${filecat}/lib/filecat/FileCat"
    machine.succeed(f"runuser -u filecatqa -- {worker} --picture-sandbox {worker} --picture-worker 128 pdf 0 < /tmp/filecat-fixture.pdf > /tmp/filecat-picture.out")
    machine.succeed("test $(head -c4 /tmp/filecat-picture.out) = FCPX")
    machine.succeed("set -- $(od -An -j4 -N8 -tu4 /tmp/filecat-picture.out); test \"$*\" = '128 96'")
    # The confined archive worker reads the whole bundle within 256 MiB (LinuxArchiveIsolation.ReadableAssetMaximum).
    machine.succeed("test $(du -sb ${filecat}/lib/filecat | cut -f1) -le 268435456")
  '') + ''
    output = machine.succeed(f"runuser -u filecatqa -- env {environment} {launcher} --version")
    assert "FileCat ${version}" in output.splitlines(), output
    machine.succeed(f"runuser -u filecatqa -- env {environment} xvfb-run -a dbus-run-session -- ${desktopCheck} {launcher}")
  '';
}
