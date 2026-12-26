"""Tests of what filecat-account-bridge.py takes for a FileCat, and of its limits. They need Linux, but not root.

Run with: python3 -B -m unittest discover -s eng/flatpak-bridge -p "test_*.py"
"""

import contextlib
import importlib.util
import io
import itertools
import os
from pathlib import Path
import socket
import struct
import tempfile
import threading
import time
import unittest
from unittest import mock

SPEC = importlib.util.spec_from_file_location("bridge", Path(__file__).resolve().parent / "filecat-account-bridge.py")
bridge = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(bridge)

LOAD, EXECUTE, WRITE, READ = 1, 1, 2, 4
CODE_AND_DATA = (LOAD, READ | EXECUTE, 0x1000, 0x800), (LOAD, READ | WRITE, 0x2000, 0x400)


def elf(size: int, *segments: tuple[int, int, int, int]) -> bytearray:
    """A 64-bit little-endian ELF image of this size with program headers of (type, flags, offset, length)."""
    image = bytearray(size)
    image[:7] = b"\x7fELF\x02\x01\x01"
    struct.pack_into("<q", image, 0x20, 64)
    struct.pack_into("<HH", image, 0x36, 56, len(segments))
    for index, (kind, flags, offset, length) in enumerate(segments):
        struct.pack_into("<IIqqqqq", image, 64 + index * 56, kind, flags, offset, 0, 0, length, length)
    return image


def with_bytes(image: bytes, offset: int, data: bytes) -> bytearray:
    changed = bytearray(image)
    changed[offset:offset + len(data)] = data
    return changed


class ImageTests(unittest.TestCase):
    """The cases of FileCatProcessImageTests.cs: both sides have to call the same programs FileCat."""

    def judge(self, image: bytes, size: int | None = None) -> bool | None:
        """What the service says of a file with this start and, where a size is given, zeros up to it."""
        with tempfile.TemporaryFile() as file:
            file.write(image)
            file.flush()
            if size is not None:
                file.truncate(size)
            return bridge.apphost_binding(file.fileno(), time.monotonic() + 60)

    def test_a_binding_counts_only_in_a_writable_loaded_segment(self):
        image = elf(0x4000, *CODE_AND_DATA)
        self.assertIs(self.judge(image), False)
        for binding in (b"\0FileCat.dll\0", b"/filecat-tui.dll\0", b"\\FileCat.dll\0"):
            self.assertIs(self.judge(with_bytes(image, 0x2100, binding)), True, binding)
        self.assertIs(self.judge(with_bytes(image, 0x2100, b"\0NotFileCat.dll\0")), False)
        # At the very start of the segment, whatever precedes it in the file.
        self.assertIs(self.judge(with_bytes(image, 0x1fff, b"xFileCat.dll\0")), True)
        # In code, and in what follows the loaded image: an AppImage has its files there.
        for outside in (0x1100, 0x3000):
            other = with_bytes(image, outside, b"\0\0FileCat.dll\0")
            self.assertIs(self.judge(other), False, hex(outside))
            # The whole file is searched where it is no such program.
            other[0] = 0
            self.assertIs(self.judge(other), True, hex(outside))

    def test_a_malformed_image_or_another_format_is_searched_whole(self):
        self.assertIs(self.judge(b"#!/bin/sh\n"), False)
        self.assertIs(self.judge(b"#!/bin/sh\nexec x/FileCat.dll\0"), True)
        cut = with_bytes(elf(0x3000, (LOAD, READ | WRITE, 0x2000, 0x2000)), 0x2800, b"\0FileCat.dll\0")
        self.assertIs(self.judge(cut), True, "a writable segment past the end of the file")
        table = with_bytes(elf(0x1000, (LOAD, READ | WRITE, 0x800, 0x100)), 0xc00, b"\0FileCat.dll\0")
        self.assertIs(self.judge(table), False)
        self.assertIs(self.judge(with_bytes(table, 0x20, struct.pack("<q", 0x2000))), True, "headers past the end of the file")
        self.assertIs(self.judge(with_bytes(table, 4, b"\x01")), True, "a 32-bit program")

    def test_a_program_larger_than_the_whole_file_limit_is_still_judged(self):
        image, large = elf(0x4000, *CODE_AND_DATA), bridge.IMAGE_LIMIT + 1
        self.assertIs(self.judge(image, large), False)
        self.assertIs(self.judge(with_bytes(image, 0x2100, b"\0FileCat.dll\0"), large), True)
        self.assertIsNone(self.judge(with_bytes(image, 0, b"\0"), large))

    def test_writable_segments_past_the_limit_together_are_not_read(self):
        # A crafted program could name the same bytes hundreds of times.
        half = bridge.SEGMENT_LIMIT // 2 + 1
        once = elf(0x1000, (LOAD, READ | WRITE, 0x1000, half))
        twice = elf(0x1000, *[(LOAD, READ | WRITE, 0x1000, half)] * 2)
        with tempfile.TemporaryFile() as file:
            for image, segments in ((once, [(0x1000, half)]), (twice, None)):
                file.seek(0)
                file.write(image)
                file.truncate(0x1000 + half)
                file.flush()
                self.assertEqual(bridge.writable_segments(file.fileno(), 0x1000 + half), segments)

    def test_a_binding_across_two_blocks_is_found(self):
        size = bridge.IMAGE_BLOCK + 0x1000
        image = elf(0x1000 + size, (LOAD, READ | WRITE, 0x1000, size))
        for start in (bridge.IMAGE_BLOCK - 5, bridge.IMAGE_BLOCK, bridge.IMAGE_BLOCK - 13):
            self.assertIs(self.judge(with_bytes(image, 0x1000 + start, b"\0filecat-tui.dll\0")), True, start)

    def test_a_search_ends_at_its_deadline(self):
        with tempfile.TemporaryFile() as file:
            file.write(b"#!/bin/sh\n")
            file.flush()
            with self.assertRaisesRegex(bridge.Refusal, "time budget"):
                bridge.apphost_binding(file.fileno(), time.monotonic() - 1)


