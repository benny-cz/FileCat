"""Rebuild the EX-ASTRA-1 small-media CAB sets in an empty scratch directory."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import random
import struct
import subprocess
import sys
from datetime import datetime


SOURCE_SHA256 = "0e78cdde542702e10646e9765aa0d7e597a268e8e56756c5974a38fafd5bf0ad"
MAKECAB_SHA256 = "0580e09a7c12f3144fcef1eea64067b5ba36a2070d31db01b697cac1ca64d369"
CABINET_SHA256 = "5a40a149fa96a2788ba281e2e964ac983de3c6ea931e9df44b6693f1fae10edf"
SEVEN_ZIP_SHA256 = "cf20cf85335562d6d62ba191614393f8da80664d3d6126c9fbaec9c7caadaaa2"
METHODS = (("Stored", 0, (".Set Compress=OFF",)),
           ("Mszip", 1, (".Set Compress=ON", ".Set CompressionType=MSZIP")),
           ("Lzx", 0x1103, (".Set Compress=ON", ".Set CompressionType=LZX", ".Set CompressionMemory=17")))


def digest(path: Path) -> str:
    with path.open("rb") as source:
        value = hashlib.sha256()
        for chunk in iter(lambda: source.read(1 << 20), b""):
            value.update(chunk)
        return value.hexdigest()


def run(*command: str, cwd: Path) -> subprocess.CompletedProcess[str]:
    result = subprocess.run(command, cwd=cwd, capture_output=True, text=True, check=False)
    if result.returncode:
        raise RuntimeError(f"{Path(command[0]).name} returned {result.returncode}: {result.stderr or result.stdout}")
    return result


def cabinet_record(path: Path, relative: str, method: int, index: int) -> dict:
    data = path.read_bytes()
    if data[:4] != b"MSCF":
        raise RuntimeError(f"{relative} has no CAB signature")
    length = struct.unpack_from("<I", data, 8)[0]
    files_at = struct.unpack_from("<I", data, 16)[0]
    folder_count, file_count, flags, set_id, cabinet_index = struct.unpack_from("<HHHHH", data, 26)
    if length != len(data) or cabinet_index != index or folder_count != 1 or file_count != 1:
        raise RuntimeError(f"{relative} has an unexpected header")
    cursor = 36
    previous = next_name = None

    def string() -> str:
        nonlocal cursor
        end = data.index(0, cursor)
        value = data[cursor:end].decode("ascii")
        cursor = end + 1
        return value

    if flags & 1:
        previous = string()
        string()  # disk label
    if flags & 2:
        next_name = string()
        string()
    start, count, actual_method = struct.unpack_from("<IHH", data, cursor)
    if actual_method != method or start < files_at or start > len(data):
        raise RuntimeError(f"{relative} has an unexpected CAB folder")
    blocks = []
    offset = start
    for _ in range(count):
        checksum, packed, plain = struct.unpack_from("<IHH", data, offset)
        blocks.append({"checksum": checksum, "packed": packed, "plain": plain})
        offset += 8 + packed
    if offset > len(data):
        raise RuntimeError(f"{relative} has a data run outside the cabinet")
    return {"path": relative, "length": len(data), "sha256": digest(path), "setId": set_id,
            "index": index, "flags": flags, "previous": previous, "next": next_name,
            "folderStart": start, "blocks": blocks}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--work", type=Path, required=True, help="new empty scratch directory")
    args = parser.parse_args()
    if os.name != "nt" or sys.version_info[:2] != (3, 13):
        raise RuntimeError("This recipe requires Windows and Python 3.13")
    work = args.work.resolve()
    if work.exists() and any(work.iterdir()):
        raise RuntimeError("The work directory must be empty")
    work.mkdir(parents=True, exist_ok=True)
    windows = Path(os.environ["SystemRoot"]) / "System32"
    makecab, cabinet = windows / "makecab.exe", windows / "cabinet.dll"
    if digest(makecab) != MAKECAB_SHA256 or digest(cabinet) != CABINET_SHA256:
        raise RuntimeError("The Windows cabinet reference binaries differ from the pinned hashes")
    seven_zip = Path(os.environ["ProgramFiles"]) / "7-Zip" / "7z.exe"
    if not seven_zip.is_file() or digest(seven_zip) != SEVEN_ZIP_SHA256:
        raise RuntimeError("The pinned independent 7-Zip extractor is required for this fixture run")

    source_dir = work / "input"
    source_dir.mkdir()
    source = source_dir / "data.bin"
    source.write_bytes(random.Random(23245).randbytes(75000))
    if digest(source) != SOURCE_SHA256:
        raise RuntimeError("Python's seeded source differs from EX-ASTRA-1")
    instant = datetime(2026, 1, 15, 13, 34, 58).timestamp()
    os.utime(source, (instant, instant))

    output_root = work / "fixtures" / "CabFragments"
    sets = []
    for label, method, compression in METHODS:
        output = output_root / label
        output.mkdir(parents=True)
        lines = [f'.Set DiskDirectoryTemplate="{output}"', f'.Set SourceDir="{source_dir}"',
                 ".Set RptFileName=nul", ".Set InfFileName=nul", ".Set Cabinet=ON",
                 ".Set CabinetNameTemplate=p*.cab", ".Set MaxCabinetSize=0", ".Set MaxDiskSize=16384",
                 *compression, '"data.bin"']
        ddf = work / f"{label}.ddf"
        ddf.write_bytes(("\r\n".join(lines) + "\r\n").encode("ascii"))
        run(str(makecab), "/F", str(ddf), cwd=work)
        files = sorted(output.glob("p*.cab"), key=lambda file: int(file.stem[1:]))
        if len(files) != 5:
            raise RuntimeError(f"{label} produced {len(files)} cabinets rather than five")
        records = [cabinet_record(file, f"CabFragments/{label}/{file.name}", method, number)
                   for number, file in enumerate(files)]
        ids = {record["setId"] for record in records}
        if len(ids) != 1 or [record["flags"] for record in records] != [2, 3, 3, 3, 1]:
            raise RuntimeError(f"{label} has inconsistent set headers")
        if any(record["length"] != 16384 for record in records[:-1]):
            raise RuntimeError(f"{label} has an unexpected disk length")
        if not any(block["plain"] == 0 for record in records for block in record["blocks"]):
            raise RuntimeError(f"{label} has no continued data block")
        extracted = work / f"extract-{label}"
        extracted.mkdir()
        run(str(seven_zip), "x", "-y", f"-o{extracted}", str(files[0]), cwd=work)
        result = extracted / "data.bin"
        if not result.is_file() or digest(result) != SOURCE_SHA256:
            raise RuntimeError(f"7-Zip did not reproduce the source bytes for {label}")
        recorded_ddf = [line.replace(str(output), f"<work>/fixtures/CabFragments/{label}")
                        .replace(str(source_dir), "<work>/input") for line in lines]
        sets.append({"method": label, "typeCompress": method, "ddf": recorded_ddf,
                     "cabinets": records, "extractedLength": result.stat().st_size,
                     "extractedSha256": digest(result)})

    record = {"schema": "filecat-cab-fragments/1", "experiment": "EX-ASTRA-1",
              "windowsBuild": platform.version(), "python": platform.python_version(),
              "source": {"recipe": "random.Random(23245).randbytes(75000)", "length": 75000,
                         "sha256": SOURCE_SHA256, "localModified": "2026-01-15 13:34:58"},
              "tools": [{"file": makecab.name, "sha256": digest(makecab)},
                        {"file": cabinet.name, "sha256": digest(cabinet)},
                        {"file": seven_zip.name, "sha256": digest(seven_zip)}],
              "sets": sets}
    destination = work / "fixtures" / "FileCat.Cab.Fragments.json"
    destination.write_text(json.dumps(record, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(destination)


if __name__ == "__main__":
    main()
