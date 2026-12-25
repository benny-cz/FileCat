#!/usr/bin/env python3
"""Independently verify sealed native fuzz transports of one candidate-bound campaign (seal_fuzz_candidate_guest.py).

`verify IMAGE RUN TARGET MINIMUM_CPU_SECONDS CANDIDATE` checks one transport from its raw files: hashes, the candidate and
packet binding, the clean image, the canary and replay proof, the short run, exact synthetic seeds, required production
methods, instrumented types and the CPU floor. `campaign CANDIDATE LIST.json` verifies every listed transport and the plan's
format-release floors (13.6): at least 24 CPU-hours per format family and for the shared stateful/protocol/recovery
targets, and at least 2 CPU-hours in each target. `campaign CANDIDATE LIST.json TARGET...` holds only the named targets and
their families to the floors (a family repeated on a later candidate after a change to its code).
`campaign-mixed CANDIDATE LIST.json TARGET...` additionally admits prior candidate-bound transports with an exact Git
build-input diff and blob-bound, target-specific equivalence declaration for independent review. Test tooling, not an
application dependency.
"""

import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tarfile


ROOT = Path(__file__).resolve().parents[3]
EVIDENCE = ROOT / ".tmp/storage-evidence/ubuntu"
HOUR = 3600

# Each target's family, the production methods every short and long run must reach (substrings of the managed report's
# method names), and whether it binds the instrumented archive assembly as its secondary module.
TARGETS = {
    "tar-strict": ("tar", ("StrictTarCatalog::Read(", "StrictTarCatalog::CompareDecoder("), True),
    "member-keys": ("tar", ("ArchiveTarTransformPlan::Create(", "TarRewriteEngine::"), False),
    "create-inputs": ("tar", ("ArchiveTarTransformPlan::Create(", "TarRewriteEngine::", "ArchiveVerificationClient"), False),
    "update-changes": ("tar", ("ArchiveTarTransformPlan::Create(", "TarRewriteEngine::", "ArchiveVerificationClient"), False),
    "verify-output": ("tar", ("ArchiveVerificationClient", "StrictTarCatalog::Read("), False),
    "gzip-strict": ("compressed-streams", ("StrictGzipReadStream::.ctor(", "StrictGzipReadStream::Read("), True),
    "bzip2-strict": ("compressed-streams", ("StrictBzip2ReadStream::.ctor(", "StrictBzip2ReadStream::Read("), True),
    "zstd-strict": ("compressed-streams", ("StrictZstdReadStream::.ctor(", "StrictZstdReadStream::Read(", "ZstdFrameHeader::Read("), True),
    "standalone-streams": ("compressed-streams", ("ArchiveStandaloneTransformPlan::Create(", "StandaloneRewriteEngine::"), False),
    "sevenzip-strict": ("sevenzip", ("StrictSevenZipCatalog::Read(", "StrictSevenZipFraming::Read("), True),
    "sevenzip-password": ("sevenzip", ("StrictSevenZipCatalog::Read(", "StrictSevenZipFraming::Read(", "SevenZipReadPasswordSession::.ctor("), True),
    "sevenzip-writer": ("sevenzip", ("ArchiveSevenZipTransformPlan::Create(", "SevenZipRewriteEngine::", "StrictSevenZipCatalog::Read("), False),
    "rar5-strict": ("rar5", ("StrictRar5Catalog::Read(", "StrictRar5Framing::Read("), True),
    "rar5-password": ("rar5", ("StrictRar5Catalog::Read(", "StrictRar5Framing::Read(", "Rar5ReadPasswordSession::.ctor("), True),
    "rar5-writer": ("rar5", ("ArchiveRar5TransformPlan::Create(", "Rar5RewriteEngine::", "StrictRar5Catalog::Read("), False),
    "zip-archives": ("zip", ("ArchiveZipTransformPlan::Create(", "ZipRewriteEngine::", "StrictZipCatalog::"), False),
    "worker-frames": ("shared", ("ArchiveWorkerProtocol::Read(", "ArchiveWorkerSession"), False),
    "stream-faults": ("shared", ("ArchiveWorkerSession", "ArchiveTransformClient"), False),
    "repeated-cancel": ("shared", ("ArchiveWorkerSession", "ArchiveWorkerProtocol::Read("), False),
    "publication-races": ("shared", ("ArchiveNewFilePublication::", "JobJournal::"), False),
    "journal-state": ("shared", ("JobJournal::ReadRecords(", "ArchiveTransactionCollector::Read("), False),
    "journal-record": ("shared", ("JobJournal::ReadRecords(", "JobJournal::ReadBoundedLines("), False),
    "session-record": ("shared", ("EditSessionStore::ParseRecord(",), False),
    "capture-record": ("shared", ("EditSessionStore::ParseCaptureRecord(",), False),
    "save-copy-intent": ("shared", ("EditSaveCopyIntent::Decode(",), False),
    "save-copy-receipt": ("shared", ("EditSaveCopyRecord::Decode(",), False),
    "manifest-member": ("shared", ("ArchiveAssessmentWire::ReadMember(",), False),
    "cab-header": ("cab-read", ("CabHeader::Read(", "CabRules::ClassifyHeader(",
                                "CabRules::DamagedRuns(", "CabNames::Decode("), False),
    "cab-reader": ("cab-read", ("CabReader::", "CabFolderDecoder::ReadBlock("), True),
    "cab-set": ("cab-read", ("CabSetResolver::Resolve(",), True),
    "cab-mszip-decoder": ("cab-read", ("CabMszipDecoder::DecodeBlock(",), True),
    "cab-lzx-decoder": ("cab-read", ("CabLzxDecoder::DecodeBlock(",), True),
    "cab-lzx-tokens": ("cab-read", ("CabLzxDecoder::DecodeBlock(",), True),
    "cab-test": ("cab-read", ("CabTester::Run(",), True),
    "cab-inspector": ("cab-read", ("CabInspector::Inspect(", "CabAuthenticodeDigest::Compute("), False),
    "authenticode-signature": ("cab-read", ("AuthenticodeSignature::Read(",
                                          "CabAuthenticodeDigest::Compute("), False),
    "cab-trust-answer": ("cab-signature", ("SignatureTrustAnswer::TryParse(",
                                         "SignatureTrustAnswer::Format(", "CabInspector::TrustStatus("), False),
    "cab-strict-catalog": ("cab-write", ("StrictCabCatalog::Read(", "CabRules::ClassifyBlocks("), True),
    "cab-lzx-roundtrip": ("cab-write", ("CabLzxEncoder::Encode(", "CabLzxDecoder::DecodeBlock("), True),
    "cab-mszip-roundtrip": ("cab-write", ("CabMszipEncoder::EncodeFrame(", "CabMszipDecoder::DecodeBlock("), True),
    "cab-writer": ("cab-write", ("ArchiveCabTransformPlan::Create(", "CabRewriteEngine::Rebuild(",
                                   "StrictCabCatalog::Read("), True),
    "cab-plan-assessment": ("cab-write", ("ArchiveCabTransformPlan::Create(", "ArchiveCabFeatures::Validate(",
                                             "ArchiveCabMetadata::Decode("), False),
    "pe-cabinet-locator": ("cab-embedded", ("PeCabinetLocator::Find(",), True),
    "cfb-msi": ("cab-embedded", ("CompoundFileReader::", "MsiCabinetIndex::"), True),
    "cab-host-reader": ("cab-embedded", ("EmbeddedCabinetHostReader::",), True),
}
REQUIRED_TYPES = {
    "core": {"FileCat.Core.Archives.ArchiveWritePolicy", "FileCat.Core.Archives.ArchiveTransformWire",
             "FileCat.Core.Archives.ArchiveTarTransformPlan", "FileCat.Core.Archives.ArchiveWorkerProtocol",
             "FileCat.Core.Archives.ArchiveTransactionCollector", "FileCat.Core.Jobs.JobJournal",
             "FileCat.Core.Edit.EditSessionStore"},
    "tar": {"FileCat.Archives.Writing.StrictTarCatalog", "FileCat.Archives.Writing.StrictSevenZipCatalog",
            "FileCat.Archives.Writing.StrictRar5Catalog", "FileCat.Archives.Writing.StrictZipCatalog",
            "FileCat.Archives.Writing.TarRewriteEngine", "FileCat.Archives.Writing.SevenZipRewriteEngine",
            "FileCat.Archives.Writing.Rar5RewriteEngine", "FileCat.Archives.Writing.ZipRewriteEngine",
            "FileCat.Archives.Writing.StandaloneRewriteEngine", "FileCat.Archives.Writing.ArchiveTransformWorker"},
    "codecs": {"SharpCompress.Compressors.LZMA.LzmaStream", "SharpCompress.Compressors.BZip2.CBZip2InputStream",
               "SharpCompress.Compressors.Deflate.DeflateStream", "SharpCompress.Compressors.PPMd.PpmdStream",
               "SharpCompress.Compressors.ZStandard.Unsafe.Methods"},
}
REQUIRED_TYPES["core"].update({"FileCat.Core.Archives.Cab.CabHeader", "FileCat.Core.Archives.Cab.CabRules",
                               "FileCat.Core.Archives.Cab.CabNames", "FileCat.Core.Archives.Cab.CabSignatureLocator",
                               "FileCat.Core.Archives.Cab.CabAuthenticodeDigest",
                               "FileCat.Core.Inspect.AuthenticodeSignature", "FileCat.Core.Inspect.CabInspector"})
