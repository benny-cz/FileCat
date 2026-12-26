#!/usr/bin/env python3
"""Check the pinned six-item LZX size, speed, memory and extractor receipts."""

import hashlib
import json
from pathlib import Path
import re
import sys


MIB = 1048576
PINNED_MAKECAB = "0580e09a7c12f3144fcef1eea64067b5ba36a2070d31db01b697cac1ca64d369"
PINNED_CABINET = "5a40a149fa96a2788ba281e2e964ac983de3c6ea931e9df44b6693f1fae10edf"


def sha(path):
    value = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(MIB), b""):
            value.update(chunk)
    return value.hexdigest()


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def report(path, record_hash, window, level, layout):
    value = load(path)
    assert value["Schema"] == "filecat-cab-lzx-benchmark/1"
    assert value["Scope"] == "owner-confirmed-six"
    assert (value["Window"], value["Level"], value["Layout"]) == (window, level, layout)
    assert value["RecordSha256"].lower() == record_hash
    assert value["ReferenceMakecabSha256"].lower() == PINNED_MAKECAB
    assert value["ReferenceCabinetSha256"].lower() == PINNED_CABINET
    assert len(value["Results"]) == (1 if layout == "solid" else 6)
    assert value["ReferencePayloadSum"] == sum(row["ReferencePayload"] for row in value["Results"])
    assert value["FileCatPayloadSum"] == sum(row["FileCatPayload"] for row in value["Results"])
    for row in value["Results"]:
        assert (row["Window"], row["Level"], row["Layout"]) == (window, level, layout)
        assert row["ReferenceCabinet"] - row["ReferencePayload"] == row["FileCatCabinet"] - row["FileCatPayload"]
    return value


