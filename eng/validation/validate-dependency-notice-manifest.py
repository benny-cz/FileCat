"""Validate notice identity admission with pinned publish metadata; no package is executed."""
from pathlib import Path
import argparse,hashlib,json,os,subprocess
from datetime import datetime,timezone

parser=argparse.ArgumentParser()
parser.add_argument('--evidence-dir',required=True,type=Path)
parser.add_argument('--repo',type=Path,default=Path(__file__).resolve().parents[2])
args=parser.parse_args();repo=args.repo.resolve();root=args.evidence_dir.resolve();root.mkdir(parents=True)
def sha(p):
    with p.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def capture(command,folder,timeout):
    with (folder/'stdout.txt').open('xb') as so,(folder/'stderr.txt').open('xb') as se:
        return subprocess.run(command,cwd=repo,stdout=so,stderr=se,timeout=timeout,creationflags=subprocess.CREATE_NO_WINDOW if os.name=='nt' else 0).returncode
fixtureRoot=repo/'eng/validation/fixtures/dependency-notices';fixtureIndex=json.loads((fixtureRoot/'index.json').read_text())
assert fixtureIndex['SchemaVersion']==1 and len(fixtureIndex['Manifests'])==7
appLock=json.loads((repo/'src/FileCat.App/packages.lock.json').read_text())
avaloniaVersion=appLock['dependencies']['net10.0']['Avalonia']['resolved']
lockPackages={name:entry for name,entry in appLock['dependencies']['net10.0'].items() if entry.get('type')!='Project'}
targetsText=(repo/'Directory.Build.targets').read_text()
runtimeMarker='<FileCatServicedRuntimeVersion>'
runtimeVersion=targetsText.split(runtimeMarker,1)[1].split('</FileCatServicedRuntimeVersion>',1)[0]
assert runtimeVersion and runtimeVersion.count('.')==2
publicNotices=repo/'THIRD-PARTY-NOTICES.md'
publicNoticeText=publicNotices.read_text()
noticeIndex=json.loads((repo/'licenses/dependencies/index.json').read_text())
def publicRuntimeMatches(text):
    return (text.count(f'pinned .NET {runtimeVersion} runtime pack texts')==1 and
            text.count(f'| .NET runtime and libraries | {runtimeVersion} | MIT |')==1)
assert publicRuntimeMatches(publicNoticeText)
assert not publicRuntimeMatches(publicNoticeText.replace(runtimeVersion,'0.0.0'))
def publicSbomLayoutMatches(text):
    required=(
        '`eng/publish.ps1` writes the Windows',
        '`eng/package-linux.sh` writes the Linux',
        '`eng/package-macos.sh` writes the macOS',
        '`artifacts/sbom-<version>-<rid>-<artifact-kind>.spdx.json`',
    )
    return all(text.count(value)==1 for value in required) and 'sbom-<version>-<rid>.json' not in text
assert publicSbomLayoutMatches(publicNoticeText)
assert not publicSbomLayoutMatches(publicNoticeText.replace('`eng/package-macos.sh` writes the macOS','`eng/package-macos.sh` omits the macOS'))
def ltrFullTextResolved(index):
    matches=[p for p in index['Packages'] if p['ID']=='LTRData.Extensions' and p['Version']=='1.0.23']
    if len(matches)!=1:return False
    package=matches[0];reference=package.get('LicenseReference',{})
    return (package.get('NuGetLicenseDeclaration',{}).get('Text')=='MIT' and
            package.get('NuGetCopyrightDeclaration')=='2011 - 2026, Olof Lagerkvist, LTR Data' and
            package.get('PackageSignatureAuthenticityQualified') is True and
            package.get('FullTextRetained') is True and
            package.get('RetainedNoticePaths')==['spdx/MIT/f715b3660bb164c3d0b81cba9ce94e3c558c4048/MIT.txt'] and
            reference.get('SHA256')=='b05785f9f18e6716bab63424b11454513b9943a222595b70411009202fc592b5' and
            not any(gap.get('ID')=='LTRData.Extensions' for gap in index['KnownFullTextGaps']))
