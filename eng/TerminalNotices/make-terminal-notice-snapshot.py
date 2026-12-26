"""Write or check licenses/terminal-dependencies, the reviewed notice snapshot of the filecat-tui payload, or with
--host windows licenses/terminal-windows-dependencies, the snapshot of the Windows console payload (filecat-tui.exe).

The snapshot has the schema of licenses/dependencies (eng/DependencyNotices and eng/ArtifactSbom read both), but its
package set is exactly the terminal host's lock (src/FileCat.Terminal.CompatHost/packages.lock.json, or the Windows host's
src/FileCat.Terminal.WindowsHost/packages.lock.json), which the notice tool requires. For each package it retains the license and notice members of the restored NuGet archive. A package
whose archive carries no license text gets the license file of its package-declared source repository at the declared
commit. A package that declares no source commit gets the exact SPDX reference text of its NuGet license expression,
next to its NuGet copyright declaration, as the desktop snapshot does for LTRData.Extensions. The .NET runtime and
apphost pack records and texts are copied from the desktop snapshot: both payloads use the same serviced runtime.

    python eng/TerminalNotices/make-terminal-notice-snapshot.py            # write (fetches upstream texts)
    python eng/TerminalNotices/make-terminal-notice-snapshot.py --check    # verify, offline
    python eng/TerminalNotices/make-terminal-notice-snapshot.py --host windows [--check]

Writing the Windows snapshot reuses an upstream text the Linux snapshot already retains for the same commit.

Nothing a package contains is executed.
"""
import argparse, base64, hashlib, json, os, re, shutil, sys, urllib.error, urllib.parse, urllib.request, xml.etree.ElementTree as ET, zipfile
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument('--repo', type=Path, default=Path(__file__).resolve().parents[2])
parser.add_argument('--nuget', type=Path, default=Path(os.environ.get('NUGET_PACKAGES') or Path.home() / '.nuget' / 'packages'))
parser.add_argument('--check', action='store_true', help='verify the committed snapshot against the lock and archives')
parser.add_argument('--host', choices=['linux', 'windows'], default='linux', help='which terminal payload the snapshot is for')
args = parser.parse_args()
repo = args.repo.resolve()
WINDOWS = args.host == 'windows'
LOCK = repo / ('src/FileCat.Terminal.WindowsHost/packages.lock.json' if WINDOWS else 'src/FileCat.Terminal.CompatHost/packages.lock.json')
DESKTOP = repo / 'licenses/dependencies'
LINUX_OUT = repo / 'licenses/terminal-dependencies'
OUT = repo / ('licenses/terminal-windows-dependencies' if WINDOWS else 'licenses/terminal-dependencies')
OUT_NAME = OUT.relative_to(repo).as_posix()
HOST_PROJECT = 'FileCat.Terminal.WindowsHost (filecat-tui.exe)' if WINDOWS else 'FileCat.Terminal.CompatHost (filecat-tui)'

SPDX_REVISION = 'f715b3660bb164c3d0b81cba9ce94e3c558c4048'
# Root members of a NuGet archive that are license or notice texts.
NOTICE_MEMBER = re.compile(r'^(licen[cs]e|notice|third-party-notices|thirdpartynotices|copying)(\.(txt|md))?$', re.I)
# The license file names tried, in order, at a package-declared source commit.
UPSTREAM_NAMES = ['LICENSE', 'LICENSE.txt', 'LICENSE.TXT', 'LICENSE.md', 'license.txt', 'License.md', 'License.txt', 'COPYING']
# TextMateSharp.Grammars 2.0.5 declares the commit of TextMateSharp 2.0.5 but no repository URL.
INFERRED_REPOSITORY = {('TextMateSharp.Grammars', '2.0.5'): ('https://github.com/danipen/TextMateSharp', 'TextMateSharp 2.0.5, which declares the same commit')}
# Texts a reviewer must read in full before an artifact claims complete notices.
KNOWN_GAPS = [
    {'ID': 'TextMateSharp.Grammars', 'Version': '2.0.5',
     'Gap': 'The assembly embeds TextMate grammar and theme resources taken from other projects (mostly Visual Studio Code '
            'extensions). The snapshot retains the repository license only; the per-grammar license and notice texts are '
            'not yet inventoried.'},
]

def sha256(data): return hashlib.sha256(data).hexdigest()
def git_blob(data): return hashlib.sha1(b'blob %d\0' % len(data) + data).hexdigest()
def fail(message): sys.exit('make-terminal-notice-snapshot: ' + message)

lock = json.loads(LOCK.read_text(encoding='utf-8'))
locked = {}
for framework in lock['dependencies'].values():
    for name, entry in framework.items():
        if entry['type'].lower() == 'project': continue
        identity = (entry['resolved'], entry['contentHash'])
        if locked.setdefault(name, identity) != identity: fail(f'{name} resolves differently across lock frameworks')
