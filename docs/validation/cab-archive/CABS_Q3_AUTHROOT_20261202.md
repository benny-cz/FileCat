# CABS Q-3: a root update during FileCat's Windows check, observed and fixed (2 December 2026)

Evidence for review question Q-3 of the first signature review of source 074
([record](CABS_REVIEW_074_20261201.md)): *"Can the check change the AuthRoot store? ... Was a check of such a cabinet
observed offline, with no fetch and no store write?"* WP-S1's stop condition (`TESTS.md` §2.14) is a check that needs
a certificate store change, network access or elevation.

## Answer

Yes, it could. `WTD_CACHE_ONLY_URL_RETRIEVAL` does not stop Windows' chain engine from adding to the computer's AuthRoot
store a root that Windows' trusted root list names but the computer lacks. FileCat's check of a cabinet signed under
such a root made Windows add the root, with and without a network, without fetching anything. This was a defect, and
it is fixed by the helper's **root guard** (commit `c1f0cad21`, `EMBEDDED_AND_SIGNATURES.md` §3.3). With the guard, the same
check leaves the store unchanged and reports CAB-S-07. Once the root is installed, the check accepts the signature as
before.

## Method

- **Machine.** A disposable Windows Sandbox on the Windows test machine, started afresh for each run (fresh certificate
  stores; the sandbox reported Windows 10.0.26100). Runs 1, 3 and 4 had the sandbox's default network; run 2 had no
  network adapter.
- **What ran.** The production Info-view path. A probe test called `CabInspector.Inspect` with the real
  `CabinetTrustVerifier`, which started `FileCat.ShellHost.exe --verify-trust` at low integrity. The probe ran as a
  disposable standard user (medium integrity, `S-1-16-8192` recorded per stage). The cabinets were on an NTFS virtual
  disk. Controls called `WinVerifyTrust` with the helper's exact `WINTRUST_DATA` (CAB subject, file by path and handle,
  no UI, `WTD_REVOKE_NONE`, verify then close) and chosen provider flags, or `CertGetCertificateChain` with chosen
  flags, as the same standard user.
- **Subject.** A Windows Update `sls.cab`, SHA-256
  `4156412f0ed20b33707572e12603468fd1844c89f66aaa9509f55b2dce540c72`. Its chain is "Microsoft Update" →
  "Microsoft Update Signing CA 2.1" → Microsoft Root Certificate Authority 2011 (thumbprint
  `8F43288AD272F3103B6FB1428485EA3014C0BCFE`), and its signature carries no root certificate. That root is in Windows'
  trusted root list. Each run first removed it from the machine's Root and AuthRoot stores (`certutil -delstore`).
- **Baseline.** A Features-on-Demand metadata cabinet, SHA-256
  `651336c19d2d3c7d6e0708bed33f0ae178c3afbae48d4a0d503929c1abc9242b`, whose roots stayed installed.
- **Recorded per stage:**
  - snapshots of the machine's Root, AuthRoot, CA and Disallowed stores, logical and in the registry, and of the
    AuthRoot auto-update values;
  - the DNS client cache, which is not used as evidence: in the sandbox it showed no entry, not even the connectivity
    test's own lookup;
  - the CAPI2 operational log, whose events name their process.

## Observations before the fix

| Run | What was checked | Result |
|---|---|---|
| 1 (network) | FileCat's check of `sls.cab`, 9 s after the removal | Status "Windows accepted the embedded signature" (CAB-S-01); Root 2011 back in the AuthRoot store afterwards |
| 2 (no adapter) | The same, after the root stayed absent through 30 s of idle time | The same: accepted, and the root back in the AuthRoot store |
| 3 (network) | `CertGetCertificateChain` of the signer with `CERT_CHAIN_DISABLE_AUTH_ROOT_AUTO_UPDATE \| CERT_CHAIN_CACHE_ONLY_URL_RETRIEVAL` (0x104) | Error status 0x00010001 (partial chain, signer no longer time-valid); the store unchanged |
| 3 | The same chain with cache-only retrieval alone (0x4) | Error status 0x00000001; the root added |
| 3 | `WinVerifyTrust` with `WTD_HASH_ONLY_FLAG` (0x1210) | 0; the root added |
| 3 | `WinVerifyTrust` with the helper's flags (0x1010) on a copy with one data byte changed (SHA-256 `42a5f4b311a60006f96e9e861e8a45fde07d53ec536bd2bea8a35ccb836b477d`) | 0x80096010 (bad digest); the root added |
| 3 | `WinVerifyTrust` with the helper's flags (0x1010) | 0; the root added |

The CAPI2 log attributes the addition to the check. In run 1, these events came in order within 29 ms:

