# FileCat update channel

From 1.1.0, FileCat's desktop app learns of new releases from FileCat's website, `www.filecat.eu`. This document is
the contract between the app and the website: the website's layout, the exact format of the two update files, and
what a FileCat build does with each answer. The release worker publishes the update files from it.
[`UpdateCheck`](../src/FileCat.App/Services/UpdateCheck.cs) implements it, and `UpdateCheckTests` read this document's
examples to check that FileCat still accepts them.

The check only reports a newer release and offers its page. FileCat never downloads or installs an update; in-app
updating, with a signed channel of its own, comes in a later release. The terminal UI has no update check.

FileCat 1.0.0 asked GitHub's releases API instead. GitHub has answered 404 since 7 December 2026, so a 1.0.0 build
says that no stable release has been published: its users learn of 1.1.0 from the website.

## The website

The website keeps every released version, not only the newest.

| Address | What it holds |
|---|---|
| `https://www.filecat.eu/releases/` | Every release, newest first, each linking to its page. FileCat offers this page when an answer names no page that it accepts. |
| `https://www.filecat.eu/releases/<version>/` | One release: its notes, files, packed sources and SHA-256s, for example `/releases/1.1.0/`. A release's page stays when newer releases come. |
| `https://www.filecat.eu/update/v1/stable.json` | The stable channel's update file: the newest stable release, and only that one. |
| `https://www.filecat.eu/update/v1/preview.json` | The preview channel's update file: the newest release of any kind, previews included, and only that one. |
| `https://www.filecat.eu/update/v1/freshcode/release.json` | Freshcode's feed for the current stable release, with a summary from its public release notes and its FileCat.eu download page. |

`<version>` is written exactly as in the update file's `version`, without a leading `v`: `/releases/1.1.0/`,
`/releases/1.2.0-preview.1/`. At first the website holds only 1.1.0, so both update files name it.

The `v1` in the update files' path is the version of their format. A later, incompatible format gets `/update/v2/`,
and the `/update/v1/` files stay, kept current, for the builds that read them.

## Which build reads which file

- A build whose version has no prerelease label reads `stable.json`: 1.1.0, and also 1.1.0's release candidates,
  which call themselves 1.1.0 ([I634](release/1.0.0/evidence/E-I634-candidate-version-identity.md)), so a candidate
  is never offered the release it becomes.
- A build whose version has a prerelease label reads `preview.json`: a preview such as 1.2.0-preview.1, and a build
  made directly from the sources, whose version carries `-dev` (for example `1.0.0-dev`).
- Build metadata after a `+` does not count.

## The request

- One `GET` of the build's update file over HTTPS, through the system proxy if there is one. Besides `Host`, which
  HTTP needs, it has two headers: `User-Agent: FileCat/<version>` (for example `FileCat/1.1.0`) and
  `Accept: application/json`. It carries no cookie and no other identifier.
- Automatically at startup while **Settings → Privacy → Automatically check for updates** is on, and not again until
  the last finished check is a day old. A check cut short by closing FileCat is made again at the next start. An
  administrator window, or FileCat running as root, never checks automatically. **Help → Check for updates** asks
  whenever the user chooses it, also with the automatic check off.
- The whole check, headers and body, has 20 seconds.
- Redirects (301, 302, 303, 307 and 308): FileCat follows at most 3, each only to an `https` address on
  `www.filecat.eu` with the default port and no user name; a relative address is one on the website. A redirect
  anywhere else, `filecat.eu` and `http` included, ends the check unfinished. Serve both files directly, with status
  200; in particular, `www.filecat.eu` must not redirect to `filecat.eu`.

What the website learns is what any web server logs: the time, the IP address the request came from, the file asked
for and the User-Agent, that is FileCat's version ([PRIVACY.md](PRIVACY.md)).

## The update file

