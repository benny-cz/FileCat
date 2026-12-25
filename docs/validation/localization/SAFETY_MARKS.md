# Safety marks of the libraries that were converted first

2026-12-24. The packages before L-B4 gave no message the mark `safety` (`TRANSLATION_GUIDE.md` §6). 35 catalogs with 6,929 messages were read completely afterwards:
900 messages in 26 catalogs got the mark, 139 of them in doubt (section 3). 25 more followed in the catalogs of L-B4 and L-B7, for texts like the marked ones. The mark changes no
program; it asks for a second pass when the text is translated.

The tests are those of `TRANSLATION_GUIDE.md` §6.2: 1 confirmation of deleting, replacing, discarding, cleaning up; 2 undo, restore, recovery, where deleted items go; 3 elevation, permissions,
protection, encryption, trust; 4 interrupted work and what was changed or kept; 5 source and target; 6 the rest.

## 1. Marks for each catalog

| Catalog | Messages | Marks set | Test 1 | Test 2 | Test 3 | Test 4 | Test 5 | Test 6 | Of them in doubt |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Core.Jobs | 914 | 292 | 11 | 119 | 41 | 118 | 3 |  | 26 |
| Core.JobTitles | 41 | 19 |  | 5 | 6 |  | 8 |  | 5 |
| Core.Edit | 433 | 167 | 1 |  | 5 | 160 | 1 |  | 6 |
| Core.Permissions | 399 | 35 |  |  | 35 |  |  |  | 15 |
| Core.FileSystem | 373 | 44 | 1 | 21 | 1 | 21 |  |  | 4 |
| Core.Operations | 120 | 13 |  | 3 | 5 | 5 |  |  | 5 |
| Core.State | 247 | 6 |  |  | 5 | 1 |  |  | 4 |
| Core.HiddenData | 194 | 3 |  |  | 2 | 1 |  |  |  |
| Core.Compare | 92 | 27 | 20 |  |  |  | 7 |  | 1 |
| Core.Tools | 127 | 2 |  |  | 1 | 1 |  |  | 1 |
| Core.Platform | 39 | 4 |  |  | 4 |  |  |  | 4 |
| Core.Resources | 27 | 3 |  | 2 |  | 1 |  |  | 1 |
| Core.Search | 118 | 0 |  |  |  |  |  |  |  |
| Core.Verification | 106 | 16 |  |  | 16 |  |  |  | 16 |
| Core.Content | 43 | 1 |  |  | 1 |  |  |  |  |
| Core.Network | 28 | 0 |  |  |  |  |  |  |  |
| Core.Metadata | 62 | 0 |  |  |  |  |  |  |  |
| Core.Selection | 16 | 0 |  |  |  |  |  |  |  |
| Core.Names | 22 | 5 |  |  | 2 | 2 | 1 |  | 4 |
| Core.CommandDescriptions | 65 | 7 |  | 4 | 3 |  |  |  | 5 |
| Core.Commands | 3 | 0 |  |  |  |  |  |  |  |
| Core.Records | 813 | 2 |  |  | 2 |  |  |  | 2 |
| Core.Analysis | 927 | 31 | 9 | 5 |  | 17 |  |  | 11 |
| Core.Analysis2 | 269 | 70 |  | 18 |  | 52 |  |  | 10 |
| Recovery.Names | 2 | 1 |  | 1 |  |  |  |  |  |
| Recovery.Recovery | 171 | 44 |  | 39 | 5 |  |  |  | 2 |
| Recovery.Unix | 72 | 3 |  |  | 3 |  |  |  | 2 |
| Remote.Ftp | 34 | 15 |  |  | 13 | 2 |  |  | 2 |
| Remote.Remote | 9 | 1 |  |  |  | 1 |  |  |  |
| Remote.Sftp | 264 | 88 | 5 | 4 | 36 | 43 |  |  | 12 |
| Archives.Cab | 81 | 0 |  |  |  |  |  |  |  |
| Archives.Formats | 85 | 0 |  |  |  |  |  |  |  |
| Archives.Rar | 52 | 0 |  |  |  |  |  |  |  |
| Archives.Writing | 589 | 0 |  |  |  |  |  |  |  |
| Application.Drafts | 92 | 1 |  |  |  | 1 |  |  | 1 |
| **Total** | **6,929** | **900** | **47** | **221** | **186** | **426** | **20** | **0** | **139** |

