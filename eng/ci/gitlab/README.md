# FileCat CI on GitLab (one baseline with GitHub)

FileCat's CI is defined once, in the GitHub Actions workflows under `.github/workflows/`. GitLab runs the same
definitions; nothing about CI is maintained twice.

* `.gitlab-ci.yml` and `eng/ci/gitlab/workflows.json` are **generated** from the GitHub workflows by
  `eng/ci/gitlab/generate.py`. Never edit them by hand.
* Every GitLab job runs one GitHub job (one per matrix combination) through `eng/ci/gitlab/run_github_job.py`, which
  executes that job's own steps the way a GitHub runner does: the same contexts and expressions, the same shell commands,
  step outputs, `GITHUB_ENV`/`GITHUB_PATH`, `if`, `continue-on-error`, timeouts, job outputs and skip propagation.
* The GitHub workflows are not changed by any of this, so they keep working on GitHub unchanged.

The workflows translated are listed in `config.json`: `ci`, `windows-signing-pilot` and `windows-signing-dry-run`.

## After changing a GitHub workflow

```
python3 eng/ci/gitlab/generate.py
python3 -m unittest discover -s eng/ci/gitlab -p "test_*.py"
```

Commit the regenerated files with the workflow change. The `gitlab:generated-files` job (and `generate.py --check`)
fails when they are out of date, and the interpreter refuses to run a job whose workflow file no longer matches the
SHA-256 recorded in `workflows.json`. `test_dry_run.py` dry-runs every job of the real workflows; it fails when a
workflow starts using an expression feature or an action that `run_github_job.py` does not handle yet.

## GitLab project setup (once)