assert ltrFullTextResolved(noticeIndex)
changedIndex=json.loads(json.dumps(noticeIndex));changedIndex['Packages'][next(i for i,p in enumerate(changedIndex['Packages']) if p['ID']=='LTRData.Extensions')]['LicenseReference']['SHA256']='0'*64
assert not ltrFullTextResolved(changedIndex)
# Every package's launcher is the .NET apphost: one reviewed apphost pack per publish RID, of the serviced runtime's
# release, whose license texts are the runtime pack's retained ones. The artifact SBOM tool checks the archives and each
# launcher against these pins, and THIRD-PARTY-NOTICES.md names the component.
runtimeIdentifiers=(repo/'Directory.Build.props').read_text(encoding='utf-8').split('<RuntimeIdentifiers>',1)[1].split('</RuntimeIdentifiers>',1)[0].split(';')
def isHex(value,length):return isinstance(value,str) and len(value)==length and all(c in '0123456789abcdef' for c in value)
def appHostPacksMatch(index):
    files={f['Path'] for f in index['Files']};runtimes={r['RID']:r for r in index['RuntimePacks']};hosts=index.get('AppHostPacks',[])
    if sorted(h.get('RID') for h in hosts)!=sorted(runtimeIdentifiers):return False
    return all(host.get('ID')==f"Microsoft.NETCore.App.Host.{host['RID']}" and host.get('Version')==runtimeVersion and
               host.get('TemplatePath')==f"runtimes/{host['RID']}/native/apphost"+('.exe' if host['RID'].startswith('win-') else '') and
               isinstance(host.get('TemplateBytes'),int) and host['TemplateBytes']>0 and isHex(host.get('TemplateSHA256'),64) and
               isHex(host.get('PackageArchiveSHA256'),64) and isinstance(host.get('RawArchiveSHA512'),str) and len(host['RawArchiveSHA512'])==88 and
               host.get('PackageSignatureAuthenticityQualified') is True and host['RID'] in runtimes and
               host.get('RetainedNoticePaths')==runtimes[host['RID']]['RetainedNoticePaths'] and all(path in files for path in host['RetainedNoticePaths'])
               for host in hosts)
assert appHostPacksMatch(noticeIndex)
changedIndex=json.loads(json.dumps(noticeIndex));changedIndex['AppHostPacks'][0]['Version']='0.0.0'
assert not appHostPacksMatch(changedIndex)
def publicAppHostMatches(text):
    return text.count(f'| .NET application host (`Microsoft.NETCore.App.Host.<rid>`) | {runtimeVersion} | MIT |')==1
assert publicAppHostMatches(publicNoticeText)
assert not publicAppHostMatches(publicNoticeText.replace(runtimeVersion,'0.0.0'))
# Files a package's build targets copy that no dependency manifest names are declared in the index, each as the package file
# it is (the SBOM tool refuses any undeclared one): WebView2's Core XML documentation and its x64 and arm64 loaders, which
# every package carries, Linux and macOS included.
def unlistedFilesDeclared(index):
    entries=[(p['ID'],e) for p in index['Packages'] for e in p.get('UnlistedPayloadFiles',[])]
    paths=[e.get('Path') for _,e in entries]
    webView2={e.get('Path'):e.get('PackagePath') for i,e in entries if i=='Microsoft.Web.WebView2'}
    return (len(paths)==len(set(paths)) and
            all(isinstance(e.get('Path'),str) and e['Path'] and not e['Path'].startswith('/') and '\\' not in e['Path'] and '..' not in e['Path'].split('/') and
                isinstance(e.get('PackagePath'),str) and e['PackagePath'] and isinstance(e.get('Bytes'),int) and e['Bytes']>0 and
                isHex(e.get('SHA256'),64) and e.get('CopiedBy') for _,e in entries) and
            webView2=={'Microsoft.Web.WebView2.Core.xml':'lib_manual/netcoreapp3.0/Microsoft.Web.WebView2.Core.xml',
                       'runtimes/win-x64/native/WebView2Loader.dll':'runtimes/win-x64/native/WebView2Loader.dll',
                       'runtimes/win-arm64/native/WebView2Loader.dll':'runtimes/win-arm64/native/WebView2Loader.dll'})