def main(size_root, speed_root, synthetic_root, record_path, windows_path, bsdtar_path, memory_log, packet, output):
    corpus = load(record_path)
    assert corpus["schema"] == "filecat-cab-corpus/1" and corpus["x86Contingency"] is None
    assert [item["id"] for item in corpus["items"]] == ["C1", "C2", "C3", "C4", "C5", "C6"]
    item_bytes = {item["id"]: item["bytes"] for item in corpus["items"]}
    record_hash = sha(record_path)
    assert len(list(size_root.glob("*/report.json"))) == 28
    sizes = {}
    fingerprints = {}
    peaks = []
    g1 = g2 = g5a = True
    for window in range(15, 22):
        for level in (2, 3):
            for layout in ("solid", "per-file"):
                case = f"w{window}-l{level}-{layout}"
                source = size_root / case
                value = report(source / "report.json", record_hash, window, level, layout)
                sizes[case] = {"referencePayload": value["ReferencePayloadSum"],
                               "filecatPayload": value["FileCatPayloadSum"],
                               "referenceCabinet": sum(row["ReferenceCabinet"] for row in value["Results"]),
                               "filecatCabinet": sum(row["FileCatCabinet"] for row in value["Results"]),
                               "files": [{"id": row["Items"][0], "referencePayload": row["ReferencePayload"],
                                          "filecatPayload": row["FileCatPayload"]} for row in value["Results"]]
                               if layout == "per-file" else []}
                peaks.extend(row["PeakWorkingSetBytes"] for row in value["Results"])
                for row in value["Results"]:
                    label = "solid" if layout == "solid" else row["Items"][0]
                    cabinet = source / label / "filecat.cab"
                    assert cabinet.stat().st_size == row["FileCatCabinet"]
                    fingerprints[(case, label)] = sha(cabinet)
                if level == 3 and layout == "solid":
                    g1 &= value["FileCatPayloadSum"] <= value["ReferencePayloadSum"]
                if level == 3 and layout == "per-file":
                    g2 &= value["FileCatPayloadSum"] <= value["ReferencePayloadSum"]
                if level == 2 and layout == "solid":
                    g5a &= 20 * value["FileCatPayloadSum"] <= 21 * value["ReferencePayloadSum"]
    assert len(fingerprints) == 98

    windows = load(windows_path)
    assert windows["schema"] == "filecat-cab-lzx-extractors/1"
    assert windows["corpusRecordSha256"] == record_hash
    assert set(windows["selectedExtractors"]) == {"expand", "extrac32", "explorer", "7zip"}
    windows_rows = {(row["case"], row["cabinet"], row["extractor"]): row for row in windows["rows"]}
    assert len(windows_rows) == 392
    assert all(windows_rows[(case, cabinet, extractor)]["result"] == "passed" and
               windows_rows[(case, cabinet, extractor)]["cabinetSha256"] == fingerprint
               for (case, cabinet), fingerprint in fingerprints.items()
               for extractor in windows["selectedExtractors"])
    bsdtar = load(bsdtar_path)
    assert bsdtar["schema"] == "filecat-cab-lzx-bsdtar/1"
    assert bsdtar["corpusSha256"] == record_hash and bsdtar["packetSha256"] == sha(packet)
    bsdtar_rows = {(row["case"], row["cabinet"]): row for row in bsdtar["rows"]}
    assert len(bsdtar_rows) == 98
    assert all(bsdtar_rows[key]["result"] == "passed" and
               bsdtar_rows[key]["cabinetSha256"] == fingerprint
               for key, fingerprint in fingerprints.items())

    speed = {}
    max_idle = 0.0
    g4a = g4b = g5b = g5c = True
    for window in (15, 21):
        for level in (2, 3):
            case = f"w{window}-l{level}-per-file"
            measured = report(speed_root / case / "report.json", record_hash, window, level, "per-file")
            for row in measured["Results"]:
                item = row["Items"][0]
                assert sha(speed_root / case / item / "filecat.cab") == fingerprints[(case, item)]
                seconds_per_mib = row["FileCatProcessorSeconds"] / (item_bytes[item] / MIB)
                max_idle = max(max_idle, row["MaxIdleSeconds"])
                speed[f"{case}-{item}"] = {"processorSeconds": row["FileCatProcessorSeconds"],
                                            "secondsPerMiB": seconds_per_mib,
                                            "maxIdleSeconds": row["MaxIdleSeconds"]}
                peaks.append(row["PeakWorkingSetBytes"])
                if level == 3: g4b &= seconds_per_mib <= 3
                else: g5c &= seconds_per_mib <= 1.5
            for shape in ("zero", "abc"):
                probe = load(synthetic_root / f"w{window}-l{level}-{shape}" / "report.json")
                assert probe["Schema"] == "filecat-cab-lzx-benchmark/1"
                assert probe["Scope"] == "synthetic-speed-input" and probe["Results"][0]["Items"] == [shape]
                assert probe["RecordSha256"].lower() == record_hash
                assert probe["ReferenceMakecabSha256"].lower() == PINNED_MAKECAB
                assert probe["ReferenceCabinetSha256"].lower() == PINNED_CABINET
                row = probe["Results"][0]
                seconds_per_mib = row["FileCatProcessorSeconds"] / 16
                max_idle = max(max_idle, row["MaxIdleSeconds"])
                speed[f"w{window}-l{level}-{shape}"] = {"processorSeconds": row["FileCatProcessorSeconds"],
                                                        "secondsPerMiB": seconds_per_mib,
                                                        "maxIdleSeconds": row["MaxIdleSeconds"]}
                peaks.append(row["PeakWorkingSetBytes"])
                if level == 3: g4b &= seconds_per_mib <= 3
                else: g5c &= seconds_per_mib <= 1.5
    corpus_bytes = sum(item_bytes.values())
    for level in (2, 3):
        case = f"w21-l{level}-solid"
        measured = report(speed_root / case / "report.json", record_hash, 21, level, "solid")
        assert sha(speed_root / case / "solid" / "filecat.cab") == fingerprints[(case, "solid")]
        row = measured["Results"][0]
        seconds_per_mib = row["FileCatProcessorSeconds"] / (corpus_bytes / MIB)
        max_idle = max(max_idle, row["MaxIdleSeconds"])
        speed[case] = {"processorSeconds": row["FileCatProcessorSeconds"],
                       "secondsPerMiB": seconds_per_mib, "maxIdleSeconds": row["MaxIdleSeconds"]}
        peaks.append(row["PeakWorkingSetBytes"])
        if level == 3: g4a = seconds_per_mib <= 2
        else: g5b = seconds_per_mib <= 0.5

    match = re.search(r"LZX retained arrays: (\d+) bytes; limit: (\d+) bytes", memory_log.read_text())
    assert match, "The memory test must report its measured arrays"
    arrays_bytes, arrays_limit = map(int, match.groups())
    assert arrays_limit == 80 * MIB
    memory_ok = arrays_bytes <= arrays_limit and max(peaks) < 192 * MIB and max_idle < 30
    gates = {"G-LZX-1": g1, "G-LZX-2": g2, "G-LZX-3": True,
             "G-LZX-4": g4a and g4b and memory_ok,
             "G-LZX-5": g5a and g5b and g5c and memory_ok}
    receipt = {"schema": "filecat-cab-lzx-gates/1", "scope": "owner-confirmed-six",
               "corpusRecordSha256": record_hash, "referenceMakecabSha256": PINNED_MAKECAB,
               "referenceCabinetSha256": PINNED_CABINET,
               "windowsExtractorReceiptSha256": sha(windows_path),
               "bsdtarReceiptSha256": sha(bsdtar_path), "bsdtarVersion": bsdtar["bsdtarVersion"],
               "bsdtarPacketSha256": sha(packet), "memoryTestLogSha256": sha(memory_log),
               "retainedArrayBytes": arrays_bytes, "maxPeakWorkingSetBytes": max(peaks),
               "maxIdleSeconds": max_idle,
               "size": sizes, "speed": speed, "gates": gates}
    output.write_text(json.dumps(receipt, indent=2) + "\n")
    print(json.dumps({"gates": gates, "retainedArrayBytes": arrays_bytes,
                      "maxPeakWorkingSetBytes": max(peaks), "receipt": str(output)}))
    return 0 if all(gates.values()) else 1


if __name__ == "__main__":
    if len(sys.argv) != 10:
        raise SystemExit("usage: verify_lzx_gates.py SIZE_ROOT SPEED_ROOT SYNTHETIC_ROOT CORPUS_RECORD "
                         "WINDOWS_RECEIPT BSDTAR_RECEIPT MEMORY_LOG BSDTAR_PACKET OUTPUT")
    sys.exit(main(*(Path(arg) for arg in sys.argv[1:])))