desktop = json.loads((DESKTOP / 'index.json').read_text(encoding='utf-8'))
desktop_files = {f['Path']: f for f in desktop['Files']}
desktop_packages = {(p['ID'].lower(), p['Version']): p for p in desktop['Packages']}

files, packages = {}, []
written = {}

def retain(path, data, record):
    if path in written and written[path] != data: fail(f'two different texts would be retained as {path}')
    written[path] = data
    record = dict(Path=path, Bytes=len(data), SHA256=sha256(data), **record)
    if path in files and files[path] != record: fail(f'conflicting records for {path}')
    files[path] = record

def fetch(owner, name, commit, path):
    url = f'https://raw.githubusercontent.com/{owner}/{name}/{commit}/{path}'
    try:
        with urllib.request.urlopen(url, timeout=30) as response: return response.read()
    except urllib.error.HTTPError as error:
        if error.code == 404: return None
        raise

def upstream_license(package_id, version, url, commit):
    match = re.match(r'^https://github\.com/([^/]+)/([^/]+?)(?:\.git)?/?$', url or '')
    if not match: fail(f'{package_id} {version} declares no GitHub source repository: {url}')
    owner, name = match.groups()
    retained = OUT / 'upstream' / owner / name / commit
    if args.check:
        found = [p for p in sorted(retained.glob('*')) if p.is_file()] if retained.is_dir() else []
        if not found: return None  # the declared tree has no license file; index.json says which text stands in
        if len(found) != 1: fail(f'{package_id} {version}: expected one retained upstream license in {retained}')
        source_path, data = found[0].name, found[0].read_bytes()
    else:
        reused = LINUX_OUT / 'upstream' / owner / name / commit
        found = [p for p in sorted(reused.glob('*')) if p.is_file()] if WINDOWS and reused.is_dir() else []
        if len(found) == 1:
            source_path, data = found[0].name, found[0].read_bytes()
        else:
            for source_path in UPSTREAM_NAMES:
                data = fetch(owner, name, commit, source_path)
                if data is not None: break
            else: return None
    path = f'upstream/{owner}/{name}/{commit}/{source_path}'
    retain(path, data, dict(Source='Package-declared upstream Git source', Repository=f'{owner}/{name}', Revision=commit,
                            SourcePath=source_path, GitBlobSHA1=git_blob(data),
                            SourceURL=f'https://github.com/{owner}/{name}/blob/{commit}/{source_path}'))
    return path

