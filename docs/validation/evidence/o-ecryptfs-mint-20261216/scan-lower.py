#!/usr/bin/env python3
"""Search the disposable Mint encrypted lower tree without following links."""

import os
import sys

root = "/home/.ecryptfs/fcqa/.Private"
needle = b"FileCatMintEcryptfsSentinel20261216"
files = 0
bytes_read = 0
found = False
errors = []

def fail(error):
    errors.append(str(error))

for directory, children, names in os.walk(root, topdown=True, followlinks=False, onerror=fail):
    children[:] = [name for name in children if not os.path.islink(os.path.join(directory, name))]
    for name in names:
        path = os.path.join(directory, name)
        if os.path.islink(path):
            continue
        try:
            with open(path, "rb") as stream:
                files += 1
                carry = b""
                while True:
                    chunk = stream.read(1024 * 1024)
                    if not chunk:
                        break
                    bytes_read += len(chunk)
                    if needle in carry + chunk:
                        found = True
                    carry = chunk[-(len(needle) - 1):]
        except OSError as error:
            fail(error)

print(f"lower_files={files}")
print(f"lower_bytes_read={bytes_read}")
print(f"plaintext_sentinel_found={str(found).lower()}")
print(f"scan_errors={len(errors)}")
sys.exit(4 if found else 5 if errors else 0)