No message got its mark by test 6: the refusals at start in `Core.State` only say what is wrong or what to do; none says what was or was not changed.

The 25 later ones: `Platform.Windows.Elevation` 16, `Windows` 3, `Mtp` 3, `Archives` 2, `Core.Archives` 1.

## 2. How the rule was applied

- Marked: a sentence that says what was kept, lost, left behind, discarded, removed, restored, changed or not changed (“…; its files are kept.”, “Nothing was changed.”), also when it is a refusal.
- Marked: “review/inspect the file, the journal or the destination before going on” after stopped or failed work (test 4).
- Marked: the values of the rows “Committed effect”, “Source disposition” and “Target disposition” in the details of a problem (test 4); the values of “Certainty” were not.
- Marked: titles of copy, move, extract and commit jobs (test 5), and of jobs that delete, move to the bin, compress, encrypt or change permissions (tests 2 and 3).
- Marked: texts about trusting a server's key or certificate, about sending a password, and about connections without encryption (test 3), also when they only refuse.
- Marked: “Not deleted”, “Not removed”, “Not replaced” with a reason (test 2). Not marked: “Not copied”, “Not moved”, “Not written”, “Skipped” with a reason and no word on what stays, except where the reason is encryption (test 3).
- Not marked: “Could not …” without a consequence; “changed, refresh”; “not available here”; “unavailable while FileCat runs as administrator/root”; limits, counts, progress; technical details behind a sentence.
- Not marked: facts of reports (`Core.Records`: owner, access rules, attributes, encryption), as the brief says.

## 3. Cases of doubt that got a mark

The rule does not name these cases clearly. Each group says why the mark was set. To take a group back, remove the marks of its messages.

### Verdicts of signature and checksum checks (test 3)

The rule does not name them. A bad, unknown or forgeable signature that reads as a good one makes a person trust a changed file. Marked are the verdicts that warn; the good verdicts and “not checked” have no mark.

| Message | Test | English text |
|---|---|---|
| `Core.Verification.MadeWithMinisignKeyIdWhich` | 3 | made with minisign key {id}, which is not among your trusted keys: once you have the publisher's .pub from a place you trust (their website, say), copy it into {folder} |
| `Core.Verification.SignatureDoesNotMatchFileKey` | 3 | the signature does not match the file (key {id}) |
| `Core.Verification.FileMatchesButItsTrustedComment` | 3 | the file matches, but its trusted comment was changed after signing |
| `Core.Verification.SignedByKeyGpgDidNot` | 3 | signed by a key gpg did not vouch for |
| `Core.Verification.SignedByKeyYouHaveNot` | 3 | signed by a key you have not certified |
| `Core.Verification.Md5Sha1Crc32Show` | 3 | MD5, SHA-1, and CRC-32 show that the file is intact, not that it is authentic: they can be forged. |
| `Core.Verification.ChecksumBesideItsFileShowsThat` | 3 | A checksum beside its file shows that the file is intact; it proves nothing against tampering unless it is signed, or came from a place you trust. |
| `Core.Verification.BadSignature` | 3 | bad signature |
| `Core.Verification.SignedByUnknownKey` | 3 | signed by an unknown key |
| `Core.Verification.GoodMinisignSignatureButByKey` | 3 | good minisign signature, but by key {id} from {name} beside the file, which is not among your trusted keys: a key from the same place as the file shows only that whoever published it signed it. Once you know the key is the publis… |
| `Core.Verification.SignedByKeyFoundBesideIt` | 3 | signed by a key found beside it |
| `Core.Verification.ManifestSignedBySignerButAlgorithms` | 3 | manifest signed by {signer}, but {algorithms} can be forged |
| `Core.Verification.SignatureGoodSignatureBySignerOver` | 3 | {signature} is a good signature by {signer} over {manifest}, but that list names this file by {algorithms} only, which can be forged: the file is intact, not proven authentic. |
| `Core.Verification.BadOpenPGPSignatureBySigner` | 3 | BAD OpenPGP signature by {signer}: the file or the signature was changed |
| `Core.Verification.SignedBySignerWhoseKeyRevoked` | 3 | signed by {signer}, whose key is revoked |
| `Core.Verification.KeyTrusted` | 3 | [unknown] gpg did not say whether the key is valid (gpg.conf may set trust-model always) / [ultimatelyTrusted] the key is ultimately trusted / [fullyTrusted] the key is fully trusted / [marginallyTrusted] the key is marginally tr… |
| `Core.Operations.ItsChecksumMatchesNameLineLine` | 3 | Its checksum matches {name} (line {line}), but the signature over {name} is bad: the list may have been changed. |
| `Core.Operations.NameCarriesItsOwnOpenPGPSignature` | 3 | {name} carries its own OpenPGP signature (it is clearsigned), which FileCat does not check: what it lists is at most intact, not proven authentic. gpg --verify {name} checks that signature. |
| `Core.Operations.AlgorithmsCompatibilityCheckMatchShows` | 3 | [one] {algorithms} is a compatibility check: a match shows the files are intact, not that they are authentic. / [many] {algorithms} are compatibility checks: a match shows the files are intact, not that they are authentic. |
| `Core.Operations.CountCouldNotVouch` | 3 | [one] {count} could not vouch / [other] {count} could not vouch |

