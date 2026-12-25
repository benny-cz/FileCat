#!/usr/bin/env python3
"""Pack the pinned LZX benchmark cabinets and verify them with an independent bsdtar.

The packet contains only each FileCat cabinet, the frozen corpus record and a manifest
binding each cabinet to its benchmark report. The verifier runs on Linux or macOS.
"""

import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile


def digest(data):
    return hashlib.sha256(data).hexdigest()


def digest_file(path):
    hash_value = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1048576), b""):
            hash_value.update(chunk)
    return hash_value.hexdigest()


def record_bytes(path):
    data = path.read_bytes()
    record = json.loads(data)
    assert record["schema"] == "filecat-cab-corpus/1"
    assert [row["id"] for row in record["items"]] == ["C1", "C2", "C3", "C4", "C5", "C6"]
    return data, record


def add_bytes(archive, name, data):
    info = tarfile.TarInfo(name)
    info.size = len(data)
    info.mode = 0o600
    info.mtime = 0
    archive.addfile(info, io.BytesIO(data))


def pack(matrix_root, corpus_record, packet):
    frozen, record = record_bytes(corpus_record)
    reports = sorted(matrix_root.glob("*/report.json"))
    assert len(reports) == 28, "The complete seven-window, two-level, two-layout matrix is required"
    rows = []
    sources = []
    cases = set()
    for report_path in reports:
        data = report_path.read_bytes()
        report = json.loads(data)
        case = report_path.parent.name
        expected = f'w{report["Window"]}-l{report["Level"]}-{report["Layout"]}'
        assert case == expected and case not in cases and report["Scope"] == "owner-confirmed-six"
        assert report["RecordSha256"].lower() == digest(frozen)
        cases.add(case)
        assert len(report["Results"]) == (1 if report["Layout"] == "solid" else 6)
        for result in report["Results"]:
            label = "solid" if report["Layout"] == "solid" else result["Items"][0]
            items = result["Items"]
            assert items == ([item["id"] for item in record["items"]] if label == "solid" else [label])
            cabinet = report_path.parent / label / "filecat.cab"
            member = f"cabinets/{case}/{label}/filecat.cab"
            assert cabinet.stat().st_size == result["FileCatCabinet"]
            rows.append({"case": case, "cabinet": label, "items": items, "member": member,
                         "bytes": cabinet.stat().st_size, "sha256": digest_file(cabinet),
                         "reportSha256": digest(data)})
            sources.append((member, cabinet))
    manifest = {"schema": "filecat-cab-lzx-bsdtar-packet/1", "corpusSha256": digest(frozen),
                "cabinets": rows}
    packet.parent.mkdir(parents=True, exist_ok=True)
    with tarfile.open(packet, "w") as archive:
        add_bytes(archive, "CORPUS.json", frozen)
        add_bytes(archive, "manifest.json", (json.dumps(manifest, indent=2) + "\n").encode())
        for member, source in sources:
            archive.add(source, arcname=member, recursive=False)
    print(json.dumps({"packet": str(packet), "sha256": digest_file(packet),
                      "cabinets": len(rows), "bytes": packet.stat().st_size}))


def verify(packet, scratch, output):
    scratch.mkdir(parents=True, exist_ok=True)
    with tarfile.open(packet, "r") as archive:
        members = archive.getmembers()
        assert all(member.isfile() and not member.issym() and not member.islnk() and
                   not member.name.startswith("/") and ".." not in Path(member.name).parts
                   for member in members)
        entries = {member.name: member for member in members}
        assert len(entries) == len(members)
        frozen = archive.extractfile(entries["CORPUS.json"]).read()
        record = json.loads(frozen)
        manifest = json.loads(archive.extractfile(entries["manifest.json"]).read())
        assert manifest["schema"] == "filecat-cab-lzx-bsdtar-packet/1"
        assert manifest["corpusSha256"] == digest(frozen)
        expected = {item["id"]: item for item in record["items"]}
        rows = manifest["cabinets"]
        assert len(rows) == 98
        assert set(entries) == {"CORPUS.json", "manifest.json"} | {row["member"] for row in rows}
        version = subprocess.run(["bsdtar", "--version"], capture_output=True, text=True,
                                 check=True, timeout=30).stdout.splitlines()[0]
        results = []
        for row in rows:
            data = archive.extractfile(entries[row["member"]]).read()
            assert len(data) == row["bytes"] and digest(data) == row["sha256"]
            with tempfile.TemporaryDirectory(dir=scratch) as temporary:
                folder = Path(temporary)
                cabinet = folder / "source.cab"
                cabinet.write_bytes(data)
                extracted = folder / "out"
                extracted.mkdir()
                run = subprocess.run(["bsdtar", "-xf", str(cabinet), "-C", str(extracted)],
                                     capture_output=True, text=True, timeout=120)
                files = sorted(extracted.rglob("*"))
                observed = {file.name: (file.stat().st_size, digest(file.read_bytes()))
                            for file in files if file.is_file() and not file.is_symlink()}
                wanted = {expected[item]["file"]: (expected[item]["bytes"], expected[item]["sha256"])
                          for item in row["items"]}
                status = ("passed" if run.returncode == 0 and observed == wanted and
                          all(file.is_file() and not file.is_symlink() for file in files) else "failed")
                results.append({"case": row["case"], "cabinet": row["cabinet"],
                                "cabinetSha256": row["sha256"], "result": status,
                                "error": run.stderr[:300] if status == "failed" else ""})
                if status != "passed":
                    print(f'FAIL {row["case"]} {row["cabinet"]}: {run.stderr[:200]}', file=sys.stderr)
    receipt = {"schema": "filecat-cab-lzx-bsdtar/1", "packetSha256": digest_file(packet),
               "corpusSha256": digest(frozen), "bsdtarVersion": version, "rows": results}
    output.write_text(json.dumps(receipt, indent=2) + "\n")
    failed = sum(row["result"] != "passed" for row in results)
    print(json.dumps({"cabinetCount": len(results), "failed": failed, "bsdtarVersion": version,
                      "receipt": str(output)}))
    return 1 if failed else 0


if __name__ == "__main__":
    if len(sys.argv) == 5 and sys.argv[1] == "pack":
        pack(Path(sys.argv[2]), Path(sys.argv[3]), Path(sys.argv[4]))
    elif len(sys.argv) == 5 and sys.argv[1] == "verify":
        sys.exit(verify(Path(sys.argv[2]), Path(sys.argv[3]), Path(sys.argv[4])))
    else:
        raise SystemExit("usage: pack MATRIX_ROOT CORPUS_RECORD PACKET | verify PACKET SCRATCH RECEIPT")