REQUIRED_TYPES["core"].add("FileCat.Core.Inspect.SignatureTrustAnswer")
REQUIRED_TYPES["core"].update({"FileCat.Core.Archives.ArchiveCabTransformPlan",
                               "FileCat.Core.Archives.ArchiveCabFeatures",
                               "FileCat.Core.Archives.ArchiveCabMetadata"})
REQUIRED_TYPES["tar"].update({"FileCat.Archives.Cab.PeCabinetLocator", "FileCat.Archives.Cab.CompoundFileReader",
                              "FileCat.Archives.Cab.MsiCabinetIndex", "FileCat.Archives.Cab.EmbeddedCabinetHostReader"})
REQUIRED_TYPES["tar"].update({"FileCat.Archives.Writing.CabMszipDecoder", "FileCat.Archives.Writing.CabLzxDecoder",
                              "FileCat.Archives.Writing.CabFolderDecoder", "FileCat.Archives.Cab.CabReader",
                              "FileCat.Archives.Cab.CabSetResolver", "FileCat.Archives.Cab.CabTester"})
REQUIRED_TYPES["tar"].update({"FileCat.Archives.Writing.StrictCabCatalog", "FileCat.Archives.Writing.CabLzxEncoder",
                              "FileCat.Archives.Writing.CabMszipEncoder", "FileCat.Archives.Writing.CabArchiveWriter",
                              "FileCat.Archives.Writing.CabRewriteEngine"})
