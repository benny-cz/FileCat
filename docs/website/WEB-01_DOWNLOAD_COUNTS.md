# WEB-01 — live per-file download counts

**Priority:** P3 website follow-up. **Issue:** WEB-01.
**Status (13 Dec 2026):** the live website-link counter is public and the one-time 1.1.0 historical baseline
is imported and verified. The dedicated `filecat` MySQL database holds both InnoDB tables. No scheduled
log-processing task is required.

## Measurement

Each website release-file link goes through `/download/counter.php?id=<fixed ID>`. An allowed GET increments
one MySQL row and responds 302 to the unchanged static file URL. The actual installer is still served by Apache.
The release page reads the current totals from the same endpoint when it loads. Direct static asset URLs are
available and are not counted after cutover. Retries and bots can count again; these are **starts**, not people,
completed transfers, or installations. No cookie, visitor ID, IP or User-Agent is stored in the counter table.
Normal HTTP server logs still exist.

The one-time historical baseline counts successful static-file GET 200/206 entries **strictly before** the
recorded UTC cutover. That earlier metric also includes direct links, retries, range requests and bots. It is
combined with later website-link starts, so the page explains both sources. The uploader records the cutoff
immediately before its first HTML replacement; this avoids overlap, though a few direct-file requests during
publication may be outside both metrics. There is no recurring log job or
Codex automation; the earlier daily download-counts automation is paused.

## Small public surface

- `eng/website/build_site.py --live-download-counts` generates a fixed allowlist from the 37 published 1.1.0
  assets, routes site links through their 24-character SHA-256 IDs, and leaves original file URLs and bytes alone.
- `eng/website/content/counter.php` accepts only GET with either no parameter (read counts as JSON) or one
  allowlisted ID (increment and redirect). It never takes a URL or path from a request, never streams a binary,
  and redirects even when MySQL is unavailable. Invalid IDs return 404. Count reads fail closed with 503.
- `eng/website/content/live-counts.js` is first-party, fetches once on page load, writes only `textContent`,
  and leaves a dash when unavailable. The CSP allows scripts only from this site; it still excludes other sites.
- The PHP configuration is `/data/filecat-download-counter.php`, outside `/public_html`. Use
  `eng/website/private-counter-config.example.php` as a shape only. Never put a real secret in the repository,
  generated site, upload plan, shell history or chat. The two InnoDB tables in
  `eng/website/live-counter-schema.sql` are installed in the dedicated `filecat` database. Czechia gives its
  `filecat` account database privileges without `GRANT OPTION`, and the account cannot create a narrower
  runtime account. Its access is confined to this separate database. Use
  `eng/website/install_private_counter_config.py --install` to enter the database password at a hidden local
  prompt and upload the private config over pinned FTPS with mode 600; it does not persist the password locally.

## Rollout and one-time history

1. The dedicated database and tables are ready. Install the private PHP config outside the web root using the
   interactive helper, then confirm PHP has PDO MySQL and can read the config. Use the provider's current runtime,
   patched by the host. Record no secret values in release evidence.
2. Build the site with the verified 1.1.0 asset folder, `--live-download-counts` and a fresh `--updated-at` UTC
   time. Dry-run `upload_site.py`; review only the intended website changes, including `counter.php`, JS,
   `.htaccess`, and six HTML pages. The uploader compares PHP source over pinned FTPS and other files over HTTPS.
   Owner approval is required for **this website upload** by the 1.1.0 release plan.
3. The uploader records the UTC cutover in its build output before changing the first public page. It puts PHP/JS first and checks
   the counter JSON and invalid-ID response before changing any page links. Then check a real website link's
   302 to the correct static URL, the new
   count on reload, and the original direct URL. The valid-link check adds one test start. Back up replaced files.
   If any check fails, restore the previous pages and `.htaccess`; keep the static files available.
4. After the host archives the local day containing the cutover, run `seed_live_downloads.py` with the published
   manifest, `eng/website/download-counts.json`, the exact activation UTC time and a private output SQL path.
   It downloads only bounded archived logs over pinned FTPS, keeps aggregate per-file counts, and excludes
   log lines at or after cutover. Review the aggregate totals and execute the generated SQL once as a database
   administrator with phpMyAdmin's partial import disabled. Its transaction and import marker make replay of the same cutover a no-op. Verify the marker
   hash and count totals, then keep the aggregate receipt without raw logs. No new website upload is needed.

The first archive was unavailable on 11 Dec because the host closes the day before archiving it. Do not invent
zero historical downloads. If an archive is missing, leave the historical import pending and preserve the
recorded cutover; never import a partial day or overlap the live period.

The single local Codex run at 15:00 Europe/Prague on 12 Dec found the archive and prepared the SQL. It stops
after that run. The old daily static-count task remains paused.

## 12–13 Dec historical import

The archived 11 Dec HTTP log was available over pinned FTPS. The importer found **342** successful static-file
GET 200/206 requests before `2026-12-11T18:17:57Z` across the 37 published file IDs. The Windows x64 setup
file accounts for 146 of those requests. The aggregate SHA-256 is
`f3fb45e9f90b7e82f9547cb63db01962a61cf0eddd0465f46e40024206303dec`. The per-file aggregate
is preserved in `eng/website/download-counts-history-1.1.0.json`; it contains no visitor data.