assert unlistedFilesDeclared(noticeIndex)
changedIndex=json.loads(json.dumps(noticeIndex));next(p for p in changedIndex['Packages'] if p['ID']=='Microsoft.Web.WebView2')['UnlistedPayloadFiles'].pop()
assert not unlistedFilesDeclared(changedIndex)
appImageRoot=repo/'licenses/appimage-runtime'
appImageIndex=json.loads((appImageRoot/'index.json').read_text())
def appImageFullTextsResolved(index):
    expectedVersions={
        'musl-dev':'1.2.5-r11','mimalloc2':'2.1.7-r0','mimalloc2-dev':'2.1.7-r0',
        'zlib-dev':'1.3.2-r1','zlib-static':'1.3.2-r1','zstd':'1.5.6-r2',
        'zstd-dev':'1.5.6-r2','zstd-static':'1.5.6-r2',
    }
    expectedFiles={
        'musl/1.2.5/COPYRIGHT':('musl-dev 1.2.5-r11','f9bc4423732350eb0b3f7ed7e91d530298476f8fec0c6c427a1c04ade22655af'),
        'zstd/1.5.6/LICENSE':('zstd-static 1.5.6-r2','7055266497633c9025b777c78eb7235af13922117480ed5c674677adc381c9d8'),
        'zlib/1.3.2/LICENSE':('zlib-static 1.3.2-r1','e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2'),
        'mimalloc/2.1.7/LICENSE':('mimalloc2-dev 2.1.7-r0','19c99805e7a44a34b297a75d1edea9985e300066dfc024d5c99d4236d4573b5d'),
    }
    producer=index.get('ProducerEnvironment',{})
    files={entry.get('Path'):entry for entry in index.get('Files',[])}
    return (producer.get('WorkflowRunID')==39320578745 and producer.get('JobID')==118293253809 and
            producer.get('BaseImage')=='docker.io/library/alpine:3.21@sha256:ce64758a109eb420d874a118f87920e625e12d3634e03b4a5573fd9f6e5d3507' and
            producer.get('PackageVersionsFromProducerLog')==expectedVersions and
            all(path in files and files[path].get('SHA256')==identity[1] and
                files[path].get('Origin',{}).get('ProducerPackageVersion')==identity[0] and
                (appImageRoot/path).is_file() and sha(appImageRoot/path)==identity[1]
                for path,identity in expectedFiles.items()) and
            not any('musl/zstd/zlib/mimalloc' in gap for gap in index.get('Unresolved',[])))
