# Retained dependency license and notice texts of the terminal frontend

This folder is the reviewed notice snapshot of `filecat-tui`, the FileCat terminal frontend. It has the
schema of `licenses/dependencies` (the desktop app's snapshot), and `eng/DependencyNotices` and
`eng/ArtifactSbom` read it the same way. Its package set is exactly the resolved graph of
`src/FileCat.Terminal.CompatHost/packages.lock.json`, including RID alternatives. A package listed here is
not necessarily shipped in every terminal artifact.

`eng/TerminalNotices/make-terminal-notice-snapshot.py` writes the folder, and the same script with
`--check` verifies it offline against the lock file and the restored NuGet archives. Do not edit the
retained texts or `index.json` by hand: change the lock, run the script, then review the differences.

For each package the snapshot retains the following texts:

- The license and notice members of the restored NuGet archive (`nuget/<id>/<version>/`). The archive's
  SHA-256 and its NuGet content hash are pinned in `index.json`.
- If the archive carries no license text, the license file of the package-declared source repository at the
  declared commit (`upstream/<owner>/<repo>/<commit>/`). Each record has the source URL and Git blob ID.
  The `Microsoft.Extensions.*` and `System.*` 11.0.0 packages carry only their third-party notices, so
  they also retain `LICENSE.TXT` from `dotnet/dotnet` at their declared commit.
- If a package declares no source commit, the exact SPDX `license-list-data` text of its NuGet license
  expression, next to its NuGet copyright declaration. This applies to ColorHelper 1.8.1 and
  JetBrains.Annotations 2026.2.0, both MIT.
- `TextMateSharp.Grammars` 2.0.5 declares the commit of TextMateSharp 2.0.5 but no repository URL. The
  record says that the URL was inferred from its sibling package.

The .NET 10 runtime pack and apphost pack records and texts are copied from `licenses/dependencies`,
because both payloads use the same serviced runtime.

Known gaps are listed in `KnownFullTextGaps`. TextMateSharp.Grammars embeds grammar and theme resources
from other projects, mostly Visual Studio Code extensions, and their per-grammar texts are not inventoried
yet. Native components need their own artifact audit. That includes Onigwrap's Oniguruma build, whose
notice the archive's `THIRD-PARTY-NOTICES.TXT` carries. This snapshot does not certify complete notices,
OSI-only eligibility or a reproducible binary.