class PlacesTests(unittest.TestCase):
    """Room for requests, and for looks at the other processes."""

    def test_an_account_and_all_together_have_a_limit(self):
        places = bridge.Places(3, 2)
        self.assertEqual([places.enter(uid) for uid in (1, 1, 1, 2, 3)], [True, True, False, True, False])
        places.leave(1)
        self.assertEqual([places.enter(uid) for uid in (3, 1)], [True, False])

    def test_who_finds_no_room_waits_for_it(self):
        places = bridge.Places(2, 1)
        self.assertTrue(places.enter(1))
        self.assertFalse(places.enter(1, 0.1))
        threading.Timer(0.2, places.leave, [1]).start()
        self.assertTrue(places.enter(1, 60))


class AnswerTests(unittest.TestCase):
    def test_a_request_keeps_its_place_until_its_answers_are_read_or_its_client_is_gone(self):
        # A descriptor on its way counts against root. A client that read none could have left so many that the service
        # could send nobody another.
        def send_one_and_refuse(connection, *_):
            with open(os.devnull) as file:
                bridge.send_file(connection, file.fileno())
            raise bridge.Refusal("The client does not go on.")

        for end in ("reads", "closes", "closes, but has sent its own end of the connection"):
            service, client = socket.socketpair()
            places = bridge.Places(1, 1)
            with self.subTest(end), client, contextlib.redirect_stderr(io.StringIO()), \
                    mock.patch.object(bridge, "REQUESTS", places), \
                    mock.patch.object(bridge, "peer_of", return_value=(1, 1000, 1000)), \
                    mock.patch.object(bridge, "serve_peer", side_effect=send_one_and_refuse):
                if "sent" in end:
                    socket.send_fds(client, [b"L"], [client.fileno()])
                bridge.serve_apart(service, "", "")
                self.assertEqual(client.recv(1, socket.MSG_PEEK), b"F")  # It has been sent.
                client.shutdown(socket.SHUT_RDWR)  # What was sent can still be read.
                self.assertFalse(places.enter(1000, 0.3))
                if end == "reads":
                    (descriptor,) = socket.recv_fds(client, 1, 1)[1]
                    os.close(descriptor)
                    while client.recv(16):
                        pass
                else:
                    client.close()
                self.assertTrue(places.enter(1000, 60))

    def test_a_refusal_alone_keeps_no_place(self):
        # A client that says nothing and reads nothing would have kept it for as long as it stayed connected.
        service, client = socket.socketpair()
        places = bridge.Places(1, 1)
        with client, contextlib.redirect_stderr(io.StringIO()), mock.patch.object(bridge, "REQUESTS", places), \
                mock.patch.object(bridge, "peer_of", return_value=(1, 1000, 1000)), \
                mock.patch.object(bridge, "serve_peer", side_effect=bridge.Refusal("The client says nothing.")):
            bridge.serve_apart(service, "", "")
            self.assertTrue(places.enter(1000, 60))
            self.assertEqual(client.recv(16), bytes((ord("D"), bridge.Reason.FAILED, 1, 1)))


