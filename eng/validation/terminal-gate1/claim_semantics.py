#!/usr/bin/env python3
"""Gate 1 kernel-claim semantics probe (run as root with sudo -n on the disposable Ubuntu VM).

Creates its own image file under the given work folder, attaches it as a loop device with a partition table and one
FAT partition, and checks what an O_EXCL (exclusive) open of a block device does to mounts and other claimants:
directly, and through UDisks2's Block.OpenDevice with flags O_EXCL|O_CLOEXEC. It touches only the loop device whose
backing file it created, and detaches it at the end. Output: one JSON object per line.
"""
import errno
import json
import os
import subprocess
import sys
import time

O_EXCL = 0o200
O_CLOEXEC = 0o2000000

def emit(step, **facts):
    facts["step"] = step
    print(json.dumps(facts, sort_keys=True), flush=True)

def run(args, check=False):
    p = subprocess.run(args, capture_output=True, text=True)
    if check and p.returncode != 0:
        raise SystemExit(f"{args}: {p.returncode} {p.stderr.strip()}")
    return p

def try_open(path, flags):
    try:
        fd = os.open(path, os.O_RDONLY | flags)
        return fd, None
    except OSError as e:
        return None, errno.errorcode.get(e.errno, str(e.errno))

def mount(dev, point):
    p = run(["mount", "-t", "vfat", dev, point])
    return p.returncode, p.stderr.strip()

def umount(point):
    return run(["umount", point]).returncode