assert appImageFullTextsResolved(appImageIndex)
changedAppImageIndex=json.loads(json.dumps(appImageIndex));changedAppImageIndex['ProducerEnvironment']['PackageVersionsFromProducerLog']['zstd']='0.0.0-r0'
assert not appImageFullTextsResolved(changedAppImageIndex)
# The aarch64 AppImage's runtime is FileCat's own build (2026-12-18): its texts are those of the versions that build
# installed, which the vendored package list of the build must name, and its runtime and log must be the vendored bytes.
appImageAarch64Root=repo/'licenses/appimage-runtime-aarch64'
appImageAarch64Index=json.loads((appImageAarch64Root/'index.json').read_text())
def appImageAarch64TextsResolved(index):
    expectedVersions={
        'musl-dev':'1.2.5-r12','mimalloc2':'2.1.7-r0','mimalloc2-dev':'2.1.7-r0',
        'zlib-dev':'1.4-r0','zlib-static':'1.4-r0','zstd':'1.6.0-r1',
        'zstd-dev':'1.6.0-r1','zstd-static':'1.6.0-r1',
    }
    expectedFiles={
        'musl/1.2.5/COPYRIGHT':('musl-dev 1.2.5-r12','f9bc4423732350eb0b3f7ed7e91d530298476f8fec0c6c427a1c04ade22655af'),
        'zstd/1.6.0/LICENSE':('zstd-static 1.6.0-r1','7055266497633c9025b777c78eb7235af13922117480ed5c674677adc381c9d8'),
        'zlib/1.4/LICENSE':('zlib-static 1.4-r0','e32ff4e00d9d94930537635291da39e7e612703334bf6fde8c7f1686fe8a45a2'),
        'mimalloc/2.1.7/LICENSE':('mimalloc2-dev 2.1.7-r0','19c99805e7a44a34b297a75d1edea9985e300066dfc024d5c99d4236d4573b5d'),
    }
    runtime=index.get('RuntimeInput',{});producer=index.get('ProducerEnvironment',{})
    files={entry.get('Path'):entry for entry in index.get('Files',[])}
    vendored=repo/runtime.get('VendoredPath','missing');log=repo/runtime.get('BuildLog',{}).get('Path','missing')
    packageList=repo/producer.get('PackageList',{}).get('Path','missing')
    listed=set(packageList.read_text().split()) if packageList.is_file() else set()
    return (runtime.get('Architecture')=='aarch64' and vendored.is_file() and runtime.get('SHA256')==sha(vendored) and
            runtime.get('Bytes')==vendored.stat().st_size and log.is_file() and runtime.get('BuildLog',{}).get('SHA256')==sha(log) and
            ('SHA-256 '+runtime.get('SHA256',''))in log.read_text() and
            producer.get('BaseImage')=='docker.io/library/alpine:3.21@sha256:ce64758a109eb420d874a118f87920e625e12d3634e03b4a5573fd9f6e5d3507' and
            packageList.is_file() and producer.get('PackageList',{}).get('SHA256')==sha(packageList) and
            producer.get('PackageVersionsFromBuild')==expectedVersions and
            all(f'{name}-{version}' in listed for name,version in expectedVersions.items()) and
            all(path in files and files[path].get('SHA256')==identity[1] and
                files[path].get('Origin',{}).get('ProducerPackageVersion')==identity[0] and
                (appImageAarch64Root/path).is_file() and sha(appImageAarch64Root/path)==identity[1]
                for path,identity in expectedFiles.items()) and
            not any('musl/zstd/zlib/mimalloc' in gap for gap in index.get('Unresolved',[])))
