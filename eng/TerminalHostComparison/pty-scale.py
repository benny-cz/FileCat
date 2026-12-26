#!/usr/bin/env python3
"""Exercise two forced-spill private terminal panels on a Linux PTY.

Run with the test-only FileCat.Terminal.PrivateHost, paramiko and pyte. The
fixture and all generated listing names are disposable; generated names do not
exist on disk, so a transfer review must refuse admission without a journal.
"""
import argparse
import json
import math
from pathlib import Path
import runpy
import subprocess
import tempfile
import threading
import time

import paramiko

helpers = runpy.run_path(str(Path(__file__).with_name("pty-copy.py")))
SshPty = helpers["SshPty"]
LocalPty = helpers["LocalPty"]


def milliseconds(ns):
    return round(ns / 1_000_000, 2)


def p95(values):
    return milliseconds(sorted(values)[math.ceil(len(values) * 0.95) - 1])


def panel_line(tty, row, side):
    return tty.text.splitlines()[row].split("│")[side]


def panel_first(tty, side):
    return panel_line(tty, 4, side)


def wait_first(tty, side, prefix, timeout=120):
    tty.wait(lambda: prefix in panel_first(tty, side), f"first {prefix}", timeout=timeout)


def focus_first(tty, side, expected=None):
    tty.send(b"\x1bOH")
    tty.wait(lambda: panel_line(tty, 3, side).lstrip().startswith(">"), "parent focused")
    if expected:
        wait_first(tty, side, expected)
    tty.send("down")
    tty.wait(lambda: panel_first(tty, side).lstrip().startswith(">"), "focused first visible file")


def set_filter(tty, side, mask):
    tty.send(b"/")
    tty.wait("Filter >")
    if mask:
        tty.paste(mask)
    else:
        tty.send("clear")
    tty.send("enter")
    expected = "file-0000001-odd" if mask == "*odd*" else (
        "file-0900000-even" if mask == "file-09*" else "file-0000000-even")
    focus_first(tty, side, expected)


def set_marks(tty, count, mask):
    tty.send(b"u")
    tty.wait(lambda: "Left 0 marked" in tty.text and "Right 0 marked" in tty.text,
             "both panels unmarked")
    if mask is None:
        return
    tty.send(b"+")
    tty.wait("Mark files >")
    tty.paste(mask)
    tty.send("enter")
    tty.wait(f"{count:,} marked", timeout=120)


def scratch_sample(root):
    files = [p for p in (root / "scratch").rglob("*") if p.is_file()]
    return {
        "bytes": sum(p.stat().st_size for p in files),
        "spilledStores": len([p for p in files if p.suffix == ".names"]),
        "externalIndexes": len([p for p in files if p.name.startswith("listing-index-")]),
    }


def case(tty, root, side, label, selected, mask, filter_mask, samples):
    set_filter(tty, side, None)
    set_marks(tty, selected, mask)
    set_filter(tty, side, filter_mask)
    if filter_mask:
        shown = 500_000 if filter_mask == "*odd*" else 100_000
        assert f"{shown:,}/1,000,000" in panel_line(tty, 2, side), panel_line(tty, 2, side)
    navigation, first_review, ready = [], [], []
    start_bytes = len(tty.transcript)
    for _ in range(samples + 1):
        start = time.perf_counter_ns()
        tty.send("down")
        tty.wait(lambda: panel_line(tty, 5, side).lstrip().startswith(">"), "next focused row", timeout=15)
        navigation.append(time.perf_counter_ns() - start)
        tty.send("up")
        tty.wait(lambda: panel_first(tty, side).lstrip().startswith(">"), "first focused row")
        start = time.perf_counter_ns()
        tty.send("f5")
        tty.wait(f"Copy {selected:,} item" + ("" if selected == 1 else "s"), timeout=30)
        first_review.append(time.perf_counter_ns() - start)
        tty.wait("A selected source is missing", timeout=60)
        tty.wait("Start and Queue unavailable")
        ready.append(time.perf_counter_ns() - start)
        if filter_mask and mask is not None:
            assert f"({selected:,} hidden)" in tty.text, tty.text
        tty.send("esc")
        tty.wait("F5 Copy")
    assert not list((root / "dst").iterdir())
    assert not list((root / "src").iterdir())
    assert not list((root / "journals").iterdir())
    before_page = tty.text
    tty.send(b"\x1b[6~")
    tty.wait(lambda: tty.text != before_page and ">" not in panel_first(tty, side),
             "PageDown changed viewport", timeout=15)
    focus_first(tty, side)
    return {
        "side": "left" if side == 0 else "right", "distribution": label,
        "marked": selected if mask else 0, "reviewed": selected,
        "filter": filter_mask, "warmSamples": samples,
        "coldNavigationMs": milliseconds(navigation[0]),
        "coldFirstReviewMs": milliseconds(first_review[0]),
        "coldReadyMs": milliseconds(ready[0]),
        "navigationP95Ms": p95(navigation[1:]),
        "firstReviewP95Ms": p95(first_review[1:]),
        "readyP95Ms": p95(ready[1:]),
        "worstNavigationMs": milliseconds(max(navigation)),
        "worstFirstReviewMs": milliseconds(max(first_review)),
        "worstReadyMs": milliseconds(max(ready)),
        "clientOutputBytes": len(tty.transcript) - start_bytes,
        "scratch": scratch_sample(root),
    }