### What a permission change does and what the person accepts first (test 3)

They are advice, refusals or names of single steps, not the consent itself, but they name protection that is cleared or set, or an effect that has to be accepted.

| Message | Test | English text |
|---|---|---|
| `Core.Permissions.ClearFileProtectionFirst` | 3 | Review clearing the active file protection before changing other permissions or metadata. |
| `Core.Permissions.WorkClearFinderLocked` | 3 | clear Finder Locked |
| `Core.Permissions.WorkSetFinderLocked` | 3 | set Finder Locked |
| `Core.Permissions.WorkClearAppendOnly` | 3 | clear append-only protection |
| `Core.Permissions.WorkSetAppendOnly` | 3 | set append-only protection |
| `Core.Permissions.WorkClearBothProtections` | 3 | clear Finder Locked and append-only protection |
| `Core.Permissions.WorkSetBothProtections` | 3 | set Finder Locked and append-only protection |
| `Core.Permissions.WorkRemoveExtendedAcl` | 3 | remove extended ACL |
| `Core.Permissions.WorkEditOrderedAcl` | 3 | edit ordered ACL |
| `Core.Permissions.HeldDescriptorReviewNotice` | 3 | FileCat keeps the selected object open. If its name changes during the call, the result identifies the original object. |
| `Core.Permissions.AcceptReviewedSetIdEffectsBefore` | 3 | Accept the reviewed set-ID effects before applying these changes. |
| `Core.Permissions.ReviewAcceptClearingExistingSetId` | 3 | Review and accept clearing the existing set-ID bits before applying. |
| `Core.Permissions.AcceptReviewedSetIdEffectsBeforeApplying` | 3 | Accept the reviewed set-ID effects before applying the group change. |
| `Core.Permissions.KernelWouldClearRequestedSetGroup` | 3 | The kernel would clear the requested set-group-ID bit for this user. |
| `Core.Permissions.ClearProtectionFirst` | 3 | Review explicitly clearing immutable and append-only protection before changing this object's permissions. |
| `Remote.Sftp.AcceptSetIdEffects` | 3 | Accept the reviewed set-ID effects before applying the SFTP changes. |
| `Recovery.Unix.RefusedOtherName` | 3 | Another name refers to this file, so only a change that removes access can be approved. ({detail}) |

### State after a change of permissions or encryption (test 3)

They say whether the object has the wanted, the earlier or another protection now.

| Message | Test | English text |
|---|---|---|
| `Core.Jobs.RequestedStateCouldNotVerifiedOriginal` | 3 | The requested state could not be verified on the original object. |
| `Core.Jobs.MatchesLastRetainedExpectedSecurityRevision` | 3 | Matches the last retained expected security revision |
| `Core.Jobs.MatchesLastRetainedObservedSecurityRevision` | 3 | Matches the last retained observed security revision |
| `Core.Jobs.MatchesLastRetainedBeforeSecurityRevision` | 3 | Matches the last retained before security revision |
| `Core.Jobs.DiffersFromLastRetainedBeforeExpected` | 3 | Differs from the last retained before and expected security revisions |
| `Core.Jobs.OriginalPermissionsBindingChangedReviewCurrent` | 3 | The original permissions or binding changed. Review the current state before trying again. |
| `Core.Jobs.ReviewedComponentCouldNotApplied` | 3 | The reviewed component could not be applied. |
| `Core.Jobs.StorageSummary` | 3 | [complete] {counts}. / [incomplete] {counts}. The requested scope was not fully completed. / [unknownRemainder] {counts}. Additional items may not have been discovered. |
| `Core.JobTitles.ReviewPermissionsOfItem` | 3 | Review permission changes on “{name}” |
| `Core.JobTitles.ReviewPermissionsOfItems` | 3 | [one] Review permission changes on {count} item / [other] Review permission changes on {count} items |
| `Core.Names.PermissionSectionName` | 3 | [owner] owner / [group] group / [mode] mode / [access] access rules / [defaults] default rules / [inheritance] inheritance / [audit] audit rules / [flags] flags / [volumePolicy] volume policy / [times] times / [fileCapabilities]… |

