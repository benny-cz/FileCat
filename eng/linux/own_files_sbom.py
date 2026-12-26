#!/usr/bin/env python3
"""Write the SPDX 2.3 SBOM of a Linux package that holds only FileCat's own files, with no third-party component.

    own_files_sbom.py --tree TREE --package NAME --format deb|rpm --version VERSION --source COMMIT --created ISO_TIME \
        --tool SCRIPT --output FILE  FILE_IN_THE_PACKAGE...

TREE is the package's unpacked content, whose files must be exactly the ones named. The packages with .NET payloads
have their SBOMs from eng/ArtifactSbom.
"""

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os


def document(args):
    names = sorted(os.path.relpath(os.path.join(folder, name), args.tree).replace(os.sep, "/")
                   for folder, _, found in os.walk(args.tree) for name in found)
    if names != sorted(args.files):
        raise SystemExit(f"The {args.package} {args.format} holds {names}, not {sorted(args.files)}.")
    files = []
    for number, name in enumerate(names, 1):
        path = os.path.join(args.tree, name)
        if os.path.islink(path):
            raise SystemExit(f"{name} is a link; its target would go unrecorded.")
        with open(path, "rb") as stream:
            data = stream.read()
        files.append({"fileName": "./" + name, "SPDXID": f"SPDXRef-File-{number}",
                      "checksums": [{"algorithm": "SHA1", "checksumValue": hashlib.sha1(data).hexdigest()},
                                    {"algorithm": "SHA256", "checksumValue": hashlib.sha256(data).hexdigest()}],
                      "licenseConcluded": "MIT", "copyrightText": "NOASSERTION"})
    # SPDX's verification code: the SHA-1 of the files' sorted SHA-1 values.
    code = hashlib.sha1("".join(sorted(file["checksums"][0]["checksumValue"] for file in files)).encode()).hexdigest()
    # SPDX times are UTC; git gives the committer's offset.
    created = datetime.fromisoformat(args.created).astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    package = f"SPDXRef-Package-{args.package}"
    return {
        "spdxVersion": "SPDX-2.3", "dataLicense": "CC0-1.0", "SPDXID": "SPDXRef-DOCUMENT",
        "name": f"{args.package} {args.version} {args.format.upper() if args.format == 'rpm' else '.deb'}",
        "documentNamespace": f"https://www.filecat.eu/spdx/{args.package}-{args.format}/{args.version}/{args.source}",
        "creationInfo": {"created": created, "creators": [f"Tool: {args.tool}"],
                         "comment": "Source commit " + args.source},
        "packages": [{"name": args.package, "SPDXID": package, "versionInfo": args.version,
                      "supplier": "Organization: FileCat", "downloadLocation": "NOASSERTION", "filesAnalyzed": True,
                      "licenseConcluded": "MIT", "licenseDeclared": "MIT", "copyrightText": "NOASSERTION",
                      "hasFiles": [file["SPDXID"] for file in files],
                      "packageVerificationCode": {"packageVerificationCodeValue": code}}],
        "files": files,
        "relationships": [{"spdxElementId": "SPDXRef-DOCUMENT", "relationshipType": "DESCRIBES",
                           "relatedSpdxElement": package}],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--tree", required=True)
    parser.add_argument("--package", required=True)
    parser.add_argument("--format", required=True, choices=("deb", "rpm"))
    parser.add_argument("--version", required=True)
    parser.add_argument("--source", required=True)
    parser.add_argument("--created", required=True)
    parser.add_argument("--tool", required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("files", nargs="+")
    args = parser.parse_args()
    text = json.dumps(document(args), indent=2) + "\n"
    with open(args.output, "x", encoding="utf-8") as stream:
        stream.write(text)


if __name__ == "__main__":
    main()