A JSON object ([RFC 8259](https://www.rfc-editor.org/rfc/rfc8259)) in UTF-8, at most 64 KiB (a real one is about
150 bytes), served with status 200. `Content-Type: application/json` is recommended; FileCat does not check it.

| Property | Required | Value |
|---|---|---|
| `schema` | Yes | Exactly `filecat-update/1`. |
| `version` | Yes | The release's version, without a leading `v` and without build metadata: two to four numbers of up to nine digits each, separated by dots, then optionally `-` and a prerelease label of up to 64 letters, digits, dots and hyphens that starts with a letter or a digit. For example `1.1.0` or `1.2.0-preview.1`. |
| `page` | Yes | The release's page, `https://www.filecat.eu/releases/<version>/`. |
| `published` | The release worker always writes it | When the release was published, in UTC, as `YYYY-MM-DDThh:mm:ssZ`. Informational: FileCat 1.1.0 does not read it. |

- FileCat ignores other properties, so the format can grow within `v1` without breaking the builds that read it.
- A property may appear only once, and nothing may follow the object. JSON has no comments and no trailing commas.
- A UTF-8 byte order mark is tolerated, but leave it out.

Versions compare as [`ReleaseVersion`](../src/FileCat.Core/State/ReleaseVersion.cs) compares them: number by number;
with equal numbers, a release is newer than its own prereleases (1.1.0 after 1.1.0-rc.2); prerelease labels compare
identifier by identifier, numeric ones as numbers (`preview.10` after `preview.9`).

## Examples

`stable.json`, and `preview.json` too, while 1.1.0 is the newest release (the time is an example):

```json
{
  "schema": "filecat-update/1",
  "version": "1.1.0",
  "page": "https://www.filecat.eu/releases/1.1.0/",
  "published": "2026-12-20T12:00:00Z"
}
```

`preview.json` once a 1.2.0 preview is published; `stable.json` still names 1.1.0 until 1.2.0 itself comes:

```json
{
  "schema": "filecat-update/1",
  "version": "1.2.0-preview.1",
  "page": "https://www.filecat.eu/releases/1.2.0-preview.1/",
  "published": "2027-02-01T12:00:00Z"
}
```

## What a build does with the answer

| Answer | Help → Check for updates | Automatic check at startup |
|---|---|---|
| A valid file naming a newer version than the build's | The *Update available* dialog: **Not now**, **Skip this version**, **Open release page** | The same dialog, unless the user skipped that version; it waits while another dialog is open |
| A valid file naming the build's own version or an older one | "FileCat *build's version* is the latest release." | Nothing |
| Any valid file, to a development build (a prerelease label with a `dev` identifier, such as `1.1.0-dev`) | "This is a development build (*build's version*); the latest published release is *version*." | Nothing: a development build is never offered an upgrade |
| No answer (offline, a name that does not resolve, a TLS failure); any status but a success (2xx) or a redirect that FileCat follows, 404 included; a redirect off the website, or more than 3 redirects; more than 64 KiB; no whole answer within 20 seconds; not JSON, another `schema`, a missing or malformed `version` or `page`, or a repeated property | "The update check could not be completed. FileCat's releases are listed at https://www.filecat.eu/releases/." | Nothing |

FileCat never says that no release exists: an answer it cannot get or read says nothing about the releases. An
automatic check counts as done whatever its answer, so the next one comes a day later; only a check cut short by
closing FileCat is made again at the next start.

**Open release page** opens, in the default browser and only when the user chooses it, the file's `page` when that is
an `https` address on `www.filecat.eu` with the default port, no user name, and a path under `/releases/` without
percent-escapes; otherwise it opens `https://www.filecat.eu/releases/`. It opens the address as FileCat checked it,
with the host in lower case and the default port left out.

The answer is untrusted text: FileCat shows `version` only in the form above, and opens only a page that passes the
rule above. There is no signature: the offer opens a web page and installs nothing.

## Publishing a release

1. Put the release's page, `/releases/<version>/`, and its files on the website, and add the release at the top of
   `/releases/`. Check every file against the release's manifests (SHA-256).
2. Then, last, so that no build is offered a page that is not there yet, update the update files from the examples
   above, with `page` set to the release's page:
   - a stable release: `stable.json` and `freshcode/release.json`, and `preview.json` too unless that names a newer preview;
   - a preview: `preview.json` only.
3. Check what the website serves:
   - `curl -sS -o /dev/null -w '%{http_code} %{size_download} %{redirect_url}\n' https://www.filecat.eu/update/v1/stable.json`
     prints `200`, a size of at most 65536 bytes, and no redirect address; the same for `preview.json`;
   - each file parses as JSON and names the release that should be there;
   - in the release's own build, **Help → Check for updates** says that it is the latest release, and in a build of
     the release before it, it offers the new release and **Open release page** opens the new page.
4. Keep the pages of earlier releases, and keep the `/update/v1/` files current when a later format comes.

To withdraw an update offer in the app, point its update file back at the previous release. That release's page stays.

Serve the app's update files with a short cache lifetime, for example `Cache-Control: max-age=3600`, so that a proxy's
copy does not hide a new release for long.

### Scoop and mise

`eng/website/build_site.py --update-files VERSION` also builds the Scoop bucket and the mise version
list from the validated release assets. Include the previously published stable release folders with
`--release` so the builder can reproduce the bucket's history and keep prior mise versions available.
The Scoop history starts at 1.1.0. Both channels follow the selected stable release. A preview never
becomes the current package in either channel.

Publish with `eng/website/upload_site.py --allow-update-files` as part of the approved release upload.
The uploader writes the release files first and advertises the package versions after their metadata
is in place. It refuses to replace the published Scoop history or remove previously listed mise versions.
After publishing, check `git ls-remote https://www.filecat.eu/scoop/bucket.git` and the public
`/mise/filecat-tui/versions.json` against the stable release. The clients download versioned packages
and verify their SHA-256 using the Scoop manifest or the release's `SHA256SUMS`.

### Search engine notifications

After a successful website publish, `eng/website/upload_site.py` sends Bing IndexNow the changed HTML
pages included in the live sitemap. It uses the canonical `www.filecat.eu` URLs. A dry run or
verification-only run sends no notifications.

The publishing machine reads the IndexNow key from `~/.filecat-website-indexnow.key`. Set it up once
with a random hexadecimal key and publish the matching text file at `https://www.filecat.eu/<key>.txt`
using a scoped upload. Keep the local key file out of Git. The uploader checks the public file before
notifying Bing. A publisher without a configured key logs that notification was skipped.

Bing HTTP 200 confirms receipt. HTTP 202 confirms receipt with key validation pending. Check crawl and
indexing status separately in Bing Webmaster Tools. If a notification fails after the website has been
verified, retry with `--publish --indexnow-page releases/VERSION/index.html` on the same staged site.
Repeat `--indexnow-page` for any other affected HTML pages in that site's manifest.