### With which rights FileCat runs, and what to run as root (test 3)

Labels of the account in the window title, the title of an elevated operation, instructions with sudo, and what is not saved while FileCat is elevated (`Platform.Windows.Windows.HexRecoveryNotWhileElevated` is alike and has a mark).

| Message | Test | English text |
|---|---|---|
| `Core.Platform.NameElevated` | 3 | {name} (elevated) |
| `Core.Platform.NameAdministratorNotElevated` | 3 | {name} (administrator, not elevated) |
| `Core.Platform.NameStandardUser` | 3 | {name} (standard user) |
| `Core.Platform.NameSudoFrom` | 3 | {name} (sudo from {user}) |
| `Core.JobTitles.RunAsAdministrator` | 3 | Run as administrator |
| `Core.State.FileCatDoesNotSaveUserProfile` | 3 | [administrator] FileCat does not save user-profile state while running as administrator. Reopen it without elevation to save changes. / [root] FileCat does not save user-profile state while running as root. Start it as your usual… |
| `Core.State.DetailLaunchGuardNotSetUp` | 3 | {detail} The launch guard is not set up on this computer. Install FileCat's .deb package, which sets it up, or run sudo ./install-launch-guard.sh once from the FileCat tar.gz you unpacked; for the AppImage, see {downloadPage}. |
| `Core.State.DetailLaunchGuardNotSetUpThis` | 3 | {detail} The launch guard is not set up on this computer. Run FileCat's install-launch-guard.sh with sudo once: it is in FileCat.app/Contents/Resources, and beside filecat-tui; see {downloadPage}. |
| `Core.State.MachineLaunchGuardNotInstalledAt` | 3 | The machine launch guard is not installed at {root}: run FileCat's install-launch-guard.sh with sudo first. |
| `Core.Edit.EditsNotUsedWhileElevated` | 3 | [administrator] FileCat does not read or write user-profile edit sessions while running as administrator. Reopen it without elevation. / [root] FileCat does not read or write user-profile edit sessions while running as root. Star… |
| `Recovery.Unix.CannotAskForAccess` | 3 | [noDiskService] FileCat cannot ask for access to {device}: UDisks2 is not running here. Run FileCat as root, add your user to the disk group, or recover from an image of the drive (for example made with dd). / [oldDiskService] Fi… |

### Encryption and the download mark (test 3)

Statements about EFS that are not a consent, and an origin mark that was not copied.

| Message | Test | English text |
|---|---|---|
| `Core.Records.ItemIsEfsEncrypted` | 3 | the item is EFS-encrypted, and the stream and extended-attribute excerpts in its record are read through Windows, which decrypts them. |
| `Core.Records.EfsEncryptionUnknown` | 3 | whether the item is EFS-encrypted is unknown, and the stream and extended-attribute excerpts in its record would be decrypted if it is. |
| `Core.CommandDescriptions.EfsProtection` | 3 | Reviews the selected files and folders before changing Windows EFS protection. |
| `Core.CommandDescriptions.EfsFileBackup` | 3 | Reviews the certificates associated with selected encrypted files and opens the Windows key export wizard. |
| `Core.FileSystem.DownloadOriginCouldNotCopiedThrough` | 3 | The download origin could not be copied through the held file handles. |
| `Remote.Sftp.EfsFileNotIdentified` | 3 | FileCat could not identify the EFS-protected file opened for upload. |

### Trust that changed in another session (test 3)

Refusals of the kind “changed, review again”, but the thing to review is a server's key or certificate.