def main():
    work = os.path.abspath(sys.argv[1])
    if os.geteuid() != 0:
        raise SystemExit("run as root")
    os.makedirs(work, exist_ok=True)
    image = os.path.join(work, "claim-probe.img")
    point = os.path.join(work, "mnt")
    os.makedirs(point, exist_ok=True)
    with open(image, "wb") as f:
        f.truncate(64 * 1024 * 1024)
    run(["sfdisk", "--quiet", image], check=False)
    p = subprocess.run(["sfdisk", "--quiet", image], input="label: dos\n,,c\n", capture_output=True, text=True)
    emit("sfdisk", rc=p.returncode, err=p.stderr.strip())
    loop = run(["losetup", "--find", "--show", "--partscan", image], check=True).stdout.strip()
    part = loop + "p1"
    try:
        # The loop device must be ours: its backing file is the image created above.
        back = run(["losetup", "--noheadings", "--output", "BACK-FILE", loop], check=True).stdout.strip()
        emit("attached", loop=loop, back=back, ours=(back == image))
        if back != image:
            raise SystemExit("refusing: the loop device is not backed by our image")
        for _ in range(50):
            if os.path.exists(part):
                break
            time.sleep(0.1)
        emit("partition", part=part, present=os.path.exists(part))
        p = run(["mkfs.vfat", "-n", "GATE1", part])
        emit("mkfs", rc=p.returncode)

        # 1. Exclusive claim on the whole (unmounted) disk: allowed; then no partition can be mounted.
        fd, err = try_open(loop, O_EXCL | O_CLOEXEC)
        emit("whole-excl-unmounted", ok=fd is not None, error=err)
        rc, err2 = mount(part, point)
        emit("mount-part-while-whole-claimed", rc=rc, stderr=err2)
        if rc == 0:
            umount(point)
        fd2, err3 = try_open(part, O_EXCL | O_CLOEXEC)
        emit("part-excl-while-whole-claimed", ok=fd2 is not None, error=err3)
        if fd2 is not None:
            os.close(fd2)
        fd3, err4 = try_open(loop, 0)
        emit("plain-open-while-claimed", ok=fd3 is not None, error=err4)
        if fd3 is not None:
            os.close(fd3)
        if fd is not None:
            os.close(fd)
        # 2. After the claim ends, the partition mounts again.
        rc, err2 = mount(part, point)
        emit("mount-part-after-release", rc=rc, stderr=err2)
        # 3. While a partition is mounted, neither the whole disk nor the partition can be claimed.
        fd, err = try_open(loop, O_EXCL | O_CLOEXEC)
        emit("whole-excl-while-part-mounted", ok=fd is not None, error=err)
        if fd is not None:
            os.close(fd)
        fd, err = try_open(part, O_EXCL | O_CLOEXEC)
        emit("part-excl-while-mounted", ok=fd is not None, error=err)
        if fd is not None:
            os.close(fd)
        # 4. Lazy unmount while a file is open keeps the superblock (and its claim) alive.
        held = open(os.path.join(point, "held.txt"), "w")
        run(["umount", "-l", point])
        fd, err = try_open(loop, O_EXCL | O_CLOEXEC)
        emit("whole-excl-after-lazy-umount-busy", ok=fd is not None, error=err)
        if fd is not None:
            os.close(fd)
        held.close()
        time.sleep(0.5)
        fd, err = try_open(loop, O_EXCL | O_CLOEXEC)
        emit("whole-excl-after-lazy-umount-released", ok=fd is not None, error=err)
        if fd is not None:
            os.close(fd)

        # 5. UDisks2: OpenDevice("r", {flags: O_EXCL|O_CLOEXEC}) hands over a descriptor that holds the claim.
        import gi
        gi.require_version("Gio", "2.0")
        from gi.repository import Gio, GLib
        bus = Gio.bus_get_sync(Gio.BusType.SYSTEM, None)
        name = os.path.basename(loop)
        obj = "/org/freedesktop/UDisks2/block_devices/" + name
        version = bus.call_sync("org.freedesktop.UDisks2", "/org/freedesktop/UDisks2/Manager",
            "org.freedesktop.DBus.Properties", "Get",
            GLib.Variant("(ss)", ("org.freedesktop.UDisks2.Manager", "Version")), None, 0, -1, None).unpack()[0]
        emit("udisks-version", version=version)
        def open_device(flags):
            options = {"flags": GLib.Variant("i", flags)} if flags is not None else {}
            reply, fds = bus.call_with_unix_fd_list_sync("org.freedesktop.UDisks2", obj, "org.freedesktop.UDisks2.Block",
                "OpenDevice", GLib.Variant("(sa{sv})", ("r", options)), GLib.VariantType("(h)"), 0, -1, None, None)
            return fds.steal_fds()[reply.unpack()[0]]
        try:
            ufd = open_device(O_EXCL | O_CLOEXEC)
            emit("udisks-open-excl", ok=True)
            rc, err2 = mount(part, point)
            emit("mount-part-while-udisks-claimed", rc=rc, stderr=err2)
            if rc == 0:
                umount(point)
            p = run(["udisksctl", "mount", "--no-user-interaction", "-b", part])
            emit("udisksctl-mount-while-udisks-claimed", rc=p.returncode, stderr=p.stderr.strip()[:300])
            if p.returncode == 0:
                run(["udisksctl", "unmount", "-b", part])
            try:
                again = open_device(O_EXCL | O_CLOEXEC)
                emit("udisks-second-excl", ok=True)
                os.close(again)
            except GLib.Error as e:
                emit("udisks-second-excl", ok=False, error=e.message[:300])
            os.close(ufd)
            rc, err2 = mount(part, point)
            emit("mount-part-after-udisks-release", rc=rc, stderr=err2)
            if rc == 0:
                # 6. UDisks refuses an exclusive open while the partition is mounted.
                try:
                    bad = open_device(O_EXCL | O_CLOEXEC)
                    emit("udisks-excl-while-mounted", ok=True)
                    os.close(bad)
                except GLib.Error as e:
                    emit("udisks-excl-while-mounted", ok=False, error=e.message[:300], domain=e.domain, code=e.code)
                umount(point)
        except GLib.Error as e:
            emit("udisks-error", error=e.message[:300])
    finally:
        run(["umount", point])
        run(["losetup", "-d", loop])
        emit("detached", loop=loop)
        os.remove(image)
        os.rmdir(point)

if __name__ == "__main__":
    main()
