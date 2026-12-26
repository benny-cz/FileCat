"""eng/package-linux.sh's publish step must leave no group- or other-writable file in the payload it publishes to.

Publishing copies build outputs with the modes they were built with, whatever the script's umask, so a build left
group-writable (umask 002, Ubuntu's default) reached the .deb's payload through its second publish, and the package's
own payload check then refused the .deb. The test runs the script's real publish function with a stub `dotnet` that
publishes such files. POSIX hosts only: Windows file systems have no group or other write bits to check."""
from __future__ import annotations

import os
from pathlib import Path
import stat
import subprocess
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "package-linux.sh"

STUB_DOTNET = """#!/bin/sh
# Publishes the way a build left group-writable does: files 664, folders and executables 775.
while [ "$#" -gt 0 ]; do
  if [ "$1" = "-o" ]; then destination="$2"; fi
  shift
done
umask 002
mkdir -p "$destination/runtimes/linux-x64/native"
if [ -n "${STUB_RUNTIME_CONFIG_FILE:-}" ]; then cp "$STUB_RUNTIME_CONFIG_FILE" "$destination/FileCat.runtimeconfig.json"
else printf '%s' '{"runtimeOptions":{"configProperties":{"System.StartupHookProvider.IsSupported":false}}}' \\
  > "$destination/FileCat.runtimeconfig.json"; fi
printf 'library' > "$destination/runtimes/linux-x64/native/libexample.so"
printf '#!/bin/sh\\n' > "$destination/FileCat"
printf 'windows only' > "$destination/FileCat.ShellHost.dll"
chmod 664 "$destination/FileCat.runtimeconfig.json" "$destination/runtimes/linux-x64/native/libexample.so"
chmod 775 "$destination/FileCat" "$destination/runtimes" "$destination/runtimes/linux-x64"
"""


def publish_function() -> str:
    lines = SCRIPT.read_text(encoding="utf-8").splitlines()
    start = lines.index("publish_linux_client() {")
    end = lines.index("}", start)
    return "\n".join(lines[start:end + 1])


def publish(folder: Path, runtime_config: str | None = None) -> subprocess.CompletedProcess:
    stub = folder / "bin" / "dotnet"
    stub.parent.mkdir()
    stub.write_text(STUB_DOTNET, encoding="utf-8")
    stub.chmod(0o755)
    payload = folder / "deb" / "opt" / "filecat"
    script = ("set -euo pipefail\numask 022\nROOT=/nonexistent\nRID=linux-x64\nVERSION_ARGS=()\n" +
              publish_function() + '\npublish_linux_client "$1"\n')
    environment = dict(os.environ, PATH=str(stub.parent) + os.pathsep + os.environ["PATH"])
    if runtime_config is not None:
        (folder / "runtimeconfig.json").write_text(runtime_config, encoding="utf-8")
        environment["STUB_RUNTIME_CONFIG_FILE"] = str(folder / "runtimeconfig.json")
    return subprocess.run(["bash", "-c", script, "publish", str(payload)], env=environment, capture_output=True, text=True)


@unittest.skipIf(os.name == "nt", "group and other write bits exist on POSIX file systems only")
class PublishModes(unittest.TestCase):
    def test_publish_leaves_no_group_or_other_writable_file(self):
        with tempfile.TemporaryDirectory() as folder:
            folder = Path(folder)
            payload = folder / "deb" / "opt" / "filecat"
            result = publish(folder)
            self.assertEqual(0, result.returncode, result.stderr)
            writable = [str(path.relative_to(payload)) for path in [payload, *payload.rglob("*")]
                        if not path.is_symlink() and path.stat().st_mode & 0o022]
            self.assertEqual([], writable)
            self.assertEqual(0o755, stat.S_IMODE((payload / "FileCat").stat().st_mode))
            self.assertEqual(0o644, stat.S_IMODE((payload / "FileCat.runtimeconfig.json").stat().st_mode))
            self.assertEqual(0o755, stat.S_IMODE((payload / "runtimes").stat().st_mode))
            self.assertFalse((payload / "FileCat.ShellHost.dll").exists())

    def test_publish_refuses_a_client_that_loads_startup_hooks(self):
        # Every Linux package carries this payload (owner, 18 December 2026); a publish without the switch must stop.
        for config in ('{"runtimeOptions":{"configProperties":{}}}',
                       '{"runtimeOptions":{"configProperties":{"System.StartupHookProvider.IsSupported":true}}}'):
            with self.subTest(config=config), tempfile.TemporaryDirectory() as folder:
                result = publish(Path(folder), config)
                self.assertNotEqual(0, result.returncode)
                self.assertIn("must disable .NET startup hooks", result.stderr)


if __name__ == "__main__":
    unittest.main()
