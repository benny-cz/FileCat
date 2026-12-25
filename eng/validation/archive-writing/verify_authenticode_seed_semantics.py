#!/usr/bin/env python3
"""Check CAB signature fuzz seeds despite the fixture's random signer.

Usage: verify_authenticode_seed_semantics.py TRANSPORT.tar.gz SEEDS.tar.gz [cab-inspector]

CabSignedFixture creates a new RSA key and time-bounded certificate in each
process. The signed seeds therefore cannot pass byte parity between
independent make-worker-seeds processes. This check confines the difference to
the appended DER signature, and checks the signed cabinet body, the two blob
seeds, and the embedded cabinet digest independently on both sides.
"""

import hashlib
import json
from pathlib import Path
import struct
import sys
import tarfile


TARGET = "authenticode-signature"
BASE_NAMES = {"signed-cab.bin", "signed-blob.bin", "unsigned.bin", "asn.bin"}
PE_NAMES = {"signed-blob-pe.bin", "signed-pe-table.bin", "signed-pe-nine.bin"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def seeds(archive, prefix):
    found = {}
    for member in archive:
        if not member.name.startswith(prefix):
            continue
        name = member.name[len(prefix):]
        if not name and member.isdir():
            continue
        require(member.isfile() and not member.issym() and not member.islnk()
                and name in BASE_NAMES | PE_NAMES and name not in found and member.size <= 1024 * 1024,
                "Unexpected or duplicate signature seed: " + member.name)
        data = archive.extractfile(member).read()
        require(len(data) == member.size, "Truncated signature seed: " + member.name)
        found[name] = data
    names = set(found)
    require(BASE_NAMES <= names and
            ("signed-blob-pe.bin" in names) != ("signed-pe-table.bin" in names) and
            ("signed-pe-nine.bin" not in names or "signed-pe-table.bin" in names) and
            len(names) == len(BASE_NAMES) + 1 + ("signed-pe-nine.bin" in names),
            "Incomplete signature seed inventory")
    return found


def inspector_seeds(archive, prefix):
    found = {}
    for member in archive:
        if not member.name.startswith(prefix):
            continue
        name = member.name[len(prefix):]
        if not name and member.isdir():
            continue
        require(member.isfile() and not member.issym() and not member.islnk()
                and name.endswith(".bin") and "/" not in name and "\\" not in name
                and name not in found and member.size <= 1024 * 1024,
                "Unexpected or duplicate inspector seed: " + member.name)
        data = archive.extractfile(member).read()
        require(len(data) == member.size, "Truncated inspector seed: " + member.name)
        found[name] = data
    require("signed.bin" in found and len(found) == 18, "Incomplete inspector seed inventory")
    return found


def der_payload(blob):
    require(len(blob) >= 2 and blob[0] == 0x30, "Signature is not a DER SEQUENCE")
    length = blob[1]
    head = 2
    if length & 0x80:
        count = length & 0x7f
        require(1 <= count <= 4 and len(blob) >= 2 + count and blob[2] != 0,
                "Invalid DER length")
        length = int.from_bytes(blob[2:2 + count], "big")
        require(length >= 128, "Nonminimal DER length")
        head += count
    end = head + length
    require(end <= len(blob) and len(blob) - end < 8 and not any(blob[end:]),
            "Signature DER length or alignment is invalid")
    return blob[:end]


def cab_signature(cab):
    require(len(cab) >= 60, "Signed CAB seed is too short")
    require(cab[:4] == b"MSCF" and cab[40:44] == b"\x00\x00\x10\x00"
            and struct.unpack_from("<H", cab, 36)[0] == 20
            and struct.unpack_from("<H", cab, 30)[0] & 4,
            "Signed CAB header is invalid")
    size = struct.unpack_from("<I", cab, 8)[0]
    offset = struct.unpack_from("<I", cab, 44)[0]
    length = struct.unpack_from("<I", cab, 48)[0]
    require(60 <= size == offset < len(cab) and 2 <= length <= 4 * 1024 * 1024
            and offset + length == len(cab) and length % 8 == 0,
            "CAB signature bounds are invalid")
    blob = cab[offset:]
    der = der_payload(blob)
    digest = hashlib.sha256(cab[:4] + cab[8:36] + cab[40:42] + cab[60:offset]).digest()
    require(der.count(digest) == 1, "Signature lacks the cabinet body digest")
    link = hashlib.sha256(cab[8:12]).digest()
    require(der.count(link) == 1, "Signature lacks the cabinet length link")
    # The signature offset and length depend on the signer envelope. All other
    # cabinet bytes must be identical across the two independently generated seeds.
    normalized_body = cab[:44] + bytes(8) + cab[52:offset]
    return normalized_body, blob, {"cabSha256": sha(cab), "blobSha256": sha(blob),
                                   "cabinetDigest": digest.hex(), "derBytes": len(der)}


def signed_cab(rows):
    marked = rows["signed-cab.bin"]
    require(len(marked) >= 61 and marked[0] == 1, "Signed CAB seed mode is invalid")
    normalized_body, blob, details = cab_signature(marked[1:])
    require(rows["signed-blob.bin"] == b"\x00" + blob,
            "Signed blob seed does not match the CAB signature area")
    if "signed-blob-pe.bin" in rows:
        require(rows["signed-blob-pe.bin"] == b"\x02" + blob,
                "Historical PE-mode blob does not match the CAB signature area")
    else:
        def table_matches(name, count):
            table_seed = rows[name]
            require(len(table_seed) >= 17 and table_seed[0] == 2,
                    "PE certificate table seed has the wrong mode")
            table = table_seed[1:]
            entry = (len(blob) + 8 + 7) & ~7
            require(len(table) == entry * count, "PE certificate table has the wrong entry count")
            for at in range(0, len(table), entry):
                length, revision, kind = struct.unpack_from("<IHH", table, at)
                require(length == len(blob) + 8 and revision == 0x200 and kind == 2
                        and table[at + 8:at + 8 + len(blob)] == blob
                        and not any(table[at + 8 + len(blob):at + entry]),
                        "PE certificate table entry differs from the CAB signature")
        table_matches("signed-pe-table.bin", 2)
        if "signed-pe-nine.bin" in rows:
            table_matches("signed-pe-nine.bin", 9)
    return normalized_body, details


def compare(transport, generated, target=TARGET):
    require(target in (TARGET, "cab-inspector"), "Unknown semantic seed target")
    read_seeds = inspector_seeds if target == "cab-inspector" else seeds
    with tarfile.open(transport, "r:gz") as archive:
        index = json.load(archive.extractfile("index.json"))
        require(index["target"] == target, "Transport names another target")
        recorded = read_seeds(archive, f"image/seeds-{target}/")
    with tarfile.open(generated, "r:gz") as archive:
        fresh = read_seeds(archive, f"seeds-{target}/")
    require(set(recorded) == set(fresh), "The signature seed names changed")
    signed = ({"signed.bin"} if target == "cab-inspector" else
              {"signed-cab.bin", "signed-blob.bin"} | (set(recorded) & PE_NAMES))
    require(all(recorded[name] == fresh[name] for name in set(recorded) - signed),
            "A deterministic signature seed changed")
    changed = {name for name in recorded if recorded[name] != fresh[name]}
    require(changed == signed, "The signed-seed difference is not the expected one")
    if target == "cab-inspector":
        recorded_body, _, recorded_signature = cab_signature(recorded["signed.bin"])
        fresh_body, _, fresh_signature = cab_signature(fresh["signed.bin"])
    else:
        recorded_body, recorded_signature = signed_cab(recorded)
        fresh_body, fresh_signature = signed_cab(fresh)
    require(recorded_body == fresh_body, "The signed CAB body changed")
    return {"schema": "filecat-fuzz-authenticode-seed-semantics/1" if target == TARGET else
            "filecat-fuzz-inspector-seed-semantics/1",
            "target": target, "candidate": index["candidate"], "image": index["image"],
            "transportSha256": sha(Path(transport).read_bytes()),
            "seedArchiveSha256": sha(Path(generated).read_bytes()),
            "byteIdentical": False, "signatureOnlyDifferences": sorted(changed),
            "normalizedBodySha256": sha(recorded_body),
            "recorded": recorded_signature, "generated": fresh_signature,
            "semanticMatch": True}


def main():
    if len(sys.argv) not in (3, 4):
        raise SystemExit("usage: verify_authenticode_seed_semantics.py TRANSPORT.tar.gz SEEDS.tar.gz [cab-inspector]")
    print(json.dumps(compare(sys.argv[1], sys.argv[2], sys.argv[3] if len(sys.argv) == 4 else TARGET), indent=2))


if __name__ == "__main__":
    main()
