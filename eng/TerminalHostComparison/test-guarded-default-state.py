#!/usr/bin/env python3
"""Run the opt-in default Linux state test with HOME and XDG roots in a disposable /tmp tree."""

import os
import subprocess
import sys
import tempfile


def main() -> int:
    if len(sys.argv) != 3:
        print("usage: test-guarded-default-state.py TEST.dll TEST_NAME", file=sys.stderr)
        return 2
    with tempfile.TemporaryDirectory(prefix="filecat-guarded-default-", dir="/tmp") as root:
        env = os.environ.copy()
        env.update(
            HOME=root,
            XDG_CONFIG_HOME=os.path.join(root, "config"),
            XDG_DATA_HOME=os.path.join(root, "data"),
            DOTNET_CLI_HOME=root,
            DOTNET_CLI_TELEMETRY_OPTOUT="1",
            DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1",
            FILECAT_TEST_GUARDED_DEFAULT_ROOT=root,
        )
        return subprocess.run(
            [
                "dotnet",
                "vstest",
                sys.argv[1],
                "--TestCaseFilter:FullyQualifiedName~" + sys.argv[2],
            ],
            env=env,
            check=False,
        ).returncode


if __name__ == "__main__":
    raise SystemExit(main())