# The runner's seed selection: request bytes for the structured targets, archives or records for the format/record readers.
SEED_EXTENSIONS = {"tar-strict": ".tar", "sevenzip-strict": ".7z", "sevenzip-password": ".7z", "rar5-strict": ".rar",
                   "rar5-password": ".rar", "gzip-strict": ".gz", "bzip2-strict": ".bz2", "zstd-strict": ".zst",
                   **{target: ".json" for target in ("session-record", "capture-record", "save-copy-intent",
                                                     "save-copy-receipt", "journal-record", "journal-state")}}
FAMILY_FLOORS = {"cab-signature": 2 * HOUR}
DEFAULT_FAMILY_FLOOR = 24 * HOUR
TARGET_FLOOR = 2 * HOUR
REACH_BY_FAMILY = {
    "shared": {"record-kind-9", "input-schema-4-attributes"},
    "cab-read": {"lzx-verbatim", "lzx-aligned", "lzx-uncompressed-across-frames",
                 "lzx-odd-uncompressed-at-frame-end", "lzx-e8-changed", "mszip-history",
                 "set-split-joined", "folder-cache", "test-checked", "test-decoded-only", "test-damaged"},
    "cab-embedded": {"host-resource", "host-overlay", "host-stream", "host-external", "host-budget"},
    "cab-write": {"frame-guard", "class-unchanged", "class-emptied", "class-touched", "rule-7",
                  "raw-and-encoded", *{"refusal-" + name for name in (
                      "InvalidHeader", "SetMember", "UnknownHeaderFlags", "ReservedFieldInUse",
                      "BrokenSignatureReference", "SignedWithExtraReserve", "TrailingData",
                      "TooManyCabFolders", "UnknownCompressionMethod", "UnknownCompressionBits",
                      "QuantumUnavailable", "NonStandardLayout", "InvalidArchive", "UnknownAttributes",
                      "NameNotUtf8", "UnsafeName", "NameClash", "OverlappingFiles", "UnownedBytes",
                      "OversizedBlock", "UnusedBlockBytes")}},
}
REACH_FLOOR = 1000


