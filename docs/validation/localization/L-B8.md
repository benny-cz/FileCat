# L-B8: servers and recovery of deleted files

2026-12-23. The part (L-B8a) converts `src/FileCat.Remote` and `src/FileCat.Recovery`. It was converted beside L-B3 to L-B6 and stands
after L-B3 in the history.

## The result

Connections to SFTP, FTPS and FTP servers, the questions about their keys and certificates, transfers to and from them, the search for
deleted files and lost partitions, and the access to drives on Linux and macOS speak through the catalogs of the two components.

| Component | Areas | Messages | Texts | Findings before | After |
|---|---|---:|---:|---:|---:|
| `FileCat.Remote` | `Sftp`, `Ftp`, `Remote` | 307 | 321 | 402 | 0 |
| `FileCat.Recovery` | `Recovery`, `Unix`, `Names` | 245 | 298 | 484 | 0 |

`part:L-B8a` is under `converted` in `ratchet.json`. No `LocalizedText.Rendered(…)` and no marker `pending` is left in the two projects.
`eng/localization/accepted/L-B8a.json` holds 405 conversions.

## Changed English texts

The lists were computed: a small program rendered the old expressions with sample values and the new messages with the same values, both in
the format of the United States. A second script compared all 619 texts with the old code: apart from the quotation marks of E-01, 484 are
word for word the old ones. The other 135 were read. They follow these rules.

| Rule | Before | Now | Messages |
|---|---|---|---|
| E-01 | "a.txt" no longer exists on the server. | “a.txt” no longer exists on the server. | 14 messages that name a file, a folder, a key file or a host in quotation marks |
| E-06 | All 1 connections to {server} are busy | The 1 connection to {server} is busy | `Sftp.AllConnectionsBusy` |
| E-06 | {server} did not answer within 1 seconds. | … within 1 second. | `Sftp.NoAnswer`, `NoAnswerAfterReview` |
| E-06 | continued at 1 bytes; holds 1 bytes of the … | 1 byte | `Sftp.UploadContinuedAt`, `ServerHoldsOtherSize`, `Recovery.DeviceHasOtherSize` |
| E-06 | It also had 1 alternate data stream(s), which are not recovered. | It also had 1 alternate data stream, which is not recovered. | `Recovery.AlternateStreamsNotRecovered` |
| E-06 | in 1 unit of 64 KiB; FileCat decompresses them | … decompresses it | `Recovery.StoredCompressed` |
| E-06 | Its record lists its 1 pieces. | … its 1 piece. | `Recovery.RecordListsPieces` |
| E-06 | All 1 places the other half allows are in use … | The 1 place the other half allows is in use … | `Recovery.AllPlacesInUse`, `OnePlaceBeginsLike…`, `NoPlaceClearlyThisFiles` |
| E-06 | The lists of contents of 1 deleted folder may go on … | The list of contents of 1 deleted folder may go on … | `Recovery.ListsMayGoOn` |
| E-06, E-02 | lies where partition 1 and 2 is now; partition 1 and 2 and 3 is now | partitions 1 and 2 are now; partitions 1, 2, and 3 are now | `Recovery.LostPartitionOverlaps` |
| E-06 | about 1 seconds left | about 1 second left | `Recovery.SearchProgressSeconds` |
| E-13 | 4 MiB; 512 bytes; 2 GiB | 4.0 MiB; 512 B; 2.0 GiB | every size in `Recovery` that is not a fixed limit or a unit: `FreeSpaceUnreadable`, `SpaceInNoPartition`, `DiskSearchReadAll`, the three `VolumeTitle…`, `BytesNotFound`, `BytesLost`, `ListsMayGoOn`, `SearchProgress…`, a volume's row details |
| E-09 | 1200 pieces | 1,200 pieces | the counts in the messages of the rows above; in another regional format its own digits and marks |
| C-14 | known_hosts could not be read (Access to the path is denied), so no key is trusted without it. | known_hosts could not be read, so no key is trusted without it: Access to the path is denied. | `Sftp.KnownHostsNotRead` |
| C-14 | the last stop of a foreign message was cut or added | the message as its source wrote it | `Sftp.UploadRestarted`, `UploadsNotContinued` |
| E-05 | F4, F5 and the like in sentences | the key that the person has bound | `ServersDoNotReportChanges`, `FilesNotCreatedOnServers`, `EditsGoThroughSessions`, `NotUploadedDestinationNotOrdinary`, `NotMovedDestinationNotOrdinary`, `ServerItemChangedSinceReview`, `NeverChangesSourceCopy`, `OnlyReadsCopy`; nobody who keeps the default keys sees a difference |
| E-15 | a name, path or foreign text of any length | at most 80, 160 and 256 characters inside a sentence | all; the paths in `UploadWithoutEfs…` and `InspectKeptFiles` are whole up to 16,000 |

Limits and places that the old text wrote in whole units ("MiB" or "KiB" after a whole number) stay so: `KnownHostsFileTooLarge`, `KnownHostsLineTooLong`,
`TopologyOutputExceededBudget`, the four messages about a found boot sector and a lost partition. The place of a partition is a size or the
number of a sector (`DiskPlaceUnit`), so no unit stands beside a number as a word.

## The check before and after

| | Before | After |
|---|---:|---:|
| `check --package L-B8a` | 886 errors (A-01 855, A-04 18, A-08 2, A-12 11) | 0 |
| Exemptions, `FileCat.Recovery` | 1 | 47 |
| Exemptions, `FileCat.Remote` | 0 | 24 |

