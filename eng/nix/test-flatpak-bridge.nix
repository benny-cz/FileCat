# The launch service alone, as a machine with FileCat's Flatpak has it: an ordinary account gets its locks, root does not.
{ module, pkgs }:

let
  client = pkgs.writeText "filecat-launch-lock-client.py" ''
    import array
    import fcntl
    import socket
    import sys

    peer = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
    peer.settimeout(15)
    peer.connect("/run/filecat/bridge-v1.sock")


    def lock(how):
        data, control, _, _ = peer.recvmsg(1, socket.CMSG_SPACE(4))
        assert data == b"F" and len(control) == 1, (data, control)
        descriptor = array.array("i", control[0][2])[0]
        fcntl.flock(descriptor, how | fcntl.LOCK_NB)
        return descriptor


    peer.sendall(b"B\x01")
    if sys.argv[1:] == ["refused"]:
        assert peer.recv(1) == b"D"
        sys.exit()
    machine = lock(fcntl.LOCK_SH)
    peer.sendall(b"L")
    assert peer.recv(1) == b"G"
    account = lock(fcntl.LOCK_EX)
    peer.sendall(b"A")
    assert peer.recv(1) == b"S"
    print("started")
  '';
  runClient = "${pkgs.python3.interpreter} ${client}";
in
pkgs.testers.runNixOSTest {
  name = "filecat-nixos-flatpak-bridge";
  requiredFeatures.kvm = false;

  nodes.machine = {
    imports = [ module ];
    programs.filecat.flatpakBridge.enable = true;
    users.users.filecatqa = {
      isNormalUser = true;
      uid = 1000;
    };
  };

  testScript = ''
    machine.start()
    machine.wait_for_unit("sockets.target")
    machine.succeed("systemctl is-active filecat-account-bridge.socket")
    machine.succeed("test $(stat -c '%u:%a' /run/filecat/bridge-v1.sock) = 0:666")
    machine.fail("systemctl is-active filecat-account-bridge.service")
    machine.succeed("install -d -m0700 -o filecatqa -g users /run/user/1000")
    assert machine.succeed("runuser -u filecatqa -- ${runClient}").strip() == "started"
    machine.succeed("${runClient} refused")
    for lock in ["admission", "active"]:
        machine.succeed(f"test $(stat -c '%u:%g:%a' /run/lock/filecat-launch-v1.{lock}) = 0:0:644")
    machine.succeed("systemd-analyze verify --man=no filecat-account-bridge.socket filecat-account-bridge.service")
    machine.fail("command -v filecat")
  '';
}