| Message | Test | English text |
|---|---|---|
| `Remote.Ftp.CertificateQuestionNotPersisted` | 3 | The approved certificate question cannot be persisted as a new pin. |
| `Remote.Ftp.CertificateTrustChangedInAnotherSession` | 3 | Certificate trust changed in another session. Review the current certificate again. |
| `Remote.Sftp.HostKeyTrustChangedInAnotherSession` | 3 | Host-key trust changed in another session. Review the current key again. |

### Which of two things is meant (test 5)

A renaming, a result word of a folder comparison, the reason why overlapping folders are not synchronized, and a move onto itself are not named by the rule.

| Message | Test | English text |
|---|---|---|
| `Core.JobTitles.RenameItemTo` | 5 | Rename “{name}” to “{newName}” |
| `Core.Names.TreeDiffKindName` | 5 | [same] same / [leftOnly] only left / [rightOnly] only right / [leftNewer] newer left / [rightNewer] newer right / [different] different / [typeMismatch] file / folder / [unknown] undecided |
| `Core.Compare.SynchronizingCouldCopyIntoItself` | 5 | Synchronizing them could copy a folder into itself, or remove the source as an item only in the target. |
| `Core.Jobs.SourceDestinationSameItemNothingTo` | 5 | Source and destination are the same item; nothing to move. |

### Before something is replaced or sent (test 1)

Refusals that tell the person to keep the existing file or to review the current version before replacing it; and a warning before an upload.

| Message | Test | English text |
|---|---|---|
| `Core.Analysis.OutputNameAlreadyExists` | 1 | The output name already exists. Keep it and choose another filename; guarded external replacement is unavailable. |
| `Core.Analysis.ReviewedReplacementUnavailable` | 1 | Reviewed replacement requires an adapter that can verify the expected destination at commit. Keep the existing file. |
| `Core.Analysis.ThatSavedComparisonAlreadyExistsKeep` | 1 | That saved comparison already exists. Keep it and choose another name. |
| `Core.Analysis.SavedComparisonCountLimitHasReached` | 1 | The saved comparison count limit has been reached. Keep existing comparisons and review storage first. |
| `Core.Analysis.ThatComparisonNameExistsKeepExisting` | 1 | That comparison name exists. Keep the existing comparison and choose another name. |
| `Core.Analysis.ThatInventoryNameIdentityAlreadyExists` | 1 | That inventory name or identity already exists, or the catalog is full. Keep existing files and choose another name. |
| `Core.Analysis.AnotherSavedAnalysisWriterActiveKeep` | 4 | Another saved-analysis writer is active. Keep existing files and try again when it finishes. |
| `Core.Edit.ThisLocationCannotSaveEditedCopy` | 1 | This location cannot save the edited copy without risking replacement of an existing file. Choose a different location. |
| `Core.FileSystem.DirectoriesMergedItemByItemNever` | 1 | Directories are merged item by item, never replaced wholesale. |
| `Remote.Sftp.SparseUploadUsesMoreSpace` | 1 | The upload sends the full logical contents of the sparse file. The server copy may use more disk space. |
| `Remote.Sftp.NotWrittenDestinationChangedDuringUpload` | 1 | Not written: the destination changed on the server during the upload. Review its current version before replacing it. |
| `Remote.Sftp.NotWrittenDestinationChangedBeforeReplacement` | 1 | Not written: the destination changed on the server before non-atomic replacement. Review its current version before replacing it. |

### Limits of a cleanup recipe (tests 1 and 2)

Help texts that a person reads before cleaning up what a recipe found.

| Message | Test | English text |
|---|---|---|
| `Core.Analysis.RecipeGeneratedBuildOutputLimitations` | 2 | A same-named C#, F#, or Visual Basic project file supplies context. Review the exact files and whether they can be rebuilt. |
| `Core.Analysis.RecipeApplicationCacheLimitations` | 1 | The rule covers the Default profile in this recorded layout. The browser may use these files. Synchronized or offline content can have other side effects. |
| `Core.Analysis.RecipeUnmeasuredLocationsLimitations` | 1 | Issue records can be sampled. Unknown size remains unknown, and a measurement issue alone gives no reason to remove an entry. |
| `Core.Analysis.RecipeLargeExtraDataLimitations` | 1 | Allocation can be shared. Streams and forks can be required by an application or record its provenance. |

### Saved analyses and their private history (tests 2 and 4)

Pending or unconfirmed removals and replacements of FileCat's own analysis files, not of the person's files.

