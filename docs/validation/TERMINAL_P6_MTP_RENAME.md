# Terminal P6: one reviewed MTP rename

## Route and boundary

In Windows terminal device storage, F2 now reviews the one focused ordinary file or folder. It requires a complete device listing, no marks, a selected object ID, and the provider's rename capability. The Actions menu and panel footer expose F2 only for that selection. The review shows the old and proposed device path, and F3 shows complete paths and the selected object ID at 60×18. An unchanged, invalid or overlong new name cannot submit. Esc creates no job. Occupied names are refused by the device worker; there is no device Trash or Undo claim.

The review captures the current named parent chain, storage access, and selected row. The shared job request carries the parent object ID and the selected item ID. At job start the MTP worker rechecks the parent, access and selected listing. It refuses a substituted object and checks the named parent, exact source ID and proposed name vacancy again before each retryable rename call. A mutation attempt writes a `device-rename` journal intent and outcome.

## Checkpoint evidence

- Windows terminal project: Release build, zero warnings and errors.
- WSL private MTP terminal fixture: 16 passed, zero failed. New cases cover Actions discovery, full original/proposed paths and object ID, 60×18 review, Escape with no job or journal, selected-ID substitution, and revoked rename capability.
- Windows offline MTP capability, evidence and disconnect filter: 11 passed, two environment skips, zero failed.
- Desktop MTP move-journal regression: three passed, zero failed.

A physical WPD rename has not been run. The live-device gate must verify old/new names and object IDs, name collision, cancellation and disconnect behavior, journal outcome, and actual device state. Win11 VMware is unavailable. The mixed-version live-device interlock, Windows signing and clean install gates remain open, so this is not a Windows release claim.