On 13 Dec, phpMyAdmin inserted the original batch marker
`fca7038ad17aee0af2637e90b967676588f0f31fafb7e9ea5e1d28047c1b55c9`, but its subsequent
`ROW_COUNT()` check returned zero. All 37 count statements therefore applied no additions. The public JSON
still totaled 154 across the 37 IDs; Windows x64 setup was 3 and `SHA256SUMS` was 7. The original marker is
**not proof** that this baseline applied. Do not rerun the original SQL file.

The recovery SQL in `.tmp/release-1.1.0/website-publication/live-counts-history-20261211-repair.sql` uses
an independent marker and gates every count statement against that marker directly. It was imported with
partial import disabled. phpMyAdmin reported 37 updated rows, one inserted recovery marker, and a commit.
The stored recovery marker is `ffd38b51bec08ff8a9252d017b9bdc851e99b214f293112b2c28fa5ca02eebd4`
with the cutover and aggregate hash above. The public JSON then totaled **496**, exactly 342 more; Windows
x64 setup was **149** and `SHA256SUMS` was **22**. The live 1.1.0 release page displayed those two counts.
No release file or website page was changed for this import.
The SQL generator now checks marker absence directly and writes the marker last, avoiding `ROW_COUNT()`.

## 11 Dec publication result

The owner approved this hosting change and publication. The private config was installed at `/data/` with mode
600 through the interactive, pinned-FTPS helper. The upload saved all seven replaced files, added `counter.php`
and `live-counts.js`, and replaced six HTML pages and `.htaccess`; it deleted nothing and changed no release
file. The visible page header says `Updated 11 Dec 2026, 18:11:14 UTC`. The UTC cutover receipt records
`2026-12-11T18:17:57Z` just before the first public page changed.

The uploader verified PHP source over pinned FTPS, the changed site files over HTTPS, live JSON, rejection of an
unknown ID, redirects, HSTS and directory listing protection. The browser displayed numeric counts on the release
page; a `SHA256SUMS` test through the counter added one start. The original direct `SHA256SUMS` URL still answered
HEAD 200 and byte-range GET 206, with no count change. The earlier `.htaccess` AppImage route was preserved.

The archived log was processed with this command from the repository root (audit record only):

```powershell
python -I eng/website/seed_live_downloads.py `
  --site-manifest .tmp/release-1.1.0/website-publication/live-counts-ready/site-manifest.json `
  --snapshot eng/website/download-counts.json `
  --cutover-utc 2026-12-11T18:17:57Z `
  --output .tmp/release-1.1.0/website-publication/live-counts-history-20261211.sql
```

The original SQL file contains the failed marker-first form; do not execute it again. Keep the aggregate
receipt and never publish raw logs.

## Direct static URLs

The owner asked to recheck live counting of direct requests to the existing release-file URLs and chose to
preserve their immediate 200/206 responses. The initial counter therefore counts website-link starts; direct
requests after cutover remain outside its live metric. A `.htaccess` rewrite to PHP plus a 302 back to the file
would count direct requests, but changes the first response and can break clients that do not follow redirects.
It is not enabled. Apache's normal `.htaccess` rules cannot both update MySQL and leave an ordinary static-file
response untouched. A server-side file handoff such as X-Sendfile might preserve 200/206 and range support after
an internal PHP count, but Czechia has not documented that module for this hosting. Verify host support and
test HEAD, byte ranges, caching, outage behavior and exact file bytes before considering that route. Archived
HTTP logs can reconcile direct-origin requests after the day closes, without a Codex task, but cannot provide
live direct-request numbers. Browser or intermediary cache hits are not visible to origin-side counting.

## Security and operations checks

The public PHP route has no write or administration mode, redirects only to generated local paths, uses a
prepared atomic upsert, and has a two-second database timeout. The provider's database account has broader
privileges within the dedicated `filecat` database; keep its private config out of the web root and inaccessible
to other hosting users. Return generic errors and log no request details. Check host PHP execution and the
private config path before rollout. After rollout, a failed DB write still downloads the file; the count can
understate starts during an outage. Monitor only with a manual health check when maintaining the website.

## 11 Dec security review

The live site has one first-party script and no inline scripts, form, iframe or third-party resource. Its HTTPS
pages and counter responses have CSP, HSTS, `nosniff` and `no-referrer`; the counter JSON is `no-store` and
exposes only the 37 file IDs and integer totals. Invalid IDs and methods are rejected before database access.
The public FTP tree has no config, backup or diagnostic files. The private config is outside `public_html` in a
mode-700 directory, with file mode 600; a direct HTTP path to it answers 404. The server exposes no PHP version
header. Apache's generic static 403/404 pages lack those security headers, but the tested 404 page did not reflect
the requested path. This is low-priority hosting hardening, not a reason to add another public script.

The remaining practical risk is an anonymous caller repeatedly requesting a valid counter ID: it can inflate
the public number and use PHP/MySQL capacity. There is no visitor identifier or cookie with which to enforce a
reliable per-person limit. The site keeps serving static files if the counter database fails. Monitor for unusual
spikes and ask the host for an edge limit on this one path if abuse occurs; do not add a fragile User-Agent or
Referer filter. The provider's local `filecat` database account can also alter schema, although it is isolated to
this counter database. Check whether Czechia can reduce that local account to `SELECT`, `INSERT` and `UPDATE`
after the historical import; its separate remote-IP access is for administration, not automated website use.
The administration session expired before that control could be verified. No immediate website change was needed.
