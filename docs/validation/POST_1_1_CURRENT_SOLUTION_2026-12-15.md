# Current branch solution test closeout — 15 December 2026

## Remount-regression source, default-off solution

Source commit `d2a09e1416951162b9d2df964d18a97621b6225b` adds the native ecryptfs remount test without changing the product assembly. The requested worktree's default-off `dotnet build FileCat.slnx -m:1 --no-restore -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false` passed with **0 warnings and 0 errors**; the [build log](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/remount-solution-build.log) SHA-256 is `b294af5a04be128c5e4a2f6d38f949fb861bac677ca4db67fa23b7cbc8d5cf0f`. The ordinary Core DLL remained `d22472fd483f783194e9be65f93fe2eafab44aecd67635f51de05600ef8a974d` SHA-256.

The existing Ubuntu 24.04.4 WSL2 x86_64 VM, kernel `6.18.58.1-microsoft-standard-WSL2`, ran one `dotnet test FileCat.slnx -m:1 --no-build --no-restore -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false --logger trx` from `2026-12-15T21:59:24Z` through `23:13:16Z`, exit **0**. Every project, including App, ran as ordinary `marek` UID 1000 at nice 10 and idle I/O priority. The worktree stayed on 9p; a private mount namespace bound a verified Rendering output copy and Core's native fixture directory to ext4 under `/tmp/filecat-solution-ext4.jHmXIHa1`, and supplied an ext4 analysis fixture. The initial focused Core and Rendering preflight passed. No Docker container was used.

| Project | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| App | 4,031 | 493 | 0 |
| Application | 45 | 2 | 0 |
| Core | 13,512 | 655 | 0 |
| Platform.Windows | 438 | 2,479 | 0 |
| Remote | 2,496 | 342 | 0 |
| Rendering | 1,143 | 14 | 0 |
| Terminal | 1,043 | 37 | 0 |
| **Total** | **22,708** | **4,022** | **0** |

The **26,730** cases and seven test-assembly and TRX hashes are in the [parsed summary](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/remount-solution/solution-summary.json), SHA-256 `70b9d73d6a63882f1485cb3df20586c5e48bcbd564109e20f1da6064ba1c2b09`. The [solution log](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/remount-solution/solution.log) SHA-256 is `f94a2fed77f84c7d7114ba660e8a827ff5265caf639b6ef84ca7013068c45a78`; the [host and mount receipt](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/remount-solution/solution-host.txt) SHA-256 is `d796bed9db36bb87b4312ac5b76324018bb266c7acb5f1cf44e8db706a81ebd0`; the [pre-test assembly list](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/remount-solution/assembly-hashes.txt) SHA-256 is `c0eee34b80442004ee01c4ddcb391c1448d62e4f6bd4ec7014726c42a212ca8e`. After exit the exact ext4 scratch was absent and both bound worktree paths again reported 9p. After a separate development-only lower-store probe, an explicit default-off solution rebuild passed with **0 warnings and 0 errors**; its [log](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/default-restored-build.log) SHA-256 is `bae9c1e759c692a60a74da8d5ba1bf3409d7836f5d5887bdcd44b0cb94011c15`, the ordinary Core DLL returned to the hash above, and all seven test DLL hashes matched the pre-test list. The three native ecryptfs fixture cases were skips here and passed separately on the mounted Ubuntu VM as recorded in the [binding receipt](POST_1_1_ECRYPTFS_BINDING_2026-12-15.md). This is development-source verification, not installed Linux Mint or selected-candidate evidence.

## Hardened ecryptfs-binding source, default-off solution

Source commit `03efd8a696cb5e9bdf87d908d98860a891b0c619` was built in the requested worktree with `FileCatEcryptfsStateQualification` unset. Later commits before this test changed only evidence and the separate Linux TUI package guard; no compiled source changed. The default-off `dotnet build FileCat.slnx -m:1 --no-restore -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false` exited **0**, with zero warnings and zero errors. Its Core DLL SHA-256 was `d22472fd483f783194e9be65f93fe2eafab44aecd67635f51de05600ef8a974d`; the [build log](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/solution-build-final.log) SHA-256 is `e1f720081e2df2b3443f3982d43dc7273cc51a58b7c67ed5c9f136f954ab5e40`.