def sha(data):
    return hashlib.sha256(data).hexdigest()


def slow_only(artifacts):
    """libFuzzer saves an input slower than -report_slow_units (10 s) and keeps fuzzing: a report, not a failure."""
    return all(artifact["name"].startswith("slow-unit-") for artifact in artifacts)


def methods_reached(report, required):
    names = report["production_methods"]
    return all(any(fragment in name for name in names) for fragment in required)


def verify(image, run, target, minimum_cpu_seconds, candidate):
    family, required, secondary = TARGETS[target]
    path = EVIDENCE / (image + "-" + run + "-evidence.tar.gz")
    sidecar = json.loads(path.with_suffix(".json").read_text())
    assert path.stat().st_size == sidecar["bytes"] and sha(path.read_bytes()) == sidecar["sha256"]
    with tarfile.open(path, "r:gz") as archive:
        members = archive.getmembers()
        assert all(item.isfile() and not item.issym() and not item.islnk() and not item.name.startswith("/") and
                   ".." not in Path(item.name).parts for item in members)
        assert len({item.name for item in members}) == len(members)
        data = {item.name: archive.extractfile(item).read() for item in members}
    index = json.loads(data.pop("index.json"))
    assert (index["image"], index["run"], index["target"], index["minimum_cpu_seconds"], index["candidate"]) == \
        (image, run, target, minimum_cpu_seconds, candidate)
    rows = {row["path"]: row for row in index["files"]}
    assert set(rows) == set(data) and sum(len(value) for value in data.values()) <= 256 * 1048576
    for name, value in data.items():
        assert rows[name] == {"path": name, "bytes": len(value), "sha256": sha(value)}
    file = lambda name: data["image/" + name]
    prep = json.loads(file("preparation.json"))
    assert prep["candidate"] == candidate
    packets = [value for name, value in data.items() if name.startswith("packet/")]
    assert len(packets) == 1 and prep["packet_sha256"] == sha(packets[0])
    clean = prep["images"]["clean"]
    for name in ("FileCat.Core.dll", "FileCat.Archives.dll", "FileCat.SharpCompress.dll", "FileCat.ArchiveFuzzHarness.dll"):
        assert clean[name]["sha256"] == sha(file("clean/" + name)) and clean[name]["bytes"] == len(file("clean/" + name))
    # The packet holds exactly the image's harness and the sealer that sealed this transport; the instrumented product
    # copies differ from the recorded product files.
    with tarfile.open(fileobj=io.BytesIO(packets[0]), mode="r:gz") as packet:
        harness = packet.extractfile("harness/FileCat.ArchiveFuzzHarness.dll").read()
        sealer = packet.extractfile("source/seal_fuzz_candidate_guest.py").read()
    assert sha(harness) == clean["FileCat.ArchiveFuzzHarness.dll"]["sha256"]
    # The sealer shipped in the packet, or this repository's committed one (which also accepts slow-unit reports).
    # Hashed as the Linux guest sealed it: a Windows checkout of this repository may hold the script with CRLF endings.
    current = (Path(__file__).resolve().parent / "seal_fuzz_candidate_guest.py").read_bytes().replace(b"\r\n", b"\n")
    assert index["sealer_sha256"] in (sha(sealer), sha(current))
    for name in ("FileCat.Core.dll", "FileCat.Archives.dll", "FileCat.SharpCompress.dll"):
        assert prep["product_files"][name] != clean[name]["sha256"]
    for kind in ("core", "tar", "codecs"):
        types = json.loads(file(f"instrumented-types-{kind}-clean.json"))
        key = {"core": "instrumented_core_types", "tar": "instrumented_tar_types", "codecs": "instrumented_codec_types"}[kind]
        assert types == prep[key]["clean"] and REQUIRED_TYPES[kind].issubset(types)
        if kind == "tar" and family == "cab-write":
            assert {"FileCat.Archives.Writing.StrictCabCatalog", "FileCat.Archives.Writing.CabLzxEncoder",
                    "FileCat.Archives.Writing.CabMszipEncoder", "FileCat.Archives.Writing.CabArchiveWriter",
                    "FileCat.Archives.Writing.CabRewriteEngine"}.issubset(types)
    canary_name, replay_name, short_name = index["qualification_runs"]
    result = json.loads(file("runs/" + run + "/result.json"))
    canary = json.loads(file("runs/" + canary_name + "/result.json"))
    replay = json.loads(file("runs/" + replay_name + "/result.json"))
    short = json.loads(file("runs/" + short_name + "/result.json"))
    final = result["final_properties"]; report = result["managed_report"]
    assert result["terminal"] and not result.get("output_budget_failure") and slow_only(result["artifacts"])
    assert result["target"] == report["Target"] == target and result["phase"] == "clean"
    reach = report.get("reach")
    assert result.get("reach") == index.get("reach") == reach and isinstance(reach, dict)
    # Embedded targets can observe up to 64 cabinets or streams per input call.
    reach_per_call = 64 if target in ("pe-cabinet-locator", "cfb-msi", "cab-host-reader") else 1
    assert all(isinstance(name, str) and type(count) is int and 0 <= count <= report["Calls"] * reach_per_call
               for name, count in reach.items())
    assert set(reach).issubset(REACH_BY_FAMILY.get(family, set()))
    assert final["MainPID"] == "0" and final["Result"] == "success" and final["ExecMainStatus"] == "0"
    assert int(final["CPUUsageNSec"]) >= minimum_cpu_seconds * 10**9 and int(final["MemoryPeak"]) <= 1073741824
    assert report["Calls"] == report["Accepted"] + report["Refused"] and report["Calls"] > 0
    for item, phase in ((result, "clean"), (short, "clean"), (canary, "canary"), (replay, "canary")):
        images = prep["images"][phase]
        assert item["sha256"]["core"] == images["FileCat.Core.dll"]["sha256"] == item["managed_report"]["ModuleSha256"].lower()
        assert item["sha256"]["harness"] == images["FileCat.ArchiveFuzzHarness.dll"]["sha256"]
        assert item["sha256"]["archives"] == images["FileCat.Archives.dll"]["sha256"]
        assert item["sha256"]["codecs"] == images["FileCat.SharpCompress.dll"]["sha256"]
    # The intentional two-byte canary is found by the instrumented canary image and reproduced by its replay.
    assert all(item["target"] == "digest" and item["terminal"] and item["canary_two_byte"] and
               item["final_properties"]["Result"] == "exit-code" and item["final_properties"]["ExecMainStatus"] == "77" and
               any("ArchiveWritePolicy::ValidateDigest(" in name for name in item["managed_report"]["production_methods"])
               for item in (canary, replay))
    assert len(canary["artifacts"]) == 1 and canary["artifacts"][0]["bytes"] == 2
    crash = canary["artifacts"][0]
    assert sha(file("runs/" + canary_name + "/crashes/" + crash["name"])) == crash["sha256"]
    assert sha(file("runs/" + replay_name + "/replay-input")) == crash["sha256"]
    assert not replay["artifacts"] and replay["managed_report"]["Calls"] == 1
    assert short["target"] == target and short["terminal"] and slow_only(short["artifacts"]) and short["managed_report"]["Calls"] > 0
    assert short["final_properties"]["Result"] == "success" and short["final_properties"]["ExecMainStatus"] == "0"
    # Both runs reached the target's production entry points through the instrumented images.
    assert methods_reached(short["managed_report"], required) and methods_reached(report, required)
    if secondary:
        for item in (result, short):
            assert item["managed_report"]["SecondaryModuleSha256"].lower() == clean["FileCat.Archives.dll"]["sha256"]
    # Every synthetic seed of the image's folder entered both corpora, byte for byte.
    folder = {name.split("/")[-1]: value for name, value in data.items() if name.startswith(f"image/seeds-{target}/")}
    expected = {name: (len(value), sha(value)) for name, value in folder.items()
                if name != "manifest.json" and name.endswith(SEED_EXTENSIONS.get(target, ".bin"))}
    assert expected, "A campaign target needs its structured synthetic seeds"
    for item, name in ((result, run), (short, short_name)):
        assert {row["name"]: (row["bytes"], row["sha256"]) for row in item["extra_seeds"]} == expected
        for number, row in enumerate(item["extra_seeds"]):
            content = file("runs/" + name + f"/corpus/synthetic-{number:04d}")
            assert len(content) == row["bytes"] and sha(content) == row["sha256"]
    for name in (run, short_name):
        assert not any(key.startswith(f"image/runs/{name}/crashes/") and not key.split("/")[-1].startswith("slow-unit-") or
                       key.startswith(f"image/runs/{name}/dumps/") for key in data)
    return {"image": image, "run": run, "target": target, "family": family,
            "cpu_seconds": int(final["CPUUsageNSec"]) / 10**9, "executions": report["Calls"],
            "accepted": report["Accepted"], "refused": report["Refused"], "oracle_skipped": report.get("OracleSkipped", 0),
            "methods": len(report["production_methods"]), "seeds": len(expected), "slow_units": len(result["artifacts"]),
            "reach": reach,
            "transport_sha256": sidecar["sha256"]}