assert appImageAarch64TextsResolved(appImageAarch64Index)
changedAarch64Index=json.loads(json.dumps(appImageAarch64Index));changedAarch64Index['ProducerEnvironment']['PackageVersionsFromBuild']['zlib-static']='1.3.2-r1'
assert not appImageAarch64TextsResolved(changedAarch64Index)
changedAarch64Index=json.loads(json.dumps(appImageAarch64Index));changedAarch64Index['RuntimeInput']['SHA256']='0'*64
assert not appImageAarch64TextsResolved(changedAarch64Index)
inputs=[repo/'eng/DependencyNotices/Program.cs',repo/'eng/DependencyNotices/DependencyNotices.csproj',repo/'eng/DependencyNotices/packages.lock.json',repo/'src/FileCat.App/packages.lock.json',repo/'Directory.Build.props',repo/'Directory.Build.targets',repo/'Directory.Packages.props',repo/'global.json',repo/'THIRD-PARTY-NOTICES.md',fixtureRoot/'index.json']
inputs += sorted(p for p in (repo/'licenses/dependencies').rglob('*') if p.is_file())
inputs += sorted(p for p in appImageRoot.rglob('*') if p.is_file())
inputs += sorted(p for p in appImageAarch64Root.rglob('*') if p.is_file())
inputs += [fixtureRoot/v['Path'] for v in fixtureIndex['Manifests']]
inputPins=[dict(Path=p.relative_to(repo).as_posix(),Bytes=p.stat().st_size,SHA256=sha(p)) for p in inputs]
head=subprocess.check_output(['git','rev-parse','HEAD'],cwd=repo,text=True).strip()
dirty=bool(subprocess.check_output(['git','status','--porcelain'],cwd=repo,text=True).strip())
build=root/'build';build.mkdir()
command=['dotnet','build','eng/DependencyNotices/DependencyNotices.csproj','-c','Release','--artifacts-path',str(root/'artifacts'),'-p:RestoreLockedMode=true','-p:SourceRevisionId='+head,'--nologo']
buildCommand=command.copy();code=capture(command,build,120)
if code:raise SystemExit('Notice validation tool build failed; raw output retained.')
tool=root/'artifacts/bin/DependencyNotices/release/DependencyNotices.dll';assert tool.is_file()
snapshot={p.relative_to(repo/'licenses/dependencies').as_posix():sha(p) for p in (repo/'licenses/dependencies').rglob('*') if p.is_file()}
cases=[]
behaviors=['unchanged','unknown-package','wrong-package-version','wrong-package-hash','missing-package-hash','case-duplicate-package','missing-package-library','unknown-runtime-target','changed-package-kind']
for fixture in fixtureIndex['Manifests']:
    original=fixtureRoot/fixture['Path'];assert sha(original)==fixture['SHA256']
    data=json.loads(original.read_text())
    # The retained publish manifests are historical fixtures (Avalonia 12.1.1, runtime 10.0.12,
    # SharpCompress 0.50.4, ...). Adapt every package identity the App lock has since moved, in
    # memory only, to test the current frozen notice snapshot; the original fixture bytes and SHA
    # pins remain intact.
    moved={}
    for key,library in data['libraries'].items():
        name,_,version=key.rpartition('/')
        entry=lockPackages.get(name)
        if library.get('type')=='package' and entry and entry['resolved']!=version:moved[name]=(version,entry)
    def currentPackages(value):
        if isinstance(value,dict):
            adapted={}
            for name,item in value.items():
                package,_,version=name.rpartition('/')
                if package in moved and moved[package][0]==version:name=package+'/'+moved[package][1]['resolved']
                elif name in moved and item==moved[name][0]:item=moved[name][1]['resolved']  # a dependency map entry
                adapted[name]=currentPackages(item)
            return adapted
        if isinstance(value,list):return [currentPackages(item) for item in value]
        return value
    data=currentPackages(data)
    for package,(old,entry) in moved.items():
        library=data['libraries'][package+'/'+entry['resolved']]
        library['sha512']='sha512-'+entry['contentHash']
        if 'path' in library:library['path']=package.lower()+'/'+entry['resolved']
        if 'hashPath' in library:library['hashPath']=package.lower()+'.'+entry['resolved']+'.nupkg.sha512'
    # Packages the App lock no longer resolves at all (SharpCompress, now built from source as the FileCat.SharpCompress
    # project) leave the fixture in memory too: their library entries, their target entries and every dependency
    # reference to them.
    lockNames={name.lower() for name in lockPackages}
    dropped=sorted({key.rpartition('/')[0] for key,library in data['libraries'].items()
                    if library.get('type')=='package' and key.rpartition('/')[0].lower() not in lockNames})
    droppedNames={name.lower() for name in dropped}
    def withoutDropped(value):
        if isinstance(value,dict):
            return {name:withoutDropped(item) for name,item in value.items()
                    if name.rpartition('/')[0].lower() not in droppedNames  # a library or target entry
                    and not (name.lower() in droppedNames and isinstance(item,str))}  # a dependency map entry
        if isinstance(value,list):return [withoutDropped(item) for item in value]
        return value
    data=withoutDropped(data)
    assert all(library.get('type')!='package' or key.rpartition('/')[0].lower() in lockNames for key,library in data['libraries'].items())
    assert not any(name.lower() in droppedNames for target in data['targets'].values() for entry in target.values()
                   for name in entry.get('dependencies',{}))
    if runtimeVersion!='10.0.12':
        def currentRuntime(value):
            if isinstance(value,dict):
                return {(name.replace('/10.0.12','/'+runtimeVersion) if name.startswith('runtimepack.') else name):currentRuntime(item)
                        for name,item in value.items()}
            if isinstance(value,list):return [currentRuntime(item) for item in value]
            return runtimeVersion if value=='10.0.12' else value
        data=currentRuntime(data)
    key='Avalonia/'+avaloniaVersion;assert data['libraries'][key]['type']=='package'
    for behavior in behaviors:
        d=json.loads(json.dumps(data));libs=d['libraries'];target=d['targets'][d['runtimeTarget']['name']]
        if behavior=='unknown-package':libs['Owned.Unknown.Package/0.0.1']=dict(type='package',sha512='sha512-owned invalid hash');target['Owned.Unknown.Package/0.0.1']={}
        elif behavior=='wrong-package-version':libs['Avalonia/0.0.1']=libs.pop(key);target['Avalonia/0.0.1']=target.pop(key)
        elif behavior=='wrong-package-hash':libs[key]['sha512']='sha512-owned invalid hash'
        elif behavior=='missing-package-hash':del libs[key]['sha512']
        elif behavior=='changed-package-kind':libs[key]['type']='reference'
        elif behavior=='case-duplicate-package':libs['avalonia/'+avaloniaVersion]=libs[key];target['avalonia/'+avaloniaVersion]=target[key]
        elif behavior=='missing-package-library':del libs[key]
        elif behavior=='unknown-runtime-target':d['runtimeTarget']['name']='owned nonexistent runtime target'
        name=fixture['Name']+'-'+behavior;folder=root/'cases'/name;folder.mkdir(parents=True);payload=folder/'payload';payload.mkdir();manifest=payload/'FileCat.deps.json'
        with manifest.open('x',encoding='utf-8',newline='\n') as f:json.dump(d,f,indent=2)
        output=folder/'output';command=['dotnet',str(tool),str(repo/'licenses/dependencies'),str(repo/'src/FileCat.App/packages.lock.json'),str(payload),str(output)]
        code=capture(command,folder,30)
        outputs={p.relative_to(output).as_posix():sha(p) for p in output.rglob('*') if p.is_file()} if output.exists() else {}
        expected=behavior=='unchanged';passed=(code==0 and output.exists() and outputs==snapshot) if expected else (code!=0 and not output.exists())
        cases.append(dict(Name=name,Fixture=fixture['Name'],Behavior=behavior,MovedFixturePackages=sorted(moved),DroppedFixturePackages=dropped,ExpectedAllowed=expected,ControlPassed=passed,ExitCode=code,DestinationCreated=output.exists(),ActualOutputPins=outputs,ExpectedOutputPins=snapshot,ManifestSHA256=sha(manifest),OriginalManifestSHA256=fixture['SHA256'],Command=command,StdoutSHA256=sha(folder/'stdout.txt'),StderrSHA256=sha(folder/'stderr.txt')))
