#!/usr/bin/env python3
"""relay.py <log> <as-is|implicit> <program> <argument>...

A pseudo-terminal of its own between the terminal and the program. Everything passes through; the log keeps what the program
wrote and every size, with the time. "implicit" is the control: where the program asks the terminal to leave the cells as they
are, the terminal is told to put them in order itself.
"""
import base64
import fcntl
import json
import os
import select
import signal
import struct
import subprocess
import sys
import termios
import time
import tty

EXPLICIT, IMPLICIT = b"\x1b[8l", b"\x1b[8h"
log = open(sys.argv[1], "w", buffering=1)
turned = sys.argv[2] == "implicit"


def note(**what):
    log.write(json.dumps({"t": time.time(), **what}) + "\n")


master, slave = os.openpty()


def resize(*_):
    rows, columns, _, _ = struct.unpack("HHHH", fcntl.ioctl(0, termios.TIOCGWINSZ, b"\0" * 8))
    note(size=[rows, columns])
    fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack("HHHH", rows, columns, 0, 0))


resize()
child = subprocess.Popen(sys.argv[3:], stdin=slave, stdout=slave, stderr=slave, start_new_session=True,
                         preexec_fn=lambda: fcntl.ioctl(0, termios.TIOCSCTTY, 0))
os.close(slave)
signal.signal(signal.SIGWINCH, resize)
before = termios.tcgetattr(0)
tty.setraw(0)
try:
    while True:
        ready, _, _ = select.select([0, master], [], [])
        if master in ready:
            try:
                data = os.read(master, 65536)
            except OSError:
                break
            if not data:
                break
            note(out=base64.b64encode(data).decode())
            os.write(1, data.replace(EXPLICIT, IMPLICIT) if turned else data)
        if 0 in ready:
            data = os.read(0, 4096)
            if not data:
                break
            os.write(master, data)
finally:
    termios.tcsetattr(0, termios.TCSADRAIN, before)
note(end=child.wait())