1. **Runners.** Register project runners (Settings > CI/CD > Runners) with the shell executor and these tags:
   `filecat-linux-x64`, `filecat-linux-arm64`, `filecat-windows-x64`, `filecat-windows-arm64`, `filecat-macos-arm64`
   (`config.json` maps GitHub's `runs-on` labels to them). Every job carries tags, so GitLab's hosted runners never take
   FileCat jobs and use none of the compute-minute quota.
   Also turn off **Enable instance runners for this project** (same page). While a GitLab.com Free project may use
   instance runners, GitLab refuses every pipeline of an account without identity verification ("Identity verification
   is required in order to run CI jobs"), before it even reads the rules, although no FileCat job could run there.
   Each machine needs what GitHub's images provide for FileCat's steps: Git (Git for Windows with its bash on Windows,
   `core.longpaths=true`), PowerShell 7 (`pwsh`), Python 3.12 (`python3` on Linux and macOS, `python` or `py` on
   Windows; or set `FILECAT_PYTHON`), and the packaging tools the package jobs use.
   * `setup-python` gives each job its own virtual environment made from that Python, so steps may `pip install`.
     On Debian/Ubuntu install `python3-venv` and `python3-pip` (GitHub's image has pip in the system Python too).
   * macOS with python.org's Python: it has no CA certificates until its "Install Certificates" command runs; set
     `SSL_CERT_FILE=/etc/ssl/cert.pem` in the runner's `environment` instead.
   * Linux: GitLab's shell executor starts jobs through `su`, which opens a logind session with a user D-Bus. GitHub's
     jobs have no ambient session bus (the workflow starts its own with `dbus-run-session` where it needs one), and on a
     desktop image that bus would start GNOME Keyring without a login collection. Set
     `DBUS_SESSION_BUS_ADDRESS=disabled:` in the runner's `environment`. (The interpreter itself sets GitHub's umask 022.)
   * FileCat's package jobs expect a clean machine: no FileCat package installed before the job. On a runner marked
     disposable (below) the interpreter sees to that (see "A kept machine" at the end).
   * Linux: a kernel with Landlock ABI 8 (on Ubuntu 24.04 the HWE kernel, 7.0; the original 6.8 has ABI 4, and the
     archive worker and reviewed-output tests then fail), and what GitHub's images and a desktop install carry and the
     tests call: `acl` (setfacl), `bubblewrap`, `7zip`, `udisks2` and the desktop fonts (the x64 runner's font packages).
     A cloud image lacks them. PowerShell for arm64 comes from the PowerShell release's arm64 `.deb`
     (packages.microsoft.com has none).
   * Windows: Visual Studio Build Tools with the C++ workload and a Windows SDK (the App and privileged-host builds call
     `eng/Build-PrivilegedBootstrap.ps1`, which finds them with `vswhere`), and a .NET that FileCat's restricted picture
     worker can find. That worker starts with only `SystemRoot` in its environment, so its app host locates .NET through
     the registry value Microsoft's .NET installers write, `HKLM\SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64`
     `InstallLocation` (the 32-bit view). A .NET installed by script lacks it, and then every picture and PDF test times
     out; install .NET with Microsoft's installer or set that value to its folder. The worker runs on the newest runtime
     in that folder, which the jobs do not change.
   * Windows: GitHub's image has Developer Mode on, so its tests can create symbolic links as a standard user; without
     it those link fixtures skip.
   * Windows client (Windows 11) runners that run jobs elevated, as GitHub's do: set `FILECAT_CI_SESSION_SHELL_TOKEN=1`
     and keep the runner's user signed in. GitHub's x64 runners are Windows Server, where FileCat's Windows 11-only
     permission and security-pipe tests skip. On a client they run, and the medium-integrity test scripts would only
     relabel the elevated token, which FileCat's own process checks refuse; with this setting they run the tests under
     the desktop session's UAC-filtered token instead (`eng/validation/Invoke-WithSessionShellToken.ps1`).
   The .NET SDK from `global.json` is
   installed on demand by the `setup-dotnet` emulation, into `RUNNER_TOOL_CACHE` (default: the system temporary folder;
   set it in the runner's `environment` to keep SDKs across reboots).
   The jobs that run tests then put the runtime that FileCat's packages ship beside that SDK
   (`eng/Install-ShippedRuntime.ps1`), because the SDK's own is older. If the SDK is installed on the machine instead, the
   jobs must be able to write to its folder.
2. **`FILECAT_GITLAB_RUNNERS`** (CI/CD variable, not protected): the runner kinds that exist, e.g.
   `linux-x64,windows-x64,macos-arm64`. Jobs for other kinds are left out of pipelines; a job that needs one of them
   runs anyway and logs that the missing platform did not run. While the variable is empty, pipelines have no jobs.
3. **Disposable machines.** FileCat's scripts treat `GITHUB_ACTIONS=true` as "a throwaway CI machine": they then run
   installer round trips and destructive device tests. The interpreter sets it only where the runner's own environment
   has `FILECAT_DISPOSABLE_RUNNER=true` (runner `config.toml`, `environment = [...]`). Set that only on VMs that are reset
   after use, never on a workstation.
   * Run each runner under an account used only for CI, and set `FILECAT_RESET_USER_STATE=1` in its `environment`:
     the interpreter then removes FileCat's per-user state folders (`ApplicationData`/`LocalApplicationData` +
     `FileCat`) when each job starts, as a fresh hosted runner would have none. Without it, profiles, locks and
     journals left by one job's tests make the next job's tests fail ("Another FileCat session is saving this state").
     On macOS this needs a separate user: .NET ignores `HOME` for those folders there, so a runner under a person's
     account would use (and with this setting, clear) that person's real FileCat profile.
   * Linux runners need it: the Linux test jobs' dependency step (`eng/validation/configure-linux-ci-mirror.py`)
     refuses to run anywhere else. Those jobs also need passwordless `sudo` for the runner's user (loop devices, mounts,
     apt, Samba) and leave the machine changed (installed packages, `/etc/samba/smb.conf`), so keep a Linux runner in a
     VM with a snapshot to return to.
4. **Signing.** GitLab Free has no environment approvals, so the jobs of the `signing` and `release` environments are
   generated as manual jobs that exist only on protected refs, and `eng/signing/Assert-SigningEnvironment.ps1` (GitLab
   branch) refuses unless the job was started by hand, on protected `main` or a protected `v*` tag, by a user listed in
   `FILECAT_SIGNING_APPROVERS`. The automatic `package` job of a candidate tag runs the same script with `-Preflight`:
   it checks the protected ref, the ref kind and that approvers are listed, but not the hand start or the starter, which
   only the signing job has.
   * Protect `v*` tags (Settings > Repository > Protected tags); `main` is protected by default.
   * Add `ESIGNER_USERNAME`, `ESIGNER_PASSWORD`, `ESIGNER_CREDENTIAL_ID`, `ESIGNER_TOTP_SECRET` and
     `ESIGNER_CERT_SHA256` as **Protected** and **Masked** (hidden) variables, and `FILECAT_SIGNING_APPROVERS` (GitLab
     usernames, comma-separated).
   * As on GitHub, agents never start signing jobs; only the owner does.
   * The credentials reach only the steps that map them in the workflow: the interpreter removes every `secrets.*` name
     and GitLab's job token from the steps' environment.
5. **Manual runs.** CI/CD > Pipelines > Run pipeline, with `FILECAT_WORKFLOW` set to `ci` (packaging without a tag),
   `windows-signing-pilot` or `windows-signing-dry-run`. GitLab now creates projects with "Minimum role to use pipeline
   variables" set to "No one allowed" (Settings > CI/CD > Variables); choosing a workflow needs it at Owner. A run
   without variables uses `ci`.

## Where GitHub's release features land on GitLab

* `softprops/action-gh-release` (draft releases) uploads to the project's generic package registry instead:
  `filecat-drafts/<tag>`, one package file per asset, each checked against GitLab's own SHA-256 and never overwritten.
  `eng/Assert-DraftReleaseAssets.ps1` verifies it by downloading every file again. When an upload or a check of the
  draft gets no answer (a lost connection, a timeout, a server error), the check is tried again for up to about four
  minutes (`FCGH_UPLOAD_RETRY_DELAYS` sets the waits, in seconds), and the upload is made again, three uploads at most,
  only while the draft does not hold the file.
* The signing records of a candidate go to `filecat-signing-records/<draft name>`, a pilot's files to
  `filecat-signing-pilot/<draft name>`, each with a `DRAFT-NOTES.txt` carrying the draft's title and notes. The project
  is private; these drafts are never published. `GitLabDrafts.psm1` uploads them with the same patient checks and at
  most three uploads as the draft above, and never overwrites a file either.
* Job artifacts become GitLab job artifacts of the producing job (`.gitlab-ci-artifacts/<job>/`), downloaded by the jobs
  that need them; each upload records per-file SHA-256s that `download-artifact` checks.

## Not emulated, or different

* `concurrency`: use GitLab's auto-cancel of redundant pipelines and `interruptible` (set on every non-manual job).
* Environment approvals: replaced by the manual job and the approver list above.
* Push `paths-ignore`: honoured by the interpreter (every job of a records-only push ends as skipped).
* Canceled and timed-out jobs: on Linux and macOS each step runs in its own session (so a step timeout ends all it
  started), which GitLab's signal to the job's process group does not reach; the interpreter ends the running step
  itself when it is signalled. A runner killed outright (SIGKILL, a reboot) still leaves that step running.
* `RUNNER_TEMP` and the tool cache are real paths without links, as on GitHub (macOS's temporary folder is below the
  `/var` link, which FileCat's path checks refuse).
* A kept machine instead of a fresh VM per job: when a job ends, the interpreter releases what it attached from its
  `RUNNER_TEMP` (Windows virtual disks, such as the FAT test disk that otherwise keeps a drive letter; per-user
  uninstall entries of tools installed there, such as Inno Setup, whose next acquisition refuses to share one; Linux
  loop devices and their mounts, with `sudo -n`; macOS disk images), then deletes the folder. Each job's start does the
  same for earlier jobs that could not (GitLab ends a canceled Windows job with its process tree): a live job's folder
  holds an open (on POSIX, locked) `.fcgh-owner` file. `FCGH_KEEP_TEMP=1` in the runner's environment keeps every
  job's folder, and what it holds, for inspection. On a runner marked disposable it also purges FileCat's own Debian
  packages (`kept_runner_packages` in `config.json`, with `sudo -n`) when a job starts and when it ends: the Linux
  package job installs the `.deb` it built and leaves it installed. Other machine changes a workflow makes stay, so
  steps that change the machine must be repeatable (the Samba test share is added once).
* .NET processes ended by force leave a diagnostics socket and two debugger pipes each in the temporary folder, and the
  tests end many. On a kept Linux or macOS machine a job's start deletes those of the runner's account whose process has
  ended. By December 2026 the Mac runner's folder held 37,000 of them, and a test that listed it over SFTP timed out.
* Processes a job leaves running end with it, as GitHub's runner ends them: those whose environment still carries the
  job's `RUNNER_TRACKING_ID` (a step clears it for a process that is to outlive the job). On a kept Linux or macOS
  machine, MSBuild's reusable build nodes and the compiler server otherwise lived on into later jobs. macOS shows no
  one the environment of Apple's own programs, so a leftover `/bin/sleep` survives there; GitLab Runner ends a Windows
  job's processes itself.
* Promotion: `eng/ci/gitlab/promote_release.py` makes the GitLab Release of a qualified candidate. It downloads every
  file of `filecat-drafts/<candidate tag>` again, checks it against GitLab's own SHA-256 and against the three platform
  manifests whose SHA-256s the GO names (version, candidate reference and source commit pinned), checks the notes'
  SHA-256, that the candidate tag and the release tag both point at the source commit and that no Release exists yet,
  and only with `--create` (the release owner's word, after the GO) creates the Release with links to those exact files.
  GitLab Releases have no draft state, so the Release is visible to every project member at once; never delete the
  drafts package version it links. The release tag itself starts no pipeline: `ci.yml` runs for tags with a hyphen,
  which candidates and previews have. `--verify-existing` checks a Release afterwards. Tests: `test_promote_release.py`.
  Publication elsewhere (`eng/Promote-StableRelease.ps1`, winget, AUR, the APT site) still targets GitHub.
* A job's uploads share one GitLab archive, so they share one expiry (`artifacts_expire_in` in `config.json`: 2 days)
  instead of each upload's `retention-days`. A green pipeline uploads about 620 MiB, mostly packages. GitLab.com's
  free 10 GiB per project counts only the repository and LFS, not job artifacts or packages, so the short expiry
  keeps the usage figures small, not the project under its limit. GitLab still keeps each branch's latest successful
  pipeline's artifacts while the project's "Keep artifacts from most recent successful jobs" setting is on.
