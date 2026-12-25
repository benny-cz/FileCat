# Terminal P6: one reviewed MTP file deletion

## Route and boundary

In Windows terminal device storage, F8 reviews permanent deletion of one focused ordinary file. The device list, storage root, folders, unavailable rows and marked selections do not enter this route. The review requires the exact word `DELETE`, names the selected file and its listed size, and shows its complete device path, file object ID and parent object ID with F3 at 60×18. Esc creates no job or journal. The screen says that the device has no Trash or Undo for this action.

The review captures a fresh named walk to the parent folder, current delete access and the selected device row. Its shared job request carries the selected file ID and parent ID. The MTP worker rechecks the parent and selected row at job start, refuses an ID substituted at the same name, and rechecks the named parent and exact source ID before each retryable delete call. It calls WPD Delete on the selected ID with recursion disabled. A mutation attempt writes a `device-delete` journal intent and outcome. Existing desktop MTP delete and rename jobs also refuse a substituted object when their selected row carries an ID.

## Checkpoint evidence

- WSL private MTP terminal fixture: 18 passed, zero failed. New cases cover Actions discovery, exact typed confirmation, full path and object IDs, 60×18 review, Escape with unchanged fixture bytes and no job or journal, selected-ID substitution and revoked delete capability.
- Windows offline MTP capability, evidence and disconnect filter: 11 passed, two environment skips, zero failed.
- Desktop MTP move-journal regression: three passed, zero failed.
- Windows terminal device-list refusal: one passed, zero failed. F8 at the device list produces no job or journal and explains how to select a file.
- Windows terminal project: Release build, zero warnings and errors. The test project reports existing platform-analyzer warnings in unrelated archive tests.

A physical WPD delete has not been run: `Get-PnpDevice -Class WPD -PresentOnly` reported zero devices on the Windows host. The live-device gate must verify old/new object IDs, actual device bytes and absence, cancellation and disconnect behavior, journal outcomes, and recovery after an interrupted call. The mixed-version live-device interlock, Windows signing and clean install are still open. Win11 VMware is unavailable. This checkpoint is not a Windows release claim.