The exemptions: `[Technical]` 45 and `[return: Technical]` 6 stand on identifiers (names on the D-Bus, system calls, extensions and banners
of SFTP, pipe names, checksum names); the 20 markers are

| Kind | Where | Reason |
|---|---|---|
| stored-form | `Fat.cs`, `Ntfs.cs` | "Orphans", "Lost folder N", "Record N": names in the paths of deleted items |
| stored-form | `RecoveryProvider.cs` | "Volume N": the name of a row that code reads back |
| stored-form | `Ftp/CertificateTrust.cs` | the first line of the file with the pinned certificates |
| stored-form | `Sftp/Connections.cs` | the label in the system's password store |
| technical | `Unix/DBus.cs`, `Unix/UnixDevices.cs`, `Ftp/FluentFtp.cs`, `Sftp/SftpProvider.cs`, `Sftp/Channel.cs`, `ContentSignature.cs` (whole file) | the socket and options of the system's services, the names of the FTP guest account, a service's or server's own message, a record's text for the debugger, first bytes of file formats |

A search with the compiler for every place where a text turns into a plain string found two in the two projects, `RecoveryProvider`'s evidence
of a listed item and the name of a disk's bus; both are only shown.

## Decided

- Names that are a part of a path of a deleted item stay English, although people see them: the path is looked up again, and one that
  changed with the language would lead nowhere.
- The label of a saved password is always English, with its own words for the protocols: it stays in the system's password store when the
  language changes.
- The text that said why a partition of the backup table was found was shown nowhere. It is gone.
- `UDisksDidNotOpenUnmountFirst` stays one message of two sentences.
- A refusal of the Linux broker is known by the name of its D-Bus error, not by words.

## What later parts see

- Texts now: `DBusException.PermissionsRefusal`, `LinuxBrokerOutcome.Detail`, `UnixDisks.LinuxUse`, `RecoveryItem.Evidence` and `LossNote`,
  `RecoveryVolume.Warnings`, `Title` and `FileSystemText`, `RecoveryEntryTag.Reasons` and `Notes`, `RecoveryVolumeTag.FileSystem` and
  `Details`, `FreeSpaceSearch.Volume`, `RecoveryProvider.SearchHint`, `IRemoteInteraction.Inform`, `HostKeyCheck.Problem`,
  `RemotePath.ProblemWithName`, `SftpServerQualification.Refusal` and `EditorRefusal`, `SftpPermissionMutation.GroupIdRefusal`,
  `CertificateInfo.Problems`, `RemoteErrorText.Reason`.
- Values now: `RecoveryVolume.Found` (`VolumeProof` with its kind and place), `RecoverySearchKind`, `TrustFileBound`.
- `SftpExecutorBase.Remote(path, failure, action)` takes the whole title of a failed step, "Could not …".
- `DeviceInUseException`, `RemoteListingLimitException` and `ConnectCanceledException` word themselves.
- L-B14 converts the terminal's `RecoverySearchHintText`, which `LocalTerminalSession.cs` still wraps.
- `Fault.New<X>` looks for a public constructor `(string)` or `(string, Exception)` when the error happens. An optional second parameter does
  not count and ends in a `MissingMethodException`. Every call in the two projects was compared with the constructors.

## Tests

- New: `RecoveryTextTests` (16 cases, FileCat.Core.Tests): the cause of a loss, the obstacle to a drive, the broker's refusals by name.
  `RemoteTextTests` (4 cases, FileCat.Remote.Tests): the English label of a saved password, English in the record of a refused rename while
  the window has another language.
- Changed expectations: `RecoveryJobTests` by E-13 and E-06 (rows above); `PartitionSearchTests` check the kind and the place of a proof
  instead of a phrase. The other tests changed for the new types only.

| Tests | System | Passed | Skipped | Failed |
|---|---|---:|---:|---:|
| FileCat.Remote.Tests, whole | Windows, ordinary rights | 2,623 | 226 | 0 |
| FileCat.Remote.Tests, whole, with `main` of 23 December | Ubuntu 24.04 in a virtual machine of its own, OpenSSH 9.6 and pyftpdlib 1.5.9 | 2,840 | 80 | 0 |
| FileCat.Core.Tests, recovery, partitions, volumes, servers | Windows, ordinary rights | 632 | 132 | 0 |
| The same and 15 more classes that use the two projects | Ubuntu 24.04 in WSL | 646 | 36 | 0 |
| FileCat.Platform.Windows.Tests, recovery and devices | Windows | 252 | 84 | 0 |
| FileCat.Terminal.Tests, recovery, servers and 8 more classes | Ubuntu 24.04 in WSL | 258 | 3 | 1 |

- Two of the 2,840 needed a second run in the virtual machine: they start a helper program that they look for in a checkout, and the first
  run had none beside it. The second run repeated the classes of FTP jobs, folder reviews, server edits and passwords (269 tests, no failure).
- The failed terminal test pressed a key before the other panel's listing was complete; it passed in four further runs and is corrected
  (list in [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md)).
- Not run: the 31 cases that need a prepared account of its own on a server, 29 against a lab server, the tests with images of real disks,
  and macOS. Desktop classes, and all projects on the three systems, run with the whole-solution runs of the merge request.
- What the screens show in "qps-ploc" is taken together with the next parts and stands in their record.