for package_id in sorted(locked, key=str.lower):
    version, content_hash = locked[package_id]
    folder = args.nuget / package_id.lower() / version
    archive = folder / f'{package_id.lower()}.{version}.nupkg'
    metadata = folder / '.nupkg.metadata'
    if not archive.is_file() or not metadata.is_file(): fail(f'{package_id} {version} is not restored in {args.nuget}')
    archive_bytes = archive.read_bytes()
    if json.loads(metadata.read_text(encoding='utf-8'))['contentHash'] != content_hash:
        fail(f'{package_id} {version}: the restored content hash differs from the lock')
    sha512_file = Path(str(archive) + '.sha512')
    if sha512_file.read_text().strip() != base64.b64encode(hashlib.sha512(archive_bytes).digest()).decode():
        fail(f'{package_id} {version}: the archive differs from its restore-time SHA-512')
    archive_sha256 = sha256(archive_bytes)
    with zipfile.ZipFile(archive) as z:
        members = {m.filename: m for m in z.infolist()}
        nuspec_name = [n for n in members if '/' not in n and n.endswith('.nuspec')]
        if len(nuspec_name) != 1: fail(f'{package_id} {version} has no single nuspec')
        root = ET.fromstring(z.read(nuspec_name[0]))
        ns = {'n': root.tag[1:].split('}')[0]} if root.tag.startswith('{') else {'n': ''}
        meta = root.find('n:metadata', ns)
        def element(tag):
            found = meta.find(f'n:{tag}', ns)
            return found
        license_element = element('license')
        repository_element = element('repository')
        copyright_element = element('copyright')
        license_declaration = {'Text': license_element.text if license_element is not None else None,
                               'Attributes': dict(license_element.attrib) if license_element is not None else {}}
        repository_declaration = {'Text': repository_element.text if repository_element is not None else None,
                                  'Attributes': dict(repository_element.attrib) if repository_element is not None else {}}
        declared_file = license_element.text if license_element is not None and license_element.get('type') == 'file' else None
        retained = []
        for member in sorted(members):
            unescaped = urllib.parse.unquote(member)
            if member.endswith('/') or not (('/' not in unescaped and NOTICE_MEMBER.match(unescaped)) or unescaped == declared_file):
                continue
            data = z.read(member)
            path = f'nuget/{package_id.lower()}/{version}/{unescaped}'
            retain(path, data, dict(Source='NuGet archive member', ArchiveMember=unescaped, PackageID=package_id.lower(),
                                    PackageVersion=version, PackageArchiveSHA256=archive_sha256))
            retained.append(path)
    entry = {'ID': package_id, 'Version': version, 'NuGetContentHash': content_hash, 'PackageArchiveSHA256': archive_sha256,
             'NuGetLicenseDeclaration': license_declaration, 'NuGetRepositoryDeclaration': repository_declaration}
    if copyright_element is not None and copyright_element.text: entry['NuGetCopyrightDeclaration'] = copyright_element.text
    has_license = any(re.match(r'^(licen[cs]e|copying)', Path(p).name, re.I) for p in retained) or declared_file is not None
    if has_license:
        entry['Coverage'] = 'nuget-files-retained'
    else:
        attributes = repository_declaration['Attributes']
        commit = attributes.get('commit')
        url = attributes.get('url')
        if commit and not url and (package_id, version) in INFERRED_REPOSITORY:
            url, reason = INFERRED_REPOSITORY[(package_id, version)]
            entry['RepositoryURLInferredFrom'] = reason
        upstream = upstream_license(package_id, version, url, commit) if commit and re.fullmatch(r'[0-9a-f]{40}', commit) else None
        if upstream is not None:
            retained.append(upstream)
            entry['Coverage'] = 'nuget-notice-and-declared-source-license-retained' if retained[:-1] else 'declared-source-license-retained'
        else:
            if commit: entry['DeclaredSourceTreeHasNoLicenseFile'] = True
            expression = license_declaration['Text']
            if license_declaration['Attributes'].get('type') != 'expression' or not re.fullmatch(r'[A-Za-z0-9.-]+', expression or ''):
                fail(f'{package_id} {version} declares neither a source commit nor a single-license expression')
            reference = f'spdx/{expression}/{SPDX_REVISION}/{expression}.txt'
            if reference not in desktop_files: fail(f'{package_id} {version}: no reviewed SPDX text for {expression}')
            retain(reference, (DESKTOP / reference).read_bytes(),
                   {k: v for k, v in desktop_files[reference].items() if k not in ('Path', 'Bytes', 'SHA256')})
            retained.append(reference)
            entry['LicenseReference'] = {'Identifier': expression, 'NuGetReferenceURL': f'https://licenses.nuget.org/{expression}',
                                         'SPDXRepository': 'spdx/license-list-data', 'SPDXRevision': SPDX_REVISION,
                                         'SPDXSourcePath': f'text/{expression}.txt', 'SHA256': files[reference]['SHA256']}
            entry['Coverage'] = 'nuget-spdx-expression-reference-text-retained'
    entry['RetainedNoticePaths'] = retained
    entry['FullTextRetained'] = not any(g['ID'] == package_id and g['Version'] == version for g in KNOWN_GAPS)
    # Build targets can add references and payload files outside the ordinary NuGet runtime assets. Preserve the
    # desktop snapshot's reviewed package-to-file attribution only for the exact archive restored for this host.
    reviewed = desktop_packages.get((package_id.lower(), version))
    if reviewed and reviewed['NuGetContentHash'] == content_hash and reviewed['PackageArchiveSHA256'] == archive_sha256:
        for field in ('ReferenceComponents', 'UnlistedPayloadFiles'):
            if field in reviewed:
                entry[field] = reviewed[field]
    packages.append(entry)

# The serviced .NET runtime and apphost packs: the desktop snapshot's reviewed records and texts.
for runtime in desktop['RuntimePacks']:
    for path in runtime['RetainedNoticePaths']:
        retain(path, (DESKTOP / path).read_bytes(), {k: v for k, v in desktop_files[path].items() if k not in ('Path', 'Bytes', 'SHA256')})

index = {
    'SchemaVersion': 1,
    'Scope': f'Resolved {HOST_PROJECT} NuGet graph, including RID alternatives; this is not a list '
             'of components actually shipped in each terminal artifact',
    'Generator': 'eng/TerminalNotices/make-terminal-notice-snapshot.py',
    'Files': sorted(files.values(), key=lambda f: f['Path']),
    'Packages': packages,
    'KnownFullTextGaps': KNOWN_GAPS,
    'NuGetMetadataSourceRevisionsProveReproducibleBinaries': False,
    'NativeRuntimeAppImageAndInstallerNoticesComplete': False,
    'OSIEligibilityQualified': False,
    'FullArtifactSBOMOrCandidateQualified': False,
    'RuntimePacks': desktop['RuntimePacks'],
    'ExactRuntimePackTextBytesRetained': True,
    'AppHostPacks': desktop['AppHostPacks'],
}
readme = (repo / 'eng/TerminalNotices/snapshot-README.md').read_bytes()
encoded = (json.dumps(index, indent=1, ensure_ascii=False) + '\n').encode('utf-8')

