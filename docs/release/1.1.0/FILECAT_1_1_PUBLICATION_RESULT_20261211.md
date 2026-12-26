# FileCat 1.1.0 publication result — 11 December 2026

The owner separately approved creating the private GitLab Release and publishing the 1.1.0 website after
the [GO and publication preparation](FILECAT_1_1_PUBLICATION_PREP_20261211.md). Annotated `v1.1.0` remains
at source `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19`, the same source as `v1.1.0-rc.1`.

## Private GitLab Release

The private release was created with 34 links
to the unchanged `filecat-drafts/v1.1.0-rc.1` package. The creation command checked both tags, the pinned
release notes and manifests, and downloaded and hash-checked all 34 package files before posting. Its
[creation receipt](evidence/promotion-created-v1.1.0.json) has SHA-256
`71c6d1b2ef9a2666fe72ff75634ef7adf10bd2c956a04eb62e7ecf4538d38318` and `ReleaseCreated: true`.
A separate `--verify-existing` run fetched every Release link and checked all 34 files against the manifests;
its [verification receipt](evidence/promotion-verified-v1.1.0.json) has SHA-256
`64f5cd5eed16faddc30a3e19ea042cf8659724146c61829b41443e512a692391` and
`ReleaseLinksVerified: 34`.

## Public website

The [1.1.0 release page](https://www.filecat.eu/releases/1.1.0/) is live. The build contained 61 site files,
including 37 downloads under `/releases/1.1.0/`: the 34 candidate files, two source archives and
`SHA256SUMS`. The exact [site manifest](evidence/site-manifest-v1.1.0-prepublish-20261211.json) has SHA-256
`35eda1bf6cc83d06a1a6427316272df3d0c4adca475518f1da793422e6f50a96`. All six HTML pages show the
visible header update time `11 Dec 2026, 10:57:20 UTC`.

The pinned TLS 1.3 FTPS plan was **41 uploads, 4 replacements, 16 unchanged, 0 extra server files and 0
deletions**. The four previous HTML pages were saved at
`E:\FileCat\.tmp\release-1.1.0\website-publication\server-backups\20261211T110832Z\` before replacement.
The upload completed with exit code 0. Its post-upload HTTPS check fetched all 45 changed files, including
the page, downloads, `/download/`, and both `/update/v1/` feeds; every response was 200 and matched the
site manifest's SHA-256. The expected redirects, HSTS header and disabled directory listings also passed.
The [stable update feed](https://www.filecat.eu/update/v1/stable.json) reports version `1.1.0` and the
1.1.0 page URL.

The tagged pipeline's final GitLab network recheck timeout remains the documented GO exception; the
independent 34-file registry check and the private Release link verification passed. No CAB requalification
was run, in line with the owner's decision.