| Message | Test | English text |
|---|---|---|
| `Core.Analysis2.OnlyPendingAnalysisWhoseSavedFile` | 2 | Only a pending analysis whose saved file is present can be restored. |
| `Core.Analysis2.AnalysisSavedInHistory` | 2 | The complete analysis was saved in rolling history. Retention affects only this private history store. |
| `Core.Analysis2.HistoryRetentionRemovalNotConfirmed` | 4 | A history retention removal was not confirmed. |
| `Core.Analysis2.HistoryHasPendingPrivateMaintenanceFresh` | 4 | History has pending private maintenance. Fresh explicit recovery is required before automatic capture. |
| `Core.Analysis2.HistoryRemovalNotConfirmed` | 4 | History removal was not confirmed. |
| `Core.Analysis2.IncomingPrivatePublicationNeedsFreshRecovery` | 4 | The incoming private publication needs fresh recovery inspection. |
| `Core.Analysis2.PreviousPrivatePublicationNeedsFreshRecovery` | 4 | The previous private publication needs fresh recovery inspection. |
| `Core.Analysis2.FinishPendingMaintenanceBeforeReplacingThis` | 4 | Finish pending maintenance before replacing this analysis. |
| `Core.Analysis2.FinishRestorePendingReplacementBeforeAnother` | 4 | Finish or restore the pending replacement before another named-analysis operation. |
| `Core.Analysis2.PrivateMaintenanceEntryReplacedNoMutation` | 4 | The private maintenance entry was replaced. No mutation was authorized for its replacement. |

### The list changes, not the files (test 2)

Command descriptions; two say “Original files are not deleted”, one “without deleting their files”.

| Message | Test | English text |
|---|---|---|
| `Core.CommandDescriptions.FindIntersect` | 2 | In Find criteria or results: keep only results matching a new search. Original files are not deleted. |
| `Core.CommandDescriptions.FindSubtract` | 2 | In Find criteria or results: remove new matches from this result list. Original files are not deleted. |
| `Core.CommandDescriptions.FindHideSelected` | 2 | In Find results: hide selected entries from this list without deleting their files. |

### Deleted files and the disk that is scanned for them (test 2)

Reasons why FileCat does not write to that disk now, three of them alternatives before “Choose a folder on another disk, …”; and how far a recovered or damaged file can be relied on.

| Message | Test | English text |
|---|---|---|
| `Core.Jobs.ScanChangeWithoutPlace` | 2 | This change does not say where it writes, so FileCat does not make it now. Close FileCat (which ends the scan) and do it then. |
| `Core.Jobs.ScanCannotTellDisk` | 2 | FileCat cannot tell which disk this change writes to ({path}). |
| `Core.Jobs.ScanOnScannedDisk` | 2 | {path} is on the disk being scanned. |
| `Core.Jobs.ScanCannotTellWhetherScanned` | 2 | FileCat cannot tell whether {path} is on the disk being scanned. |
| `Core.Jobs.CheckFileBeforeRelyingOnIt` | 2 | Check the file before relying on it. |
| `Recovery.Recovery.NoDeletedItemsOnVolume` | 2 | No deleted items were found on this {fileSystem} volume. Deleted files leave traces only until their entries or space are used again. |
| `Recovery.Recovery.ReadingDrivesNotAvailable` | 2 | Reading drives directly is not available here: make an image of the drive on another drive, then open the image. |
| `Core.Operations.WhereNameStartsGuessSoIt` | 2 | Where “{name}” starts is a guess, so it is recovered with {f5}, whose report says so. |
| `Remote.Sftp.CheckFileBeforeRelying` | 2 | Check the file before relying on it. |

### Undo (test 2)

The title of an undo operation, an undo that did not start, and an undo without steps.

| Message | Test | English text |
|---|---|---|
| `Core.JobTitles.UndoOperation` | 2 | Undo: {title} |
| `Core.Jobs.InverseCouldNotStart` | 2 | The inverse could not start. |
| `Core.Jobs.NothingToUndo` | 2 | nothing to undo |

### Interrupted work and what is still to be reviewed (test 4)

They say less clearly than others what was left or kept, or only what to look at. `Remote.Sftp` TimeNotKept and TimesNotKept: a wrong time can steer a later “replace older files”. `Core.Names` JobKindName and JobStateName: the operation's kind in the detail of a problem (“Requested action”) and its state (“Interrupted”, “Reconciliation”).

