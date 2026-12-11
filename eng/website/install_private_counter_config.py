#!/usr/bin/env python3
"""Install the live counter's private PHP config over certificate-pinned FTPS.

Run interactively from Windows after the owner approves this hosting change:
    python -I eng/website/install_private_counter_config.py --install

The MySQL password is read from the console without echo. It is never written to
the local filesystem or included in a command-line argument.
"""

from __future__ import annotations

import argparse
import ftplib
import getpass
import hashlib
import io
from pathlib import Path
import secrets
import sys

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))
from upload_site import FtpRemote, UploadError

TARGET = "/data/filecat-download-counter.php"
DB_HOST = "filecat.dbaserver.net"
DB_NAME = "filecat"
DB_USER = "filecat"


def php_string(value: str) -> str:
    """Quote arbitrary UTF-8 bytes for a PHP double-quoted string."""
    return '"' + "".join(f"\\x{byte:02x}" for byte in value.encode("utf-8")) + '"'


def config_bytes(password: str) -> bytes:
    dsn = f"mysql:host={DB_HOST};dbname={DB_NAME};charset=utf8mb4"
    return ("<?php\n"
            "declare(strict_types=1);\n"
            "return [\n"
            f"    'dsn' => {php_string(dsn)},\n"
            f"    'user' => {php_string(DB_USER)},\n"
            f"    'password' => {php_string(password)},\n"
            "];\n").encode("ascii")


def exists(ftp: ftplib.FTP, path: str) -> bool:
    ftp.voidcmd("TYPE I")
    try:
        return ftp.size(path) is not None
    except ftplib.error_perm as error:
        if str(error).startswith("550"):
            return False
        raise


def install(ftp: ftplib.FTP, payload: bytes) -> None:
    if exists(ftp, TARGET):
        raise UploadError(f"{TARGET} already exists; refusing to overwrite it")
    temporary = f"/data/.filecat-download-counter-{secrets.token_hex(8)}.part"
    try:
        ftp.storbinary(f"STOR {temporary}", io.BytesIO(payload))
        if ftp.size(temporary) != len(payload):
            raise UploadError("private config upload has the wrong size")
        received = io.BytesIO()
        ftp.retrbinary(f"RETR {temporary}", received.write)
        if hashlib.sha256(received.getvalue()).digest() != hashlib.sha256(payload).digest():
            raise UploadError("private config upload failed its byte-for-byte check")
        ftp.sendcmd(f"SITE CHMOD 600 {temporary}")
        if exists(ftp, TARGET):
            raise UploadError(f"{TARGET} appeared during upload; refusing to overwrite it")
        ftp.rename(temporary, TARGET)
    except BaseException:
        try:
            ftp.delete(temporary)
        except ftplib.all_errors:
            pass
        raise


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--install", action="store_true", help="make the private hosting change")
    args = parser.parse_args(argv)
    if not args.install:
        parser.error("pass --install to confirm the intended operation")
    remote = None
    try:
        remote = FtpRemote.connect(timeout=30)
        if exists(remote.ftp, TARGET):
            raise UploadError(f"{TARGET} already exists; refusing to overwrite it")
        password = getpass.getpass("FileCat MySQL password (input hidden): ")
        if not password:
            raise UploadError("empty MySQL password; stopping")
        try:
            payload = config_bytes(password)
        finally:
            del password
        install(remote.ftp, payload)
        print(f"Installed {TARGET} outside public_html with mode 600.")
        return 0
    except (UploadError, ftplib.all_errors, OSError) as error:
        print(f"private counter config: {error}", file=sys.stderr)
        return 2
    finally:
        if remote is not None:
            remote.close()


if __name__ == "__main__":
    raise SystemExit(main())