class LockFileTests(unittest.TestCase):
    def test_what_the_account_renames_meanwhile_leaves_no_descriptor_open(self):
        # It can do so in a loop. Each time it won, a descriptor stayed open, until the service had none left and ended.
        uid = os.getuid()
        folder = f"{uid}/{bridge.ACCOUNT_DIRECTORY}"
        for turn, renamed in enumerate((str(uid), folder, f"{folder}/{bridge.ACCOUNT}")):
            with self.subTest(renamed), tempfile.TemporaryDirectory() as root:
                os.mkdir(os.path.join(root, str(uid)), 0o700)
                users, looks = os.open(root, bridge.OPEN_DIRECTORY), itertools.count()

                def rename_before_the_look_at_the_name(_):
                    if next(looks) == turn:
                        os.rename(os.path.join(root, renamed), os.path.join(root, "away"))
                    return True

                try:
                    before = len(os.listdir("/proc/self/fd"))
                    with mock.patch.object(bridge, "tmpfs", side_effect=rename_before_the_look_at_the_name), \
                            self.assertRaises(FileNotFoundError):
                        bridge.account_file(users, uid)
                    self.assertEqual(len(os.listdir("/proc/self/fd")), before)
                finally:
                    os.close(users)


class CensusTests(unittest.TestCase):
    """FileCat 40 asks; 50 is another one, with a helper 51, beside a shell 30."""

    PROCESSES = {30: (1, "bash", False), 40: (30, "FileCat", True), 50: (30, "FileCat", True), 51: (50, "FileCat", True)}

    def test_a_FileCat_needs_the_lock_itself_or_from_a_parent(self):
        self.assertIsNone(bridge.unguarded_match(self.PROCESSES, {40, 50}))
        self.assertEqual(bridge.unguarded_match(self.PROCESSES, {40}), (50, "FileCat"))
        self.assertEqual(bridge.unguarded_match(self.PROCESSES, {40, 51}), (50, "FileCat"))

    def test_a_FileCat_that_takes_its_lock_a_little_later_is_waited_for(self):
        looks = [{40}, {40}, {40, 50}]
        with mock.patch.object(bridge, "lock_holders", side_effect=looks) as holders, \
                mock.patch.object(bridge, "host_processes", return_value=self.PROCESSES):
            self.assertIsNone(bridge.unguarded_filecat(-1, 40, 1000))
        self.assertEqual(holders.call_count, len(looks))

    def test_a_FileCat_that_never_takes_a_lock_refuses_the_start(self):
        with mock.patch.object(bridge, "lock_holders", return_value={40}) as holders, \
                mock.patch.object(bridge, "host_processes", return_value=self.PROCESSES), \
                mock.patch.object(bridge, "CENSUS_GRACE", 0.25):
            self.assertEqual(bridge.unguarded_filecat(-1, 40, 1000), (50, "FileCat"))
        self.assertGreater(holders.call_count, 1)

    def test_a_slow_first_look_leaves_the_other_FileCat_its_time(self):
        # The look that refuses begins only when that time is over.
        begun = []

        def look(*_):
            begun.append(time.monotonic())
            if len(begun) == 1:
                time.sleep(0.3)
            return {40}

        with mock.patch.object(bridge, "lock_holders", side_effect=look), \
                mock.patch.object(bridge, "host_processes", return_value=self.PROCESSES), \
                mock.patch.object(bridge, "CENSUS_GRACE", 0.25):
            self.assertEqual(bridge.unguarded_filecat(-1, 40, 1000), (50, "FileCat"))
        self.assertGreaterEqual(begun[-1] - begun[0], 0.3 + 0.25)

    def test_each_look_takes_a_turn_and_gives_it_back(self):
        looks = bridge.Places(1, 1)

        def someone_else_looks(_):
            self.assertTrue(looks.enter(2000))
            looks.leave(2000)

        with mock.patch.object(bridge, "LOOKS", looks), mock.patch.object(bridge.time, "sleep", side_effect=someone_else_looks) as sleep, \
                mock.patch.object(bridge, "host_processes", return_value=self.PROCESSES):
            with mock.patch.object(bridge, "lock_holders", side_effect=[{40}, {40, 50}]):
                self.assertIsNone(bridge.unguarded_filecat(-1, 40, 1000))
            sleep.assert_called_once()
            with mock.patch.object(bridge, "lock_holders", side_effect=OSError), self.assertRaises(OSError):
                bridge.unguarded_filecat(-1, 40, 1000)
            self.assertTrue(looks.enter(2000))
            # No turn comes: refused without a look.
            with mock.patch.object(bridge, "TURN_TIME", 0.2), mock.patch.object(bridge, "lock_holders") as holders, \
                    self.assertRaises(bridge.Refusal) as refusal:
                bridge.unguarded_filecat(-1, 40, 1000)
            holders.assert_not_called()
            self.assertEqual(refusal.exception.reason, bridge.Reason.CROWDED)

    def test_what_was_found_is_no_answer_before_its_grace_is_over(self):
        # 50 may have its lock by now. And no look begins late: the client waits 20 seconds, 12 for turns and 5 for a look.
        with mock.patch.object(bridge, "lock_holders", return_value={40}) as holders, \
                mock.patch.object(bridge, "host_processes", return_value=self.PROCESSES):
            with mock.patch.object(bridge, "TURN_TIME", 0.05), self.assertRaises(bridge.Refusal) as late:
                bridge.unguarded_filecat(-1, 40, 1000)
            holders.assert_called_once()
            self.assertIn("process 50 (FileCat)", str(late.exception))  # For the journal.
            # The same when others have every turn that is left.
            looks = bridge.Places(1, 1)
            with mock.patch.object(bridge, "TURN_TIME", 0.3), mock.patch.object(bridge, "LOOKS", looks), \
                    mock.patch.object(bridge.time, "sleep", side_effect=lambda _: looks.enter(2000)), \
                    self.assertRaises(bridge.Refusal) as taken:
                bridge.unguarded_filecat(-1, 40, 1000)
            self.assertEqual([late.exception.reason, taken.exception.reason], [bridge.Reason.CROWDED] * 2)

    def test_a_list_of_processes_without_the_one_that_asks_is_no_list(self):
        # /proc shows this test's own processes at least: with an account that has none here, no program is opened.
        parent = os.getppid()
        self.assertIn(parent, bridge.host_processes(time.monotonic() + 60, parent, -1, {}))
        with self.assertRaisesRegex(bridge.Refusal, "hidepid"):
            bridge.host_processes(time.monotonic() + 60, 2 ** 31 - 1, -1, {})


if __name__ == "__main__":
    unittest.main()