| Message | Test | English text |
|---|---|---|
| `Application.Drafts.ReviewedLinuxCopyKeepsLinksAt` | 4 | A reviewed Linux copy keeps links at their source, and every selected item is a link. |
| `Core.Edit.InspectFolder` | 4 | Inspect {folder}. |
| `Core.Edit.FolderHoldsForeignFiles` | 4 | [editFolder] This edit's folder also holds {names}, which FileCat did not make. / [workingFolder] This edit's working folder also holds {names}, which FileCat did not make. / [retainedCopy] This retained copy also holds {names},… |
| `Core.Edit.FolderHoldsLeftovers` | 4 | [editFolder] This edit's folder also holds {names}, named the way FileCat names what it leaves behind when work on an edit is interrupted. / [workingFolder] This edit's working folder also holds {names}, named the way FileCat nam… |
| `Core.Edit.FolderHoldsForeignAndLeftovers` | 4 | [editFolder] This edit's folder also holds {foreign}, which FileCat did not make, and {leftovers}, named the way FileCat names what it leaves behind when work on an edit is interrupted. / [workingFolder] This edit's working folde… |
| `Core.FileSystem.ObjectModeFlagsChangedDuringFinder` | 4 | The object, mode or flags changed during the Finder Hidden call. Inspect its current state. |
| `Core.Jobs.CopyPublished` | 4 | Copy published |
| `Core.Jobs.FinderHiddenLeftUnchangedLink` | 4 | Finder Hidden was left unchanged for the link. |
| `Core.Jobs.StorageReviewArtifactsFillThisJournals` | 4 | Storage review artifacts fill this journal's write allowance; existing evidence was retained. |
| `Core.Jobs.JournalChangedBeforeAcknowledgmentPublication` | 4 | The journal changed before acknowledgment publication; review remains pending. |
| `Core.Jobs.NewStorageAcknowledgmentMissingReviewRemains` | 4 | The new storage acknowledgment is missing; review remains pending. |
| `Core.Jobs.NewStorageAcknowledgmentReportPairCould` | 4 | The new storage acknowledgment/report pair could not be verified; review remains pending. |
| `Core.Jobs.CopiedRetiredObjectsNeedReviewAfter` | 4 | The copied and retired objects need review after publication. |
| `Core.Jobs.TransferStoppedAtSize` | 4 | {detail} {count} of {size} were copied. Retry continues where it stopped once FileCat has checked that the file is unchanged. |
| `Core.Jobs.SourceRemovalCheckedSeparately` | 4 | Source removal checked separately |
| `Core.Jobs.RetirementUncertainDetail` | 4 | Retirement is uncertain: {detail} |
| `Core.Tools.NameStillRunningThisItemWhen` | 4 | “{name}” was still running for this item when the job was canceled; it was left to finish. |
| `Core.Names.JobKindName` | 4 | [copy] Copy / [move] Move / [recycle] Recycle / [delete] Delete / [createDirectory] Create directory / [createFile] Create file / [rename] Rename / [extract] Extract / [restore] Restore / [checksum] Checksum / [attributes] Attrib… |
| `Core.Names.JobStateName` | 4 | [planning] Planning / [queued] Queued / [running] Running / [awaitingDecision] Waiting for your decision / [pausing] Pausing / [paused] Paused / [stopping] Stopping / [canceled] Canceled / [interrupted] Interrupted / [reconciliat… |
| `Remote.Sftp.TimeNotKept` | 4 | The server did not keep this file's modified time: on the server it shows when the file arrived. |
| `Remote.Sftp.TimesNotKept` | 4 | [one] The server did not keep the modified time of {count} uploaded file, which is this one: on the server it shows when the file arrived. / [other] The server did not keep the modified times of {count} uploaded files, this one a… |
| `Remote.Sftp.NotWrittenDestinationLinkChanged` | 4 | Not written: the destination link changed before replacement. Review the server before trying again. |
| `Remote.Sftp.NotWrittenDestinationDisappeared` | 4 | Not written: the destination disappeared before non-atomic replacement. Review the server before trying again. |
| `Remote.Sftp.SavedVersionDisappeared` | 4 | The saved destination version disappeared. |

### Where deleted items go (test 2)

Refusals, but they say that the bin or trash is not used.

| Message | Test | English text |
|---|---|---|
| `Core.Resources.LocationDoesNotSupportRecycleBin` | 2 | [recycleBin] This location does not support the Recycle Bin. / [macTrash] This location does not support the Trash. / [trash] This location does not support the Trash. |
| `Core.FileSystem.TrashFolderBelongsToSomeoneElseLink` | 2 | The trash folder belongs to someone else or is a link, so FileCat does not use it. |

## 4. Cases at the edge that got no mark

- **`FileCat.Archives` (807 messages, no mark).** Every text is a refusal or a technical detail of a format. The sentences that say what happened to an archive are in `Core.Archives` and `Core.Cab`, and those are marked. Two kinds of sentence were near a test, but their like ones in the marked catalogs have no mark either: password protection that needs a file or hidden names (`Archives.Writing` `HiddenNamesForNoRegularMembers`, `HiddenNamesForNoFileData`; `Core.Archives` `PayloadPasswordProtectionRequiresAtLeast`, `PayloadPasswordProtectionRequiresNonemptyFile`), and "FileCat does not change the cabinet" as a statement of what FileCat can do (`Archives.Cab` `NotChangedBecauseOfDamage`, `HostReadOnly`; 15 texts in `Core.Cab`).
- **"Unavailable while FileCat runs as administrator/root"** (applications, terminals, file associations, nested archives, OpenPGP checks, drag export). They refuse a function and say nothing about data. Exceptions with a mark: recovery, undo, and what is not saved or not trusted while FileCat is elevated.
- **`Core.CommandDescriptions` Copy, Move, SwapPanels, ChooseTarget, LocationMenuSource, LocationMenuTarget.** They name source and target panel (test 5), but they describe a command and confirm nothing. The sample of EX14 (`EXPERIMENTS.md`) has no mark on Copy and ChooseTarget. It has one on Delete, so Delete is marked. HiddenData, ChangeJournal and FindDeleted have none in the sample and none here.
- **`Core.JobTitles` ChangeAttributesOfItem(s), RenameItem(s), the titles that create links, CreateFolder, CreateFile.** They name what is changed or created, not a source and a target of a copy or move. `Platform.Windows.Elevation.ChangeAttributesTitle` has the same English text and a mark, because it stands in the consent for administrator rights.
- **`Core.Jobs.ErrorAdvice`** (19 forms, one of them "The file is encrypted (EFS) and the destination cannot keep it encrypted."). The sample of EX14 has no mark on that sentence. `Core.Jobs.SkippedItEncryptedDestinationCannotKeep` says that the item was skipped for this reason and is marked.
- **`Core.Compare`: "Not synchronized: …" with a reason** (12 texts). They say why a file is left out, nothing about what stays. The words of the plan itself (copy, replace, remove, excluded, newer on the left) are marked.
- **`Core.State`: a password that the keyring could not save or remove** (7 texts). "Could not" without a consequence; the like texts `WindowsCredentialManagerCouldNotSave` and `…Remove` in `Platform.Windows.Windows` have no mark. Settings that another session changed or removed: "changed, review again".
- **`Core.State` refusals at start** (launch guard, other sessions). They say who holds the guard or what to close. None says what was or was not changed, so test 6 gave no mark. Three of them ask for a command with `sudo` and are marked by test 3 (section 3).
- **`Core.Verification`, `Core.Operations`: good signatures and "not checked".** Only the verdicts that warn are marked.
- **`Core.Records`: owner, access rules, rights, encryption, change journal.** Facts of a report. The labels of rights have the same English text as marked ones in `Platform.Windows.Permissions`, where a person edits them.
- **`Core.Search`, `Core.Metadata`, `Core.Network`, `Core.Selection`, `Core.Commands`.** No message meets a test.
- **Others:** a copy that lost the sparse attribute (`Core.Jobs` 2 texts, `Remote.Sftp.SparseFileSentWhole`: only more room on the disk), links that are not followed, limits against decompression bombs, privacy statements of analysis reports, technical evidence about how a deleted file was found (`Recovery.Recovery`). No loss of data and nothing to approve.

## 5. Corrected on the way

- `Core.HiddenData.SearchHelp` told a person on Linux what macOS does: the sentence is gone from the form for Linux.
- `Core.Records.HfsStructureCutShort`: the possessive stood behind a parenthesis ("(inside its HFS wrapper)'s"). The sentence is "Only … of the … bytes of the volume header inside its HFS wrapper could be read".
- Four texts that can be read in two ways have a note for translators.