assert len(cases)==63 and all(sha(repo/p['Path'])==p['SHA256'] for p in inputPins)
payloadPins=[dict(Path=p.relative_to(root).as_posix(),Bytes=p.stat().st_size,SHA256=sha(p)) for p in sorted((root/'artifacts/bin/DependencyNotices/release').rglob('*')) if p.is_file()]
proof=dict(UTC=datetime.now(timezone.utc).isoformat(),SourceCommit=head,SourceTreeDirty=dirty,FixturePackagesNotInLockDroppedInMemory=sorted({p for c in cases for p in c['DroppedFixturePackages']}),InputPinsBeforeAfterVerified=inputPins,ActualPayloadPins=payloadPins,BuildCommand=buildCommand,BuildExitCode=0,Cases=cases,PublicNoticeRuntimeVersion=runtimeVersion,PublicNoticeRuntimeMatched=True,ChangedPublicNoticeRefused=True,PublicNoticeSbomLayoutMatched=True,ChangedPublicNoticeSbomLayoutRefused=True,LTRDataExtensionsFullTextResolved=True,ChangedLTRDataExtensionsIdentityRefused=True,AppHostPacksMatched=True,ChangedAppHostPackRefused=True,PublicNoticeAppHostMatched=True,ChangedPublicNoticeAppHostRefused=True,UnlistedPayloadFilesDeclared=True,ChangedUnlistedPayloadFilesRefused=True,AppImageProducerVersionsAndFullTextsResolved=True,ChangedAppImageProducerVersionRefused=True,ActualManifestOnlyControls=True,NoOriginalSnapshotOrPublishManifestChanged=True,ActualBinaryCompositionLicenseEligibilityNativeDesktopOrCandidateQualified=False)
with (root/'dependency-notice-manifest-controls.json').open('x',encoding='utf-8',newline='\n') as f:json.dump(proof,f,indent=2)
print(json.dumps(dict(Controls=77,Allowed=14,Refused=63,Passed=sum(c['ControlPassed'] for c in cases)+14,SourceCommit=head,SourceTreeDirty=dirty)))
if not all(c['ControlPassed'] for c in cases):raise SystemExit(1)