def early_exit(command, auth, output, local_pty, rtt_ms, count):
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-synthetic-early-", dir="/tmp") as fixture:
        root = Path(fixture)
        (root / "src").mkdir()
        (root / "dst").mkdir()
        driver = LocalPty if local_pty else SshPty
        with driver([*command, "--fixture", fixture], auth, root,
                    extra_env={"FILECAT_PRIVATE_SCALE_COUNT": str(count)},
                    rtt_ms=rtt_ms) as tty:
            tty.wait(lambda: "loading" in tty.text and "file-" in tty.text, timeout=60)
            tty.send("down")
            tty.wait(lambda: panel_first(tty, 0).lstrip().startswith(">"), "focused row during enumeration")
            tty.send(b"\x1b[6~")
            tty.wait(lambda: ">" not in panel_first(tty, 0), "paged while enumerating")
            tty.send("f5")
            tty.wait("Waiting for the folder's listing to settle", timeout=30)
            tty.quit()
        assert not list((root / "scratch").rglob("*")), "early-exit scratch survived"
        assert not list((root / "journals").iterdir())
        assert not list((root / "dst").iterdir())
        (output / "early-enumeration.json").write_text(json.dumps({
            "transport": "local Linux PTY" if local_pty else "loopback OpenSSH over Linux PTY",
            "configuredRoundTripDelayMs": rtt_ms,
            "rowsPerPanelRequested": count,
            "navigationAndPageDownDuringEnumeration": True,
            "f5WaitedForListingToSettle": True,
            "scratchRemovedAfterEarlyExit": True,
            "destinationAndJournalStayedEmpty": True,
        }, indent=2) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--count", type=int, default=1_000_000)
    parser.add_argument("--samples", type=int, default=100)
    parser.add_argument("--local-pty", action="store_true")
    parser.add_argument("--rtt-ms", type=int, default=0)
    parser.add_argument("--early-exit-only", action="store_true",
                        help="Test paging, safe F5 refusal and clean scratch on exit during enumeration")
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    command = args.command[1:] if args.command[:1] == ["--"] else args.command
    if not command or args.count != 1_000_000 or args.samples < 1:
        parser.error("Supply a private-host command, one million rows per panel and positive samples")
    if args.rtt_ms < 0 or args.local_pty and args.rtt_ms:
        parser.error("A local PTY cannot have an SSH round-trip delay")
    args.out.mkdir(parents=True, exist_ok=True)
    auth = (paramiko.RSAKey.generate(2048), paramiko.RSAKey.generate(2048))
    if args.early_exit_only:
        early_exit(command, auth, args.out, args.local_pty, args.rtt_ms, args.count)
        print("PASS early-enumeration", flush=True)
        return
    with tempfile.TemporaryDirectory(prefix="filecat-terminal-synthetic-", dir="/tmp") as fixture:
        root = Path(fixture)
        (root / "src").mkdir()
        (root / "dst").mkdir()
        scratch_samples = []
        scratch_errors = []
        stop_sampling = threading.Event()

        def watch_scratch():
            while not stop_sampling.is_set():
                try:
                    scratch_samples.append(scratch_sample(root))
                except OSError as error:
                    # A file can disappear between directory enumeration and stat on exit.
                    if not stop_sampling.is_set():
                        scratch_errors.append(str(error))
                stop_sampling.wait(0.1)

        scratch_watcher = threading.Thread(target=watch_scratch, name="filecat-scratch-sampler", daemon=True)
        scratch_watcher.start()
        driver = LocalPty if args.local_pty else SshPty
        started = time.perf_counter_ns()
        try:
            with driver([*command, "--fixture", fixture], auth, root,
                        extra_env={"FILECAT_PRIVATE_SCALE_COUNT": str(args.count)},
                        rtt_ms=args.rtt_ms) as tty:
                tty.wait("file-", timeout=120)
                first_row = time.perf_counter_ns() - started
                saw_loading = "loading" in tty.text
                tty.wait(lambda: tty.text.count("1,000,000 items") == 2, timeout=180)
                settled = time.perf_counter_ns() - started
                assert "1,000,000 items" in panel_line(tty, 2, 0)
                assert "1,000,000 items" in panel_line(tty, 2, 1)
                initial_scratch = scratch_sample(root)
                assert initial_scratch["spilledStores"] == 2, initial_scratch
                assert initial_scratch["externalIndexes"] >= 4, initial_scratch
                cases = []
                activation_refresh_ms = None
                for side in (0, 1):
                    if side:
                        activated = time.perf_counter_ns()
                        tty.send(b"\t")
                        tty.wait("ACTIVE R")
                        tty.wait(lambda: "refreshing" in panel_line(tty, 2, 1),
                                 "active target refresh became visible", timeout=15)
                        tty.wait(lambda: "refreshing" not in panel_line(tty, 2, 1) and
                                 "1,000,000 items" in panel_line(tty, 2, 1),
                                 "active target refresh settled", timeout=180)
                        activation_refresh_ms = milliseconds(time.perf_counter_ns() - activated)
                    for label, marks, mask, filter_mask in (
                        ("none", 1, None, None),
                        ("none-filtered", 1, None, "*odd*"),
                        ("sparse-ten", 10, "file-000000*", None),
                        ("sparse-ten-hidden", 10, "file-000000*", "file-09*"),
                        ("dense-half", args.count // 2, "*even*", None),
                        ("dense-half-hidden", args.count // 2, "*even*", "*odd*"),
                    ):
                        result = case(tty, root, side, label, marks, mask, filter_mask, args.samples)
                        cases.append(result)
                        print(f"PASS {result['side']} {label}: first review p95 {result['firstReviewP95Ms']} ms", flush=True)
                peak = int(next(line for line in Path(f"/proc/{tty.process.pid}/status").read_text().splitlines()
                                if line.startswith("VmHWM:")).split()[1])
                tty.quit()
        finally:
            stop_sampling.set()
            scratch_watcher.join(timeout=2)
        assert not scratch_errors, scratch_errors
        assert not list((root / "scratch").rglob("*")), "listing scratch survived clean exit"
        assert not list((root / "journals").iterdir())
        assert not list((root / "dst").iterdir())
        evidence = {
            "transport": "local Linux PTY" if args.local_pty else "loopback OpenSSH over Linux PTY",
            "configuredRoundTripDelayMs": args.rtt_ms,
            "columns": 80, "rows": 24, "countPerPanel": args.count,
            "modelMemoryBudgetMiB": 16, "sharedIndexBudgetMiB": 1,
            "filesystem": subprocess.check_output(["stat", "-f", "-c", "%T", fixture], text=True).strip(),
            "firstRowMs": milliseconds(first_row), "twoPanelsSettledMs": milliseconds(settled),
            "loadingObservedAtFirstRow": saw_loading,
            "activationRefreshMs": activation_refresh_ms,
            "coldSamplesAfterSettling": True,
            "initialScratch": initial_scratch, "scratchSampleIntervalMs": 100,
            "scratchSamples": len(scratch_samples),
            "peakScratchBytesObserved": max(sample["bytes"] for sample in scratch_samples),
            "peakResidentKiB": peak, "scratchRemovedAfterExit": True,
            "destinationAndJournalStayedEmpty": True, "cases": cases,
        }
        (args.out / "two-million-terminal.json").write_text(json.dumps(evidence, indent=2) + "\n")


if __name__ == "__main__":
    main()
