#!/usr/bin/env python3
"""Exercise the installed Windows administrator TUI in a disposable ConPTY fixture.

Run from a high-integrity administrator session with an actual per-machine TUI Setup
installation and a disposable QA parent. The caller owns cleanup of that parent.
"""

import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

if os.environ.get("FILECAT_PYTE_PATH"):
    sys.path.insert(0, os.environ["FILECAT_PYTE_PATH"])
from conpty import ConPty  # noqa: E402


def check(name, condition):
    print(("PASS " if condition else "FAIL ") + name, flush=True)
    if not condition:
        raise AssertionError(name)


def files_below(folder):
    return sorted((str(path.relative_to(folder)), path.read_bytes())
                  for path in folder.rglob("*") if path.is_file())


def session_names():
    return {path.name for path in (Path(os.environ["SystemRoot"]) / "Temp").glob(
        "FileCat-TUI-Administrator-*")}


def run_case(launcher, fixture, secret, env, columns, rows):
    with ConPty([str(launcher), "--left", str(fixture), "--right", str(fixture)],
                 cols=columns, rows=rows, env=env, cwd=str(fixture)) as terminal:
        check(f"{columns}x{rows} administrator banner",
              terminal.wait("ADMINISTRATOR / READ ONLY", timeout=60))
        check(f"{columns}x{rows} protected file listed", terminal.wait(secret.name))
        terminal.send("\x1b[H")  # Home, then the fixture row below the parent row.
        terminal.send("\x1b[B")
        terminal.send("\x1b[19~")  # F8 must not open a deletion review.
        check(f"{columns}x{rows} delete refused",
              secret.read_text(encoding="utf-8") == "filecat elevated inspection fixture\n" and
              "read only" in terminal.text().lower())
        terminal.send("\x1bOR")  # F3 views the held protected file.
        check(f"{columns}x{rows} protected file inspected",
              terminal.wait("filecat elevated inspection fixture"))
        check(f"{columns}x{rows} viewer administrator banner",
              "ADMINISTRATOR / READ ONLY" in terminal.text())
        terminal.send("\x1b[21~")  # F10
        check(f"{columns}x{rows} clean exit", terminal.exit_code(timeout=20) == 0)


def main():
    if os.name != "nt" or len(sys.argv) != 3:
        raise SystemExit("usage on Windows: test-elevated-read-only-windows.py QA_PARENT INSTALLED_PAYLOAD")
    root = Path(sys.argv[1]).resolve(strict=True)
    payload = Path(sys.argv[2]).resolve(strict=True)
    apphost = payload / "filecat-tui.exe"
    launcher = payload / "filecat-tui-admin.exe"
    check("paired development payload", apphost.is_file() and launcher.is_file())
    fixture = root / "protected-fixture"
    fixture.mkdir(exist_ok=False)
    secret = fixture / "admin-only.txt"
    secret.write_text("filecat elevated inspection fixture\n", encoding="utf-8")
    profile, caller_temp = root / "caller-profile", root / "caller-temp"
    for folder in (profile, caller_temp):
        folder.mkdir(exist_ok=False)
        (folder / "sentinel").write_text("unchanged\n", encoding="ascii")
    baseline = files_below(profile), files_below(caller_temp)
    sessions_before = session_names()
    clean_env = dict(os.environ)
    for name in ("DOTNET_STARTUP_HOOKS", "FILECAT_TUI_ELEVATED_BOOTSTRAP"):
        clean_env.pop(name, None)
    clean_env.update({"APPDATA": str(profile), "LOCALAPPDATA": str(profile),
                      "USERPROFILE": str(profile), "TEMP": str(caller_temp),
                      "TMP": str(caller_temp), "FILECAT_UI_LANGUAGE": "en"})
    copied_payload = root / "writable-payload"
    copied_payload.mkdir(exist_ok=False)
    shutil.copy2(launcher, copied_payload / launcher.name)
    shutil.copy2(apphost, copied_payload / apphost.name)
    copied = subprocess.run([copied_payload / launcher.name, "--left", str(fixture)],
                            env=clean_env, capture_output=True, text=True, timeout=30)
    check("copied administrator launcher refuses writable adjacent apphost",
          copied.returncode == 65 and "protected per-machine" in copied.stderr)
    direct = subprocess.run([apphost], env=clean_env, capture_output=True,
                            text=True, timeout=30)
    check("direct administrator apphost start refused",
          direct.returncode == 65 and "requires" in direct.stderr)
    direct_flag = subprocess.run([apphost, "--elevated"], env=clean_env,
                                 capture_output=True, text=True, timeout=30)
    check("direct elevated flag refused",
          direct_flag.returncode == 65 and "filecat-tui-admin" in direct_flag.stderr)
    profile_flag = subprocess.run([launcher, "--profile", "unsafe"],
                                  env=clean_env, capture_output=True, text=True, timeout=30)
    check("administrator profile override refused",
          profile_flag.returncode == 2 and "refuses --profile" in profile_flag.stderr)
    launch_env = dict(clean_env)
    launch_env["DOTNET_STARTUP_HOOKS"] = str(root / "missing-startup-hook.dll")
    for columns, rows in ((80, 24), (60, 18)):
        run_case(launcher, fixture, secret, launch_env, columns, rows)
    check("caller profile and temporary trees untouched",
          baseline == (files_below(profile), files_below(caller_temp)))
    time.sleep(0.5)
    check("administrator session removed", sessions_before == session_names())
    print("RESULT PASS", flush=True)


if __name__ == "__main__":
    main()