def summarize_campaign(candidate, rows, only=()):
    assert len({(row["image"], row["run"]) for row in rows}) == len(rows)
    unknown = sorted(set(only) - set(TARGETS))
    assert not unknown, f"unknown targets: {unknown}"
    held = {target: TARGETS[target] for target in (only or TARGETS)}
    families = {family for family, _, _ in held.values()}
    # A subset campaign covers whole families: every target of a named family is held to its floor.
    held = {target: value for target, value in TARGETS.items() if value[0] in families}
    assert all(row["target"] in held for row in rows), "a listed run is outside the named targets"
    by_target = {target: sum(row["cpu_seconds"] for row in rows if row["target"] == target) for target in held}
    by_family = {}
    for target, (family, _, _) in held.items():
        by_family[family] = by_family.get(family, 0) + by_target[target]
    short = sorted(target for target, seconds in by_target.items() if seconds < TARGET_FLOOR)
    low = sorted(family for family, seconds in by_family.items()
                 if seconds < FAMILY_FLOORS.get(family, DEFAULT_FAMILY_FLOOR))
    reach = {family: {name: sum(row["reach"].get(name, 0) for row in rows if row["family"] == family)
                      for name in names} for family, names in REACH_BY_FAMILY.items() if family in families}
    reach_low = {family: sorted(name for name, count in counts.items() if count < REACH_FLOOR)
                 for family, counts in reach.items()}
    reach_low = {family: names for family, names in reach_low.items() if names}
    return {"candidate": candidate, "transports": len(rows),
            "cpu_hours_by_family": {family: round(seconds / HOUR, 3) for family, seconds in by_family.items()},
            "cpu_hours_by_target": {target: round(seconds / HOUR, 3) for target, seconds in by_target.items()},
            "executions": sum(row["executions"] for row in rows), "targets_below_floor": short,
            "families_below_floor": low, "reach": reach, "reach_below_floor": reach_low,
            "floors_met": not short and not low and not reach_low, "runs": rows}


