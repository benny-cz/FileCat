# FileCat 1.1.0 — owner's GA PC checklist

**Ready for the signed `v1.1.0-rc.1` candidate.** This is the physical, serviced Windows 11 x64 and Smart
App Control check in the [release plan](FILECAT_1_1_RELEASE_PLAN.md). The Windows 11, Windows 10 and ARM VM package
checks run separately. The owner performs this checklist on their PC; stop at the first failure and report the step.
Do not paste account names or the signer's certificate subject into chat.

| Candidate | Verified input |
|---|---|
| Tag and source | `v1.1.0-rc.1` at `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19` |
| Validation artifacts | Setup and manifest (maintainer access) |
| Windows manifest SHA-256 | `d0b308cecb1567e6c89119123f2727a3fc4e1db42a77be77b7250d613a92e5ed` |

Have a PDF, a folder with a few JPEG or PNG pictures, a small folder to pack, and a text file. Use the signed x64
Setup downloaded in the browser so Windows retains its download mark. The 1.0.0 [GA PC checklist](../1.0.0/FILECAT_1_0_RC3_GA_PC_CHECKLIST.md)
has the longer explanations of Smart App Control and the helper screens. The owner's 2026-12-09 decision carries
over the earlier consent walkthrough and phone disconnect gate; no USB or repeated CAB qualification is asked here.
The release worker provides a one-command local preflight on the owner run card for sections 1 and 2 below; their
PowerShell commands are a manual fallback. Still read the Smart App Control setting in Windows Security and the
publisher in the Setup prompt yourself.

## 1. PC and Smart App Control

Open `winver` and Windows Security → App & browser control → Smart App Control settings. Record the Windows edition,
version and build, and whether Smart App Control says **On**. In PowerShell, record the output of:

```powershell
$env:PROCESSOR_ARCHITECTURE
Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' | Select-Object EditionID, DisplayVersion, CurrentBuild, UBR
Get-ItemPropertyValue 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' VerifiedAndReputablePolicyState
Test-Path 'C:\Program Files\FileCat'
```

Expect a serviced, released Windows 11 x64 build, `AMD64`, and Smart App Control **On** (the state value was `1` in
the 1.0.0 run). If it is Evaluation or Off, stop and tell the release worker; this checklist does not ask you to reset
Windows. Note whether FileCat 1.0.0 is installed; the worker's VM check covers upgrade, while this PC check covers
the candidate's installed behavior under Smart App Control.

## 2. Download and verify

Sign in to the private GitLab project in your browser and download `FileCat-1.1.0-win-x64-setup.exe` and
`FileCat-1.1.0-windows-assets.json` from the candidate link above. Do not select **Unblock** in the Setup's Properties.
If the browser or SmartScreen warns, record its wording. In the download folder, run:

```powershell
Set-Location "$HOME\Downloads"
$fcManifest = Get-Content .\FileCat-1.1.0-windows-assets.json -Raw | ConvertFrom-Json
$fcManifest.CandidateRef; $fcManifest.Version; $fcManifest.SourceCommit
($fcManifest.Files | Where-Object Name -eq 'FileCat-1.1.0-win-x64-setup.exe').SHA256
(Get-FileHash .\FileCat-1.1.0-win-x64-setup.exe -Algorithm SHA256).Hash.ToLowerInvariant()
(Get-FileHash .\FileCat-1.1.0-windows-assets.json -Algorithm SHA256).Hash.ToLowerInvariant()
$fcSignature = Get-AuthenticodeSignature .\FileCat-1.1.0-win-x64-setup.exe
$fcSignature.Status
if ($fcSignature.TimeStamperCertificate) { 'Timestamp present' } else { 'Timestamp missing' }
Get-Content .\FileCat-1.1.0-win-x64-setup.exe -Stream Zone.Identifier
```

Expect the candidate tag and `1.1.0`, the source commit above, equal Setup hashes, the manifest hash above,
`Valid`, a trusted timestamp, and a browser download mark (`ZoneId=3`). Check the signature's publisher in the Windows UI without
copying its subject into chat. Record Pass/Fail and the first 16 characters of the Setup hash.

## 3. Install and start

Run the signed Setup from Downloads. Check that the Windows approval prompt names the expected publisher, approve
it, keep the default `C:\Program Files\FileCat` location, and finish with **Start FileCat** selected. If 1.0.0 is
already installed, record that this was an upgrade; otherwise record a clean install. Expect FileCat to open from
your ordinary account without a Smart App Control block. In Help → About, expect `Version 1.1.0` and the short
source commit above. Open Tools → Settings → Privacy; the update check may have no stable 1.1.0 answer before GO.

## 4. Use the signed programs

With Smart App Control still **On**, use the ordinary FileCat window:

1. Open a folder with text, picture and program files; their icons load.
2. Show picture thumbnails, then open a picture and a PDF with F3.
3. Open `THIRD-PARTY-NOTICES.md` from `C:\Program Files\FileCat` with F3; its page renders.
4. Pack the small folder into a 7z archive, open the archive, and preview a member.
5. Through the ordinary window's administrator review, create a test folder under `C:\Program Files` with the
   privileged helper; approve Windows' prompt. Then open FileCat as administrator from Tools, confirm its title
   says elevated, remove only that test folder, and close the elevated window.

Record Pass/Fail for each line and any Smart App Control popup. These steps load the Shell, picture, archive,
privileged and administrator-launcher programs under the PC's enforcing policy. They do not repeat the consent
walkthrough or the optional USB recovery check from 1.0.0.

## 5. Check the policy record and remove FileCat

In Windows Security → Virus & threat protection → Protection history, look for a FileCat block. In an administrator
PowerShell, set the time window to begin before the download and run:

```powershell
Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-CodeIntegrity/Operational'; StartTime = (Get-Date).AddHours(-3) } -ErrorAction SilentlyContinue |
  Where-Object Message -match 'FileCat' | Select-Object TimeCreated, Id
```

Expect no FileCat block and no Code Integrity event naming FileCat. Close every FileCat window, uninstall
**FileCat version 1.1.0** in Settings → Apps → Installed apps, and approve the uninstaller. Then check:

```powershell
Test-Path 'C:\Program Files\FileCat'
Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -like 'FileCat*' | Select-Object DisplayName
Get-Process FileCat* -ErrorAction SilentlyContinue
```

Expect `False`, no FileCat uninstall entry and no FileCat process. Settings, history and journals in the user
profile may remain by design. Record any other residue and the uninstaller's wording.

## Report to the release worker

Give the Windows edition/version/build, the Smart App Control state, whether this was an upgrade, and this table.
Include any warning or block text without your account name or certificate subject. The worker records the result
in the [GO cover sheet](FILECAT_1_1_GO_COVER_SHEET.md).

| Check | Pass/Fail | Note |
|---|---|---|
| PC and Smart App Control On | | |
| Download, hashes and signature | | |
| Install and first start | | |
| Icons, picture, PDF, page, archive | | |
| Privileged helper and administrator window | | |
| No policy block | | |
| Uninstall and cleanup | | |