The existing Ubuntu 24.04.4 WSL2 x86_64 VM, kernel `6.18.58.1-microsoft-standard-WSL2`, ran the single `dotnet test FileCat.slnx -m:1 --no-build --no-restore -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false --logger trx` invocation from `20:23:51Z` to `21:40:00Z`, exit **0**. Every test process, including App, ran as ordinary `marek` UID 1000 at nice 10 and idle I/O priority. The worktree was mounted through 9p. A private mount namespace bound a verified copy of Rendering's built output and Core's native fixture directory to ext4 under `/tmp/filecat-solution-ext4.lD72d8hw`; an ext4 analysis fixture was also provided. The copied Rendering, App and Core DLLs matched the worktree outputs before testing. The initial focused Core and Rendering preflight passed. No Docker container was used.

| Project | Passed | Skipped | Failed | Test DLL SHA-256 | TRX SHA-256 |
| --- | ---: | ---: | ---: | --- | --- |
| App | 4,031 | 493 | 0 | `418d4f1c15be29495774575c301062abc5722fd1622fb1eeb31b91cae306e9e6` | `9c9e7c49c2af43c0b3cdf7d7de3f6720f301e748d70e8858662c92752cdfaf89` |
| Application | 45 | 2 | 0 | `527ec48c738a1c5d84e149404bc7dc90d4385f00583b83402143aa96f200a3df` | `b81b5b869e1a90565a028608e73582f28273a031766c5c77fc1192af1e9855e6` |
| Core | 13,512 | 654 | 0 | `0c13a9f2f44db796abb30abb35fc3d975bd6dc750aa4a41b8947f852b7b68f6b` | `4b4eb71248a01e7d52edaf85ed3460e576c29849deb6f1b2c3c6ad828a0ac40b` |
| Platform.Windows | 438 | 2,479 | 0 | `0109ded8f43f9bc0be54fb05ed533d16fde03740b37b2fea2aeec9fa1101fbdf` | `f587bf9f33af5e78de9b915b7d42b67926d3f1062d7b6c89c7a0dc6252113bbe` |
| Remote | 2,496 | 342 | 0 | `c1098dc885fe646cfa09837911781c166ff56a773fbbb96cb87d22470970cbfd` | `0f0e1321e8d5ccb4bca94aa7150aadc6764ffa53e209eb969ae452e0ff410ea3` |
| Rendering | 1,143 | 14 | 0 | `665754148f77753de1db08b35d6065c04e16790f77817c19078424718e7ad398` | `56f4e94c20d8645ee2fd330915c209ff6a4213194cf61b82f8d86bb6165687fa` |
| Terminal | 1,043 | 37 | 0 | `a8b896ec4e135884e6475a7b987374d16f9f620be58c2a1b7314d6d13ce6aa28` | `886cae43af01c1a3b6d6c3f9dc558ed50a58fd6740612c944d8402b8d4421e8d` |
| **Total** | **22,708** | **4,021** | **0** | | |

The total is **26,729 cases**. The seven TRXs and [parsed summary](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/final-solution/solution-summary.json), SHA-256 `6824daf03c759be10ad104a7f0b81086bc892109be4c2ea6024ca164e5b97780`, are retained in the ignored worktree receipt directory. The [solution log](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/final-solution/solution.log) SHA-256 is `c1773936c51139470c2b6eb6e79e09705724cbd450e9fe99293b8cf11443e66e`; the [host and mount receipt](../../.tmp/post-1-1-tests/ecryptfs-binding-ubuntu/final-solution/solution-host.txt) SHA-256 is `d72dac1a109914d35fcb3b96bcc2e99c6b6b8ff879af2aab9ca08a6129cfe8f9`. After exit the exact scratch tree was absent and both bound worktree paths again reported 9p. The two mounted ecryptfs cases had already passed separately on the native Ubuntu VM with the development switch; they are fixture skips in this ordinary solution run. This result does not qualify an installed Linux Mint package, a signed candidate or any new release capability.

## Later current-source solution after the workspace recovery fix

Source commit `4dc5e0c37f6f7c1495d15796c04d9de90a84a2e6` was built and tested from the requested worktree in the existing Ubuntu 24.04.4 WSL2 x86_64 VM, kernel `6.18.58.1-microsoft-standard-WSL2`, .NET SDK `10.0.101`. The ordinary test account was `marek` UID 1000, including for App. `/mnt/e` was 9p; only a verified copy of Rendering's built output and Core's native fixture directory were bound to private ext4 under `/tmp` inside a temporary mount namespace. The source and primary build outputs stayed in the worktree. The build, with the D/H/G staged flags at their default-off values, exited **0** with 47 CA1416 platform analyzer warnings confined to the terminal prototype and PTY test helpers, and zero errors. It ran `18:15:11Z`–`18:17:33Z`; the [build log](../../.tmp/post-1-1-tests/current-solution-20261215/current-recheck/build.log) SHA-256 is `321df28c0b88d24a2bbfafc2ed18dfc30b3e8c007df685866351aec8ebfd0bb1`.