def campaign(candidate, listing, only=()):
    rows = [verify(item["image"], item["run"], item["target"], item["minimum_cpu_seconds"], candidate)
            for item in json.loads(Path(listing).read_text())]
    return summarize_campaign(candidate, rows, only)


# This is the build closure of the candidate fuzz harness. Its csproj links only these Core test helpers; unrelated
# Core.Tests files and App changes are not compiled into the fuzz image. A changed csproj is itself an input change.
LINKED_FIXTURES = {"CabTestBuilder.cs", "CabFixtureInputs.cs", "CabFixtures.cs", "CabTestParser.cs",
                   "LzxTestStream.cs", "DeflateTestBits.cs", "CabSignedFixture.cs", "PeTestBuilder.cs",
                   "CompoundFileTestWriter.cs", "MsiTestTableWriter.cs"}
LINKED_FIXTURE_PATHS = {"tests/FileCat.Core.Tests/" + name for name in LINKED_FIXTURES}
BUILD_INPUTS = {"Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
                "global.json", "NuGet.Config",
                # eng/localization/tool compiles this file too.
                "src/FileCat.Terminal/CellWidth.cs"}
BUILD_INPUT_PREFIXES = ("src/FileCat.Core/", "src/FileCat.Archives/", "src/FileCat.Archives.Rar15/",
                        "src/FileCat.Archives.Writing/", "src/ThirdParty/SharpCompress/",
                        "eng/validation/archive-writing/ArchiveFuzzHarness/",
                        # The libraries embed their messages, which eng/localization/tool compiles from these.
                        "eng/localization/", "lang/")


