# FileCat on the Microsoft Store

## Candidate and status

On 2026-12-01, Microsoft’s certification report flagged the privacy-policy URL under policy 10.5.1. The released FileCat 1.0.0 policy is now published as a standalone HTML page on the existing download site. An anonymous GET returned HTTP 200 without a redirect, and the served HTML matched the reviewed page. After the corrected draft was resubmitted, Partner Center confirmed the submission was complete and showed **In review**. [Published policy](https://benny-cz.github.io/FileCat/privacy.html) · [Pages deployment](https://github.com/benny-cz/FileCat/actions/runs/46616140474)

The first submission uses the stable Windows 11 x64 EXE from [FileCat 1.0.0](https://github.com/benny-cz/FileCat/releases/tag/v1.0.0). It was submitted for certification on 2026-11-28 with the publisher’s authorization. [Partner Center](https://partner.microsoft.com/en-us/dashboard/win32apps/928c87d6-aec0-4117-81b4-51d92cfbfeaf/overview) confirmed **In review** at 19:12 CET and showed the Store ID, deep link and public web URL as available after the app goes live. The English (United States) listing and age ratings showed **Complete** before submission, with the IARC certificate ID then **Pending**.

Microsoft’s validation report for package `78626728` showed **Completed** at 19:02 CET on 2026-11-28 for the run started at 16:58 CET. Microsoft reported a clean malware scan and a valid code signature. Its silent-install, installed-app entry and bundleware checks were inconclusive, and the report linked to Microsoft’s manual verification guidance for those checks. The exact installer and arguments passed the Windows 11 silent-install and installed-app metadata checks recorded below. The offline Inno log records one uninstall key for FileCat. [Manual package validation](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/manual-package-validation)

Partner Center declined the approved retry with the same installer and switches. It requires a change to the package binary or silent-install parameters before starting another run. The publisher authorized submitting the unchanged package with the documented inconclusive results. Record the public Store URL here after verifying the listing is live. [Package validation](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/package-validation-pre-check)

| Release identity | Value |
| --- | --- |
| Implementation checkout baseline | `de90a9d098b831739bdc93215958c1ec002ff28f` |
| Release source | `fa6678c58aa639f62c4bcf793e6e84e6f1027200` (`v1.0.0`, promoted from `v1.0.0-rc.10`) |
| GitHub release / asset | `460975687` / `801714807` |
| Partner Center product ID | `928c87d6-aec0-4117-81b4-51d92cfbfeaf` |
| Partner Center submission ID | [`1152921505702535540`](https://partner.microsoft.com/en-us/dashboard/win32apps/928c87d6-aec0-4117-81b4-51d92cfbfeaf/submissions/1152921505702535540/availability) |
| Partner Center package ID | `78626728` |
| Immutable release asset | [FileCat-1.0.0-win-x64-setup.exe](https://github.com/benny-cz/FileCat/releases/download/v1.0.0/FileCat-1.0.0-win-x64-setup.exe) |
| Direct Store download | [Versioned installer mirror](https://benny-cz.github.io/FileCat/downloads/v1.0.0/FileCat-1.0.0-win-x64-setup.exe) |
| Installer size | 83,669,880 bytes |
| Installer SHA-256 | `8a0dcd5f45ea0ab0094354789f2aec82310da3e06f7095a3ac16a0a271d43858` |
| Signing certificate SHA-256 | `8a60a13c60882710048a54bf462771de00c0917d85ed7ed8f59d4ae6980eb7e3` |

GitHub reports the release as immutable. On 2026-11-28, Partner Center rejected its release download URL because the first response redirects. The [GitHub Pages workflow on `store-downloads`](https://github.com/benny-cz/FileCat/blob/store-downloads/.github/workflows/store-downloads.yml) mirrors the original release bytes at a versioned URL after checking size and SHA-256. GitHub Pages deployed the mirror, and Partner Center accepted the direct URL when saving the package. Give each new installer its own versioned URL and retain the earlier files. [GitHub Pages deployment](https://github.com/benny-cz/FileCat/actions/runs/46162257205/attempts/2) · [Microsoft EXE/MSI package requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements) · [Store Policies, 10.2.7 and 10.2.9](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)

## Partner Center fields

| Field | Value |
| --- | --- |
| Product name / listing language | FileCat / English (United States), `en-US` |
| Category | Utilities + tools → File managers |
| Availability | Free, discoverable in Microsoft Store, PC. Use eligible default markets, subject to any account-specific restrictions. |
| Package type / package language / architecture | EXE / English (`en-US`) / x64 |
| Supported OS | Windows 11 x64, build 22000 or newer, on Windows versions Microsoft still services. Use this in Additional system requirements and select Windows 11 if the portal offers OS targeting. |
| Install scope | Per machine (all users), administrator approval through Windows UAC, default `%ProgramFiles%\FileCat` |
| Installed-app identity | `FileCat version 1.0.0`, version `1.0.0`, publisher `Marek Střihavka`, uninstall key `{6F3C2B5E-9A41-4E57-8C5E-1F2A3B4C5D6E}_is1` in 64-bit HKLM uninstall registration |
| Website / support | [FileCat project](https://github.com/benny-cz/FileCat) / [GitHub Issues](https://github.com/benny-cz/FileCat/issues) |
| Personal information / privacy policy | Yes, FileCat can access files, paths and user-supplied connection details. Use the [public FileCat privacy policy](https://benny-cz.github.io/FileCat/privacy.html). |
| Developed by / applicable license terms | Marek Střihavka / paste the [MIT license text at `v1.0.0`](https://github.com/benny-cz/FileCat/blob/v1.0.0/LICENSE). Third-party notices ship with the app. |

The installed publisher above comes from the binary. The Store publisher display name and legal identity come from the authenticated account. Windows ARM64, Ubuntu and macOS have separate GitHub packages and follow the [release’s support tiers](../release/1.0.0/RELEASE_NOTES_1.0.0.md#downloads). The first Store submission uses the Windows 11 x64 stable tier. [Partner Center EXE/MSI fields](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/create-app-submission) · [Category options](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/categories-and-subcategories)

Paste these installer parameters as one line. Leave the setting for an installer that is *silent by default* off.

```text
/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NORESTARTAPPLICATIONS /RESTARTEXITCODE=3010
```

| Return code | Store handling |
| --- | --- |
| `0` | Installation successful |
| `2` | Cancelled by the user before installation |
| `3010` | Restart required after successful installation. The supplied switch reserves this code. |
| Other nonzero codes | Installation failed. Use the Inno documentation for miscellaneous errors. Code `5` can also indicate abort after an error. Code `8` indicates preparation failed and a restart is needed before retrying. |

The tested path returned `0`. The cancellation and restart mappings come from Inno’s documented semantics. [Package fields and installer handling](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/upload-app-packages) · [Inno arguments](https://jrsoftware.org/inno-setup/documentation/topic_setupcmdline.htm) · [Inno return codes](https://jrsoftware.org/inno-setup/documentation/topic_setupexitcodes.htm)

### Short description

Keep source and destination in view with FileCat’s panels and tabs. Browse archives and remote servers, inspect unfamiliar files, and review where each copy or move will go.

### Full description

Work across several folders at once with dockable panels, tabs and saved workspaces. Open an archive or connect to a remote server alongside your local files. Before a copy or move, FileCat shows where the files will go. Afterward, you can see what happened to each item.

Open text, hex, pictures, PDF pages, and local HTML and Markdown in built-in viewers. Inspect executable, image and media formats without running the files. Compare folders, find files by name or content, and calculate checksums.

Browse ZIP, 7z, RAR, TAR and disk-image formats. Connect to SMB, SFTP, FTPS and FTP locations from the same workspace. Read-only scans can help recover deleted files from NTFS, FAT and exFAT sources to another disk. Recovery depends on what remains on the source.

This Store edition is for Windows 11 x64 PCs. Separate FileCat downloads for Windows ARM64, Ubuntu and macOS are available from the project.

### Feature fields and search terms

Paste each feature separately.

- Dockable panels, independent tabs, bookmarks and saved workspaces
- Copy and move with a destination preview and per-item results
- Built-in text, hex, image, PDF, HTML and Markdown viewers
- File-format inspection, checksums and signature verification
- Archive browsing and connections to SMB, SFTP, FTPS and FTP servers
- File search, folder comparison and bulk rename
- Read-only deleted-file recovery for NTFS, FAT and exFAT

Use these seven separate terms: `file manager`, `dual pane`, `archive browser`, `file recovery`, `SFTP client`, `hex viewer`, `folder comparison`.

### Release notes

Leave Partner Center’s **What’s new in this version** blank for the first submission, as Microsoft directs. The [1.0.0 release notes](https://github.com/benny-cz/FileCat/releases/tag/v1.0.0) describe the initial release and its platform limits. [EXE/MSI listing guidance](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/add-and-edit-store-listing-info)

### Artwork

Upload the [1:1 box art](assets/filecat-box-art.png) and the optional [2:3 poster](assets/filecat-poster.png). The [300 × 300 tile](assets/filecat-tile.png) is available if the portal presents a separate app tile field. All use the shipped FileCat icon. Upload the screenshots in the order shown.

| Screenshot | Caption |
| --- | --- |
| [Classic](assets/01-classic.png) | Keep four locations and twelve tabs in view while working with a selected source and destination. |
| [Classic Dark](assets/02-classic-dark.png) | Use the same panel and tab layout in Classic Dark. |
| [Steampunk](assets/03-steampunk.png) | Customize the workspace with the built-in Steampunk theme. |
| [DOS Commander](assets/04-dos-commander.png) | Switch the workspace to the DOS Commander theme. |
| [Psychedelic](assets/05-psychedelic.png) | Use the same workspace with the built-in Psychedelic theme. |

The 1904 × 1017 PNGs come from the installed Windows release in the Windows 11 qualification VM. The repository’s [showcase fixture generator](../../eng/Screenshots/prepare-showcase.py) supplied the synthetic folders and files. The desktop accessibility tree confirmed four panels and three tabs in each capture. Local receipts are in `.tmp/fq-rc2/hyperv/gui-out/store-gallery/` and `.tmp/fq-rc2/hyperv/gui-out/store-psychedelic/`. [EXE/MSI screenshots and images](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/screenshots-and-images)

### Certification notes

Paste the following plain text into Notes for certification.

> FileCat is a file manager for Windows 11 x64. The signed, self-contained Inno Setup EXE installs for all users under Program Files. Windows can show its normal UAC prompt for administrator credentials. With the listed parameters, Setup suppresses its wizard and leaves the app closed. Start FileCat from the Start menu after installation. To test with local files, open two temporary folders in separate panels, use F3 on a text file, then F5 to copy it to the other panel. Local file management works offline and requires no account or separate runtime download. The optional local HTML/Markdown page viewer uses Windows 11’s Microsoft Edge WebView2 runtime. Remote features connect to servers the user selects. The optional GitHub update check reports availability and leaves installation to the user.
>
> The signed administrator launcher opens a separate elevated window on request. The signed privileged helper runs with user approval for supported operations and exits afterward. The package installs no drivers or Windows services and needs no non-Microsoft drivers or services.
>
> Uninstall in Settings → Apps → Installed apps → FileCat. It removes the installed files, Start menu shortcut and uninstall registration. Existing unrelated files and user profile data stay. Optional administrator appearance/workspace preferences, the short-lived helper replay-prevention record and the archive worker’s per-user AppContainer profile can remain. The public download guide explains this retained state.

### Age rating and declarations

Choose the utility/non-game questionnaire path. FileCat ships with no entertainment content, ads, purchases, gambling, location tracking, chat, public feeds or built-in social sharing. Users may open their own files, including HTML/Markdown with scripts and network fetching disabled in the local Page viewer, and transfer files to user-selected SMB/FTP/FTPS/SFTP servers. It can send credentials to the selected server and save them in the Windows Credential Manager when requested. Answer any broad network-transfer, sharing or third-party-content prompt against that behavior and the question’s own definition. Let IARC assign the rating. Use **No** for dependency on non-Microsoft drivers/NT services. Leave the optional pen/ink and accessibility claims unselected. [Age ratings](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/age-ratings) · [Support and privacy fields](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/support-info)

The [release privacy policy](https://github.com/benny-cz/FileCat/blob/v1.0.0/docs/PRIVACY.md) covers user-selected remote traffic, OS credential storage, local logs and manually shared diagnostics, and default-on but optional GitHub update checks. The [uninstall guide](../DOWNLOAD.md#removing-filecat) explains the retained state. Include the retention notes for certification review and keep the helper’s replay protection intact.

## Verification and first submission

On Windows, run the [Store preflight](../../eng/store/Test-FileCatStoreInstaller.ps1) with the tag, installer hash and signing certificate hash recorded from the release. It checks the anonymous installer download and manifest, resolves the tag’s commit, and runs the release Authenticode verifier against Windows trust roots with revocation. With `-StorePackageUrl`, it also requires the mirror’s first anonymous GET to return HTTP 200 and compares the mirrored file with the release asset. It saves `preflight.json` and `authenticode.json` beside the download.

```powershell
./eng/store/Test-FileCatStoreInstaller.ps1 -Tag v1.0.0 `
    -ExpectedInstallerSha256 8a0dcd5f45ea0ab0094354789f2aec82310da3e06f7095a3ac16a0a271d43858 `
    -ExpectedSignerSha256 8a60a13c60882710048a54bf462771de00c0917d85ed7ed8f59d4ae6980eb7e3 `
    -StorePackageUrl 'https://benny-cz.github.io/FileCat/downloads/v1.0.0/FileCat-1.0.0-win-x64-setup.exe' `
    -OutputDirectory .tmp/store-preflight-v1.0.0
```

| Check | Evidence |
| --- | --- |
| Public URL, size, SHA-256, release manifest and Setup trust | New Windows preflight passed with revocation enabled and all four signature negative controls rejected. Local receipts in `.tmp/store-v1.0.0/preflight/`. |
| Direct Store download | The mirror served an anonymous HTTP 200 on the first GET. Its 83,669,880 bytes and SHA-256 match the immutable release installer. The Windows preflight passed with revocation and all four negative controls rejected. Local receipts in `.tmp/store-v1.0.0/preflight-direct/`. |
| Every installed PE and the signed uninstaller | Existing evidence for the same asset: the public Windows 11 c1 run matched all 402 files from the setup-payload SBOM and verified 249 installed PE files with revocation, including the uninstaller. 57 FileCat, 192 vendor, zero failed, four controls rejected. [Public release evidence](../release/1.0.0/evidence/E-PUBLIC-1.0.0-20261127.md) |
| Offline install / same-version reinstall / uninstall | New run in Windows 11 Pro 25H2 x64 build 26200.9974 on the guest desktop, with an elevated test process. With the guest’s only active adapter temporarily disabled, the exact Store command returned `0` for a clean install and reinstall. Polling observed no visible Setup main window or automatically launched FileCat process. The all-users shortcut and ARP name, version, publisher and path matched. Uninstall returned `0`, removed installer-owned files and registration, and preserved the unrelated file and synthetic profile sentinel byte-for-byte. Local receipts in `.tmp/fq-rc2/hyperv/gui-out/store-lifecycle/`. The guest adapter and original FileCat installation were restored. |
| Desktop and helper | A new medium-integrity desktop smoke run from the installed 1.0.0 confirmed panel and tab navigation, the built-in text viewer, F5/F6 with byte comparisons, and opening a ZIP to list its contents. Local receipts in `.tmp/fq-rc2/hyperv/gui-out/store-smoke/`. Existing evidence on identical bytes covers the signed administrator launcher and helper in W2/W5. [Release-candidate Windows evidence](../release/1.0.0/evidence/E-RC10-TAG-20261127.md#w2-and-w5-by-tool-on-rc10) |
| Upgrade | The new run checked a same-version reinstall. The release also tested replacing the earlier rc.9 build with rc.10’s identical-to-public Setup, with FileCat running. Both candidates display `1.0.0`. No earlier stable release exists for a stable-to-stable upgrade check. [Release-candidate setup lifecycle](../release/1.0.0/evidence/E-RC10-TAG-20261127.md#i680-on-rc10s-own-setup) |
| Standard Windows account with live UAC | Passed on the Windows 11 VM’s interactive desktop. A fresh local standard account launched the exact public Setup from an absent-app baseline. Windows displayed the credential prompt with FileCat’s verified publisher. After test administrator approval, Setup returned `0`, left FileCat closed, and made the shared Start shortcut and installed-app metadata available. The standard user launched and closed FileCat from the Start shortcut. Local receipts in `.tmp/store-v1.0.0/standard-result.txt` and `standard-uac.png`. |

**Standard-account check.** On a Windows 11 x64 test PC or VM, download and hash the public Setup before testing. Sign in as a regular user outside the Administrators group and run the command below from an ordinary PowerShell. Enter the test administrator credentials into Windows’ UAC prompt. Confirm no Setup wizard or app launch, exit `0`, and the shared Start entry and installed-app metadata. Then start FileCat from Start as the regular user. Close it and uninstall from Settings using Windows’ elevation flow. Confirm the shortcut and entry are gone. Record the Windows build and observed result.

```powershell
$setup = (Resolve-Path .\FileCat-1.0.0-win-x64-setup.exe).Path
(Start-Process -FilePath $setup -Verb RunAs -ArgumentList @('/SP-', '/VERYSILENT', '/SUPPRESSMSGBOXES',
    '/NORESTART', '/NORESTARTAPPLICATIONS', '/RESTARTEXITCODE=3010') -PassThru -Wait).ExitCode
```

**First submission order**

1. Sign in at [Partner Center Apps & Games](https://aka.ms/submitwindowsapp) using the publisher’s Store developer account. For a new account, start at [Microsoft Store developer onboarding](https://storedeveloper.microsoft.com/) and complete the account-holder verification and applicable agreements. The publisher supplies legal/contact/trader declarations shown for the account and its markets. [Microsoft onboarding](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/open-a-developer-account)
2. Search Apps & Games for FileCat and resume any existing product or draft. If there is no existing product, reserve **FileCat** and create an **EXE/MSI app**. Use the package, properties, rating facts, listing and assets above. Confirm the live package URL and artwork validators accept them. Run the Microsoft package validation and review the completed report for the intended x64 package. [Package validation](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/package-validation-pre-check)
3. Submit the matching draft for certification. Record the product and submission IDs and the exact dashboard state. Verify **In the Store** and check the public listing URL anonymously before recording public availability. [Certification and publishing](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-certification-process)

## Subsequent releases

After first publication, select a new immutable stable asset from the same release pipeline. Append its version, bytes and SHA-256 to the mirror workflow in `store-downloads`, keeping every earlier version listed there. An explicit push to that branch deploys the mirror. GitHub Pages has a 1 GB site limit and a soft monthly bandwidth limit of 100 GB. Plan a direct host migration before either limit and keep URLs used by active Store submissions available. Run the preflight with the new pins and direct URL, use the existing release signature verifier for the installed payload, review changed behavior, and update this listing as needed. The EXE/MSI route leaves installed copies on their current version. FileCat’s existing GitHub check tells users when a new release is available and opens the release page on request. [GitHub Pages limits](https://docs.github.com/en/pages/getting-started-with-github-pages/github-pages-limits) · [Distribution and updates](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/choose-distribution-path)

Start subsequent Store updates manually in Partner Center. Once there is a published free product and a linked Microsoft Entra tenant, the CLI is an option. Use a dedicated Entra application with Microsoft’s required Partner Center Manager role and a credential held in a secure store. Confirm the installed CLI’s help and the current EXE/MSI docs before using `msstore reconfigure` with the actual tenant, seller, client and certificate or secret. Use `msstore submission status` and `msstore submission get` with the actual Partner Center ID. Resume any pending submission before starting another. Edit only the matching x64 installer URL in the fetched package JSON, preserve other package and listing fields, and review the diff. The documented mutation is `msstore submission update` with the Partner Center ID and the updated package JSON string. Use `msstore submission publish` as a separate operator action, then `msstore submission poll`. The CLI sends metadata and the Store fetches the hosted installer. This repository’s validation path uses no Store credentials and performs no Store mutations. [EXE/MSI CLI overview](https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/overview-exe) · [Commands](https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/commands-exe) · [Entra setup](https://learn.microsoft.com/en-us/windows/apps/publish/store-submission-api)
