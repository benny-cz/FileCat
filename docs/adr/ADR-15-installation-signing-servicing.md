# ADR-15: Installation scope, code signing, and servicing

**Status:** Decided (2026-09-27). Signing amended on 2026-11-20 (DEC-12): SignPath Foundation declined FileCat on
2026-10-31.

## Decision

- **Artifacts** come from `eng/publish.ps1`:
  - a per-machine Inno Setup installer (`PrivilegesRequired=admin`) of the self-contained ReadyToRun build;
  - a portable ZIP with a `FileCat.portable` marker, keeping state in `Data/`;
  - a framework-dependent ZIP, which receives .NET servicing independently;
  - an SBOM.
- **Checking the files at installation (2026-12-23).** Windows' code integrity check, through which Smart App Control works,
  holds each program file that is new to the PC when it is first loaded, for up to about ten seconds and one after another.
  So before Setup's last page, `FileCat.AdminLauncher.exe --check-files "<installation folder>"` maps every program file of the
  installation once, sixteen at a time and for two minutes at most. No code of the files runs, no setting of any protection
  changes, and Setup goes on whatever the result.
  [What it brings](../design/FILECAT_WINDOWS_FIRST_START_PLAN.md#phase-1-what-the-measurements-say)

  Setup runs as administrator, so it runs this launcher from its own temporary folder, never from the installation folder:
  outside Program Files, ordinary accounts may write there. Nor does it run `FileCat.exe`, which would start the .NET runtime
  elevated with the user's environment (I644).
- **Signing (amended 2026-11-20, DEC-12)** uses the owner's individual-validated SSL.com certificate through eSigner,
  in CI's protected `signing` environment, which the owner approves for each run. It signs the Windows payloads, both
  Setups and their uninstallers for a release candidate. The explicitly labeled, unsigned previews came first, as
  decided while SignPath Foundation was the planned route; it declined FileCat on 2026-10-31.
- **Servicing** is explicit, with no updater. A security release follows within 14 days after relevant .NET Patch Tuesday fixes
  ([SERVICING.md](../SERVICING.md)).
- **Update check (amended 2026-11-03 and 2026-12-09).** Automatic checks are on for new profiles and can be turned off
  in Privacy; saved off preferences stay off. At startup a request goes to FileCat's website, `www.filecat.eu`, for its
  update file ([UPDATE_CHANNEL.md](../UPDATE_CHANNEL.md)) unless the last check finished less than a day ago; a check
  still running when the main window closes is not remembered, so the next start asks again. An administrator window
  or a root FileCat, which keeps no settings and so cannot see the user's choice, never checks automatically (I670). A
  newer release uses the same dialog as Help → Check for updates and can be skipped by version; offline checks stay
  silent. Help's explicit check works even when automatic checks are off. FileCat never downloads or installs update
  packages. Requested network locations and optional network services can also connect; the update preference does not
  control them. Through 1.0.0 the check asked the GitHub releases API, which has been unreachable since 2026-12-07; from
  1.1.0 it reads the website's file, follows redirects only within the website, offers only pages under its
  `/releases/`, and, when it gets no valid answer, says only that the check could not be completed.

## Consequences

The TV-13 items that need real infrastructure remain manual:

- Smart App Control enforcement on a clean machine;
- installed versus portable helper trust;
- signature inventory.

ReadyToRun startup was measured at about 0.9 s warm (TV-01).