The single `dotnet test FileCat.slnx -m:1 --no-build --no-restore -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false` invocation ran `18:18:17Z`–`19:32:50Z` at low CPU and I/O priority and exited **0**. Its ordinary App route included the [13-case workspace and state-save regression](POST_1_1_ECRYPTFS_DEV_2026-12-15.md#failed-workspace-publication-revision-guard).

| Project | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| App | 4,031 | 493 | 0 |
| Application | 45 | 2 | 0 |
| Core | 13,512 | 652 | 0 |
| Platform.Windows | 438 | 2,479 | 0 |
| Remote | 2,496 | 342 | 0 |
| Rendering | 1,143 | 14 | 0 |
| Terminal | 1,043 | 37 | 0 |
| **Total** | **22,708** | **4,019** | **0** |

The 26,727 cases, seven TRX hashes and seven test-assembly hashes are in the [parsed summary](../../.tmp/post-1-1-tests/current-solution-20261215/current-recheck/solution-summary.json), SHA-256 `d52e906d97501f86627a56f9d460cecf1d35f3c0d0f407507f6136a77b8df6f2`. The [solution log](../../.tmp/post-1-1-tests/current-solution-20261215/current-recheck/solution.log) SHA-256 is `d13ccffbc777c7f1a8ee744ab77b23bc2d4441c9c4c619488bb20efb01a485b4`; the [host and mount receipt](../../.tmp/post-1-1-tests/current-solution-20261215/current-recheck/solution-host.txt) SHA-256 is `884fadf13fb5411ce473d1abfb381ac3f95988ce1a3d1c1706a9c1e74a15b3e0`. The 735 MB temporary ext4 tree was absent after exit, and both bound worktree paths again reported 9p. This is development-source verification; the candidate, signed packages and route-specific external gates remain open.

## Source, host, and route

Branch `codex/post-1-1-implementation`, source commit `4aab406e832c25bc48229bd23cf18ef4b436c5b5`, based on reviewed `d3ff2373bab7ae3376ccb6b35945144522fc46a0`. The test checkout was `E:\FileCat\.tmp\worktrees\post-1-1-implementation`, mounted at `/mnt/e/FileCat/.tmp/worktrees/post-1-1-implementation` in the existing Ubuntu 24.04.4 WSL2 x86_64 VM. Kernel `6.18.58.1-microsoft-standard-WSL2`, .NET SDK `10.0.101`; `/mnt/e` was 9p and `/tmp` was ext4 on `/dev/sdd`. Every test process, including the App project, ran as ordinary UID 1000 (`marek`). The original checkout was read only. This is development source evidence, not an installed or signed candidate.

The original command was `dotnet test FileCat.slnx -m:1 --no-restore -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false --logger trx --results-directory .tmp/post-1-1-tests/current-solution-20261215/results --verbosity quiet`, at nice 10 and idle I/O priority. It ran from `2026-12-15T01:22:11Z` to `02:27:35Z` and exited **1**. The worktree's test output and native fixture directories were on 9p. Source-relative receipt paths below start at `.tmp/post-1-1-tests/current-solution-20261215/` and are intentionally ignored by Git.

| Project | Original passed | Skipped | Failed | Original TRX SHA-256 |
| --- | ---: | ---: | ---: | --- |
| App | 4,027 | 493 | 0 | `2c031917e77ce90f4f6f4429d9e62e44c52d8827d105e0afc6a3571890c7e052` |
| Application | 45 | 2 | 0 | `efd8eaecd4fd9a6cd210cd1d7114147f489f240809e68834cacfcac37b9539e3` |
| Core | 13,493 | 651 | 19 | `1bdf5b92a5c20f4e2fb39a97f6d1fc5fbbbf8e6ef5448122858aed32b849fc5` |
| Platform.Windows | 438 | 2,477 | 0 | `c0e52bf1c7159602b92c24c961bb6c25218e477c7b0cfc908902b74c9897a5c3` |
| Remote | 2,496 | 336 | 0 | `5eddc4224143a7f4dcf4350279b187b2f45bc666ff63c54bada0e58c135e23da` |
| Rendering | 1,061 | 14 | 82 | `faeddc272a27fd32d512f9823266dc55a5f0180a87289387d9253e5384779f6d` |
| Terminal | 1,043 | 37 | 0 | `d73b0bb61ca693f93cc094bc3d98948e722c6903dafdfb45dbc17915888d9e38` |

The seven TRXs are in `results/`, ordered by project as shown. The original `solution.log` SHA-256 is `2635c5246cd1a10fe1bfe88c1078ad7cf6d149ad91faf8c2219fa5c7164ea418`; `host.txt` is `f610e00b3b2e78bc4d6f69f234c2e9088d459d490b758d2e9024694e20abc918`. The 19 Core failures used native analysis fixture paths on 9p, including unavailable private publication and native identity behavior. Seventy Rendering failures reported that a protected directory could not be verified and four reported unavailable private publication; the remaining failures were downstream state or timing assertions. These failures are retained in the original TRXs.

## Affected whole-project reruns on ext4

Both projects were rerun with the **same built test assemblies** as ordinary UID 1000. Root was used only to set up a private mount namespace; the helper unmounted and removed its temporary copy or fixture after each run. The first Rendering rerun with only its `.tmp` fixture on ext4 did not resolve the failures: production verification also checks `AppContext.BaseDirectory`, still on 9p. The final Rendering rerun copied the already-built output to ext4, verified its test and product DLL bytes, and mounted that output privately at the test output path. A separate ext4 analysis fixture root was used. No product source changed between the original command and these reruns.

| Project | Ext4 route | Whole-project result | TRX SHA-256 |
| --- | --- | --- | --- |
| Core | Private bind of the test output `.tmp` to `/tmp` ext4; test DLL `f58fa5f0d4dd4254f53bc720e2912c924c747e7598d97784524304d0d7e44055` | **13,512 passed, 651 skipped, 0 failed**; 14,163 total, exit 0 | `e5f06fc1d97843aafe3099dcbac07e23c60f21242745a04d8f1183a742465374` |
| Rendering | Verified ext4 output and analysis fixture; test DLL `0a60d5f974a42981800c5abc6a74ce8c2a9fb6a61d0227156a81e148f1bffba8`; App DLL `bb9d4e024452b8a35bbc2af26af35d6495be43df8a5c7721909374340963b995`; Core DLL `62f40fc4494b91dc5f1a5efb42965ca301e91a2a07aaabbe4828684f2eda7c33` | **1,143 passed, 14 skipped, 0 failed**; 1,157 total, exit 0 | `1700df069a4e8cc01e8aa19dc27f7c0a7e7adffaab8fe1df4dfbe99bf2a228d4` |

Core ran `2026-12-15T02:29:26Z`–`02:55:07Z`, with `ext4-rerun/results/FileCat.Core.Tests-whole.trx` and `ext4-rerun/FileCat.Core.Tests-whole-host.txt`. Rendering ran `03:04:44Z`–`03:12:51Z`, with `ext4-rendering/results/FileCat.Rendering.Tests-whole.trx` and `ext4-rendering/FileCat.Rendering.Tests-whole-host.txt`. Its exact filter argument was `FileCat.Rendering.Tests`, matching all 1,157 cases in that project. The scripts and logs remain under this ignored receipt directory. After each run the task-owned ext4 scratch was absent and the bind target again reported 9p. A later guest inspection found two 1.3 MB `indexed-window-*` fixture directories left by Rendering under `/home/marek/FileCatValidation`. Their real paths and UID-1000 ownership were checked, no matching test process was running, and those two exact directories were removed. The validation root was empty afterward. The existing VM and unrelated sessions were left intact.

Using the original five passing projects and the two whole-project ext4 reruns gives **22,704 passed, 4,010 skipped, 0 failed across 26,714 cases**. At that earlier checkpoint this was a per-project closeout, **not** an exit-0 whole-solution invocation. The 9p failures do not qualify installed Linux packages or any protected release capability. Native installed routes, owner-selected candidate version/ref, and the permissions ledger's external gates remain open.

## Later single-command solution closeout

At source commit `3820ee2294bf575c8854c67ee0ddc243a5cbd5df`, the same requested worktree built the default-flag solution as ordinary `marek` UID 1000 in the Ubuntu 24.04.4 WSL2 x64 VM, .NET SDK 10.0.101. `dotnet build FileCat.slnx -m:1 --no-restore -p:FileCatDestinationPanelReview=false -p:FileCatLinkedArchiveReview=false` exited **0** with zero warnings and errors at `04:15:03Z`–`04:16:24Z`. [Build host](../../.tmp/post-1-1-tests/current-solution-20261215/current-closeout/build-host.txt) SHA-256 `f2b49c24dd1688897854d5ba67611b34ed78904d5e353f1ba84314648f439084` · [build log](../../.tmp/post-1-1-tests/current-solution-20261215/current-closeout/build.log) `77ca81f0e5a1f857250e50261fda2ffc15c16226b09d4cf5c00314922c75b816`.

For the solution test, root only created a **private mount namespace** and bound a verified copy of the Rendering test output and Core's `.tmp` fixture directory to ext4 under `/tmp/filecat-solution-ext4.9skZJ6Gz`; a separate ext4 analysis fixture was also provided. The copied Rendering test, App and Core DLLs matched the worktree outputs byte for byte before testing. The initial focused check passed one formerly failing Core case and one formerly failing Rendering case, exit 0. Then `dotnet test FileCat.slnx -m:1 --no-build --no-restore` with the same two default-off properties and TRX logger ran **all seven projects in one command** as ordinary UID 1000, at `04:18:03Z`–`05:24:08Z`, and exited **0**. App tests were unelevated. The source checkout was the requested 9p worktree; only the two native fixture/output paths named above were bound to temporary ext4.

| Project | Passed | Skipped | Failed | Test DLL SHA-256 | TRX SHA-256 |
| --- | ---: | ---: | ---: | --- | --- |
| App | 4,027 | 493 | 0 | `3cac2fdef502d47c3fcb433584741db184b4c0990afd0f0fae4feaf879f7f975` | `28e352a2706fe0c3035e5c457d3a25c6a87cf12ec56dd778f751a90623338199` |
| Application | 45 | 2 | 0 | `a9531840403a4e125eccc5c67eea8c83c1f597bf8fa7fcf5b9ce51d1299e2753` | `0c78ff9ee2b5803a988e9fb136e91c983794f62d7d19a6503f4460897fb93c63` |
| Core | 13,512 | 651 | 0 | `f58fa5f0d4dd4254f53bc720e2912c924c747e7598d97784524304d0d7e44055` | `5db3fc51d90f8d6666de494c025523cfe8c60bdc28bef23ef567aaab2e96c72a` |
| Platform.Windows | 438 | 2,477 | 0 | `fcdfd6ad061549f6a381fd75ef12eca11b73574b020779d146511752293a59e3` | `f34f88ce2985743193d342048a984b6e32490dff2493300a5d2b17198cfa2361` |
| Remote | 2,496 | 342 | 0 | `36c1488ac9b70499c265a278a44d5e556e7eddb867c170466ee47b23e5ccc154` | `35f24629576f8737b5b1a998393dc6aab3e975e3ec27db534a4ec04c66d012ad` |
| Rendering | 1,143 | 14 | 0 | `0a60d5f974a42981800c5abc6a74ce8c2a9fb6a61d0227156a81e148f1bffba8` | `5de2a9b50ff177a25643fbcd235ec15934a2d7ec7e5f20393fbc97ff4cb7b371` |
| Terminal | 1,043 | 37 | 0 | `3900b905ae0893117137c07842cabac88b4f07eca6b8e9c7e5fd5d6e51430b5e` | `63d4bd2fa73ddf8dd83d08e8d6d7a2eaa46047dcb142ba221a4e4adb400075a9` |
| **Total** | **22,704** | **4,016** | **0** | | |

The total is **26,720 cases**. The seven individual TRXs, [parsed summary](../../.tmp/post-1-1-tests/current-solution-20261215/current-closeout/solution-summary.json) SHA-256 `8e9aa059bc56b3ed81bcd27a1cfa62e51312ec7d44113feac13fca1dd4c7c570`, [solution log](../../.tmp/post-1-1-tests/current-solution-20261215/current-closeout/solution.log) `e24e717082e3ff2091ad787b1dfc2ab8c9b98c5bc40b2a637b02ebb31db806d4`, [host and mount receipt](../../.tmp/post-1-1-tests/current-solution-20261215/current-closeout/solution-host.txt) `8c373fcc96d3b6a299e1b063240b0c6ca96bc1527bb04bc51de6192ab778c9b9`, and [assembly hashes](../../.tmp/post-1-1-tests/current-solution-20261215/current-closeout/assembly-hashes.txt) `54941220c75723d0f940083d3f6bd1d3504ff6a1d3d1ad12c019408434d05a0c` are retained in the ignored worktree receipt directory. After command exit, the `/tmp/filecat-solution-ext4.9skZJ6Gz` tree was absent and both bound worktree paths again reported 9p. The pre-existing WSL VM and unrelated sessions were left intact. This is a single exit-0 development-source solution result; installed packages, signed candidates and external release gates retain their own requirements.