# The notices file every terminal payload carries beside its licenses folder: one row per resolved package.
runtime_version = desktop['RuntimePacks'][0]['Version']
rows = [f'| .NET runtime and libraries | {runtime_version} | MIT | `licenses/dependencies/runtime/` (the pack for the payload\'s RID) |',
        f'| .NET application host (`Microsoft.NETCore.App.Host.<rid>`) | {runtime_version} | MIT | the runtime pack\'s texts |']
for entry in packages:
    declared = entry['NuGetLicenseDeclaration']['Text'] or 'see retained text'
    texts = ', '.join(f'`licenses/dependencies/{p}`' for p in entry['RetainedNoticePaths'])
    rows.append(f"| {entry['ID']} | {entry['Version']} | {declared} | {texts} |")
gaps = '\n'.join(f"- {g['ID']} {g['Version']}: {g['Gap']}" for g in KNOWN_GAPS)
title = 'FileCat terminal frontend for the Windows console (filecat-tui.exe)' if WINDOWS else 'FileCat terminal frontend (filecat-tui)'
notices = f"""# Third-party notices: {title}

FileCat is licensed under the MIT License (`LICENSE`). The terminal payload also contains the components
below. Their license and notice texts are in `licenses/dependencies/`, which is a verified copy of the
repository's `{OUT_NAME}` snapshot, with `index.json` naming each text's source and
SHA-256. A package of the resolved graph that a given payload does not carry is still listed here.

| Component | Version | License (as declared) | Retained texts |
|---|---|---|---|
{chr(10).join(rows)}

FileCat also builds these from source; their texts ship in the payload's `licenses/` folder:

| Component | License | Texts |
|---|---|---|
| SharpCompress (FileCat's build, `FileCat.SharpCompress.dll`), 0.50.5 without its UnRAR-derived RAR and PPMd variant H code | MIT AND Apache-2.0 AND MS-PL AND BSD-2-Clause AND BSD-3-Clause AND Zlib | `licenses/sharpcompress/` (component inventory `COMPONENTS.md`, `NOTICE`, full texts) |
| rardecode v2.4.5 ports (RAR decoding, RAR5 password primitives, the PPMd variant H model), Copyright (c) 2015 Nicholas Waples | BSD-2-Clause | `licenses/rardecode/LICENSE` |
| XADMaster's RAR 1.5 decoding, ported into the separate, replaceable `FileCat.Archives.Rar15.dll`, Copyright (c) 2017-present MacPaw Way Ltd. | LGPL-2.1-or-later | `licenses/xadmaster/LICENSE` and `README.md` |
| Selected LZMA SDK 26.05 BCJ2 source in the development archive-writing engine, Igor Pavlov | Public domain | none required |

The language registry in `FileCat.Core.dll` holds plural rules compiled from Unicode CLDR data (`cldr-core` 49.0.0),
Copyright © 2001–2026 Unicode, Inc., under the Unicode License v3 (Unicode-3.0): `licenses/cldr/LICENSE` and `README.md`.

Known gaps:

{gaps}

This file is generated by `eng/TerminalNotices/make-terminal-notice-snapshot.py`.
""".encode('utf-8')
NOTICES = repo / ('eng/TerminalNotices/THIRD-PARTY-NOTICES-windows.md' if WINDOWS else 'eng/TerminalNotices/THIRD-PARTY-NOTICES.md')

if args.check:
    expected = dict(written, **{'index.json': encoded, 'README.md': readme})
    actual = {p.relative_to(OUT).as_posix(): p.read_bytes() for p in OUT.rglob('*') if p.is_file()}
    if actual != expected:
        extra, missing = sorted(set(actual) - set(expected)), sorted(set(expected) - set(actual))
        changed = sorted(p for p in set(actual) & set(expected) if actual[p] != expected[p])
        fail(f'snapshot differs: extra {extra}, missing {missing}, changed {changed}')
    if not NOTICES.is_file() or NOTICES.read_bytes() != notices: fail(f'{NOTICES.relative_to(repo).as_posix()} is stale')
    print(f'{OUT_NAME} matches the lock: {len(packages)} packages, {len(written)} retained texts.')
else:
    # Replace the folder's contents (the folder itself may be a shell's working directory).
    OUT.mkdir(parents=True, exist_ok=True)
    for child in OUT.iterdir():
        if child.is_dir() and not child.is_symlink(): shutil.rmtree(child)
        else: child.unlink()
    for path, data in written.items():
        target = OUT / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
    (OUT / 'index.json').write_bytes(encoded)
    (OUT / 'README.md').write_bytes(readme)
    NOTICES.write_bytes(notices)
    print(f'Wrote {OUT_NAME}: {len(packages)} packages, {len(written)} retained texts.')
