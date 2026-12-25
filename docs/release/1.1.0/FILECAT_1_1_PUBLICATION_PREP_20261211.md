# FileCat 1.1.0: publication preparation, 11 December 2026

This is the prepublication snapshot. The owner later approved both steps, and the
[publication result](FILECAT_1_1_PUBLICATION_RESULT_20261211.md) records their completed checks.

The owner gave **GO** and authorized creation and push of the stable tag. Annotated tag `v1.1.0` has object
`3552006c9bc04c179220a86941a0372f6b0e0d88` on private GitLab and peels to the same source as
`v1.1.0-rc.1`: `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19`. The later documentation commits on `main`
are not part of the package source. No private GitLab Release or public 1.1.0 material has been created.

## Private Release dry run

The read-only `eng/ci/gitlab/promote_release.py` dry run passed. Both tags point at the pinned source; the
private `filecat-drafts/v1.1.0-rc.1` package has exactly 34 files matching the three manifests by downloaded
size and SHA-256; no `v1.1.0` Release exists. It would create a private Release with 34 links and the pinned
[release notes](RELEASE_NOTES_1.1.0.md), SHA-256
`7e4c1a7b02ced0ae60820e5888fc77a4e8544ce9d620c8a885f0b2a886c88378`.
The [dry-run receipt](evidence/promotion-dry-run-v1.1.0.json) has SHA-256
`bfc1a2b166bab1bec1780864f5e7d1ec5eeed011699d04fb44993181790f01c3` and records
`ReleaseCreated: false`. Creating the Release requires the owner's separate approval.

## Public website dry run

The 34 verified candidate files were copied to a clean site-builder input folder. The site builder resolved
the stable tag, packed two source archives from its source tree, and produced 61 site files. Under
`/releases/1.1.0/` it produced 37 downloads plus `index.html`; `SHA256SUMS` lists the 36 other downloads.
All six HTML pages have the visible header time `11 Dec 2026, 10:57:20 UTC`. The output is under
`E:\FileCat\.tmp\release-1.1.0\website-publication\final-site\`; an exact copy of its
[site manifest](evidence/site-manifest-v1.1.0-prepublish-20261211.json) has SHA-256
`35eda1bf6cc83d06a1a6427316272df3d0c4adca475518f1da793422e6f50a96`.

The FTPS dry run connected with TLS 1.3 and the checked certificate pin. Its complete plan is **41 uploads,
4 replacements, 16 unchanged, 0 extra server files and 0 deletions**. The uploads include the 37 downloads,
the 1.1.0 release page, `/download/`, and both `/update/v1/` JSON files. The replacements are the existing
home, releases index, privacy and security HTML pages, to advance their visible update time and release links.
No upload was performed. Public upload requires the owner's separate approval. If delayed beyond the uploader's
six-hour freshness window, rebuild with a fresh UTC header time and repeat the dry run before publication.