def fuzz_build_input(path):
    return (path in BUILD_INPUTS or path.startswith(BUILD_INPUT_PREFIXES) or
            path in LINKED_FIXTURE_PATHS)


def git(*args):
    return subprocess.check_output(["git", "-C", str(ROOT), *args])


def commit(commit_id):
    if len(commit_id) != 40 or any(char not in "0123456789abcdef" for char in commit_id):
        raise ValueError("A candidate commit must be a full lowercase SHA-1")
    return git("rev-parse", "--verify", commit_id + "^{commit}").decode().strip()


def input_equivalence(tested, candidate, declared):
    """Bind a per-target, reviewable exception to the exact Git diff and both blob identities.

    The declaration records a human rationale; this function verifies identity and completeness, not whether that
    rationale is true. An independent implementation review must decide that before a release gate passes.
    """
    assert commit(tested) == tested and commit(candidate) == candidate
    subprocess.run(["git", "-C", str(ROOT), "merge-base", "--is-ancestor", tested, candidate], check=True)
    changed = sorted(path.decode("utf-8", "surrogateescape") for path in
                     git("diff", "--name-only", "-z", "--no-renames", tested, candidate).split(b"\0") if path)
    inputs = sorted(path for path in changed if fuzz_build_input(path))
    if not isinstance(declared, list) or any(not isinstance(item, dict) for item in declared):
        raise ValueError("Input equivalence must list exact changed build inputs")
    assert len({item.get("path") for item in declared}) == len(declared)
    assert sorted(item.get("path") for item in declared) == inputs, "unreviewed fuzz build-input change"
    for item in declared:
        assert isinstance(item.get("reason"), str) and len(item["reason"].strip()) >= 20
        for key, revision in (("testedBlob", tested), ("candidateBlob", candidate)):
            blob = git("rev-parse", revision + ":" + item["path"]).decode().strip()
            assert item.get(key) == blob, "equivalence blob changed"
    return {"testedCommit": tested, "candidateCommit": candidate, "changedPaths": changed,
            "changedBuildInputs": inputs, "declaredBuildInputs": declared,
            "independentReviewRequired": bool(inputs)}


def mixed_campaign(candidate, listing, only=()):
    assert commit(candidate) == candidate
    packet = json.loads(Path(listing).read_text())
    assert packet["schema"] == "filecat-fuzz-mixed-candidate/1" and packet["candidate"] == candidate
    assert isinstance(packet["runs"], list) and packet["runs"]
    rows, equivalence = [], []
    for item in packet["runs"]:
        tested = item["testedCommit"]
        row = verify(item["image"], item["run"], item["target"], item["minimum_cpu_seconds"], tested)
        audit = input_equivalence(tested, candidate, item["changedBuildInputs"])
        rows.append({**row, "testedCommit": tested})
        equivalence.append({"target": item["target"], "run": item["run"], **audit})
    result = summarize_campaign(candidate, rows, only)
    result["inputEquivalence"] = equivalence
    result["independentReviewRequired"] = any(item["independentReviewRequired"] for item in equivalence)
    return result


if __name__ == "__main__":
    if sys.argv[1:2] == ["verify"] and len(sys.argv) == 7:
        print(json.dumps(verify(sys.argv[2], sys.argv[3], sys.argv[4], int(sys.argv[5]), sys.argv[6]), indent=2))
    elif sys.argv[1:2] == ["campaign"] and len(sys.argv) >= 4:
        print(json.dumps(campaign(sys.argv[2], sys.argv[3], sys.argv[4:]), indent=2))
    elif sys.argv[1:2] == ["campaign-mixed"] and len(sys.argv) >= 4:
        print(json.dumps(mixed_campaign(sys.argv[2], sys.argv[3], sys.argv[4:]), indent=2))
    else:
        raise SystemExit("usage: verify IMAGE RUN TARGET MINIMUM_CPU_SECONDS CANDIDATE | "
                         "campaign CANDIDATE LIST.json [TARGET...] | campaign-mixed CANDIDATE LIST.json [TARGET...]")