1. the helper's chain of the time-stamp signer (flags 0x4);
2. 26 ms later, a verification of Windows' trusted root list by the Cryptographic Services process (chain flags 0x100);
3. 3 ms later, the helper's chain of the signer, complete at Root 2011, with flags 0x80000005:
   `CERT_CHAIN_CACHE_ONLY_URL_RETRIEVAL`, revocation cache-only, and no `CERT_CHAIN_DISABLE_AUTH_ROOT_AUTO_UPDATE`.

No other process built a chain to that root in the window. Run 2 shows the same sequence with no network adapter. The
CAPI2 log records network retrievals: two OCSP fetches by another process appear in run 4's idle period. It has none
in any check stage of runs 1, 2 or 4. The root's certificate was available to Windows locally. So the check needed no
network, but it wrote the machine's certificate store, which is the stop condition.

## Fix

Before each `WinVerifyTrust` call (the cabinet's, and each catalog's that lists it), the helper builds the chains that
call would build: the primary signer's and each time-stamp signer's, from an RFC 3161 token or a PKCS #9
countersignature. It builds them with flags 0x104, which run 3 shows add nothing. When one chain is partial or ends at
a root that is not installed, Windows is not asked, and the result is the code Windows gives for it offline:
`CERT_E_CHAINING`, `CERT_E_UNTRUSTEDROOT`, or `TRUST_E_EXPLICIT_DISTRUST` for an explicitly distrusted certificate. For
the embedded signature, a signer signature that does not verify, or a digest that does not match by the cabinet's subject
interface package (`CryptSIPVerifyIndirectData`, which builds no chain), still gives `TRUST_E_BAD_DIGEST` first, as
Windows ranks it. Tests: the four root guard rows of `CabinetTrustTests` (`TESTS.md` §2.14), and the unchanged
structural cases through the helper. These are 0x800B0109 for the test signature, and 0x80096010 for a changed payload
and for a wrong link hash.

## Verification after the fix

Run 4 (network): the same removal and the same stages, with the helper built with the guard. The helper sources were
identical in content to commit `c1f0cad21` (line endings aside); `FileCat.ShellHost.dll` SHA-256
`4fd1e70710a2c66df2023788c357516ef4281540992d6f911baf51946a244981`.

| Stage | Result |
|---|---|
| FileCat's check of `sls.cab`, root absent | CAB-S-07, "FileCat's Windows verification helper could not build the certificate chain with the information available offline."; "Signed hash matches the file: yes"; Root 2011 still absent afterwards |
| The same check of the baseline cabinet | CAB-S-01, accepted |
| The helper's chain builds | Only with flags 0x104 for `sls.cab` (error status 0x10001, partial chain); no verification of the trusted root list followed |
| Control: `WinVerifyTrust` with the helper's flags but no guard | 0, and the root added: the case was live during FileCat's check |
| FileCat's check of `sls.cab` again, root now installed | CAB-S-01, accepted: the guard changes no result when the roots are installed |

Run 5 (network) repeated run 4 with the helper of commit `7f324de80` (sources identical in content;
`FileCat.ShellHost.dll` SHA-256 `f35b0052b43d233e42236a2c5a2942027c7cb219d455eedf4d8a1ff2e83474f6`). That commit followed
the follow-up review of the signature stage:
- the guard's chains request the usage Windows requests;
- a failure to open the signed message that is not a format refusal ends the check unfinished;
- `CERT_CHAIN_PARA` has its correct nested layout. The flattened structure of `c1f0cad21` was harmless only because
  every usage field was zero.

The results were the same as run 4's: CAB-S-07 with Root CA 2011 still absent, re-added by the control, then CAB-S-01.
The helper's guard chains carried flags 0x104; the one of `sls.cab` was partial (error status 0x00010001).

In runs 1 and 4, the machine also gained DigiCert CS RSA4096 Root G5 before the helper started. The Windows service
that verified the signatures of the xUnit test runner's DLLs added it, about a second before the helper's first event.
That is not part of FileCat's check.

On the Windows test machine, at medium integrity:
- `CabinetTrustTests` and `CabinetTrustVerifierTests`: 40 run, 38 passed, 2 skipped (the remote-folder and
  system-cabinet cases, gated by their variables), 0 failed;
- `CabinetTrustTests` with `FILECAT_CAB_SYSTEM_SIGNED=1`: 23 passed, 0 failed. Windows' own cabinets keep their embedded,
  catalog and unsigned states.

## Raw evidence

`cabs-q3-authroot-evidence-20261202-r5.tar.gz`, SHA-256
`bf3f0f0b9c56165a4442d34c4badd3a77df7f25e012eba09a57e261f5f4653d1`, is kept with the Windows test machine's working files
(it supersedes the archive of runs 1 to 4, SHA-256 `d7965acf1b8ff6041b39d42fbc192e3698807665a0433d52b3df90e80501bbf8`). It holds:
- the sandbox configurations and scripts, the control programs and the probe's source;
- the three cabinets;
- for each run: the logs, every store snapshot, the DNS cache and the CAPI2 exports (XML and `.evtx`).
