# FileCat 1.1.0 rc.1: physical GA Windows PC result, 11 December 2026

The owner ran the [GA PC checklist](FILECAT_1_1_GA_PC_CHECKLIST.md) on another physical Windows PC and reported
“everything passed.” This is an owner-observed result; the worker did not watch the installer or application UI.

The USB kit's `ga-pc-preflight-result.json` was written at 10:29:57 UTC on 11 December and later read by the
worker. An [exact copy](evidence/ga-pc-preflight-rc1-20261211.json) is retained here; its SHA-256 is
`35f593fc15a09475619b5fa22c94e5b26286eaa7fc73f5d7a439f7dc0f14a096`.
The result names `v1.1.0-rc.1` at `59f67dd1254a58707fb5eee3c04a1ddb0d5f2e19` and reports:

| Preflight field | Result |
|---|---|
| PC | Windows 11 Professional, version 26H2, build 26300.10075, AMD64 |
| Smart App Control | Policy state `1` (On); owner reports the Windows Security check passed |
| Transfer | Browser download on that PC; Setup `ZoneId=3` mark present |
| Package identity | Windows manifest SHA-256 `d0b308cecb1567e6c89119123f2727a3fc4e1db42a77be77b7250d613a92e5ed`; Setup SHA-256 `86d51f7e071542f3cc04a2f93d134d5c242c563e14d3a7f38e45d6dc7b4a1d63`; both match the candidate pins |
| Signature | Authenticode `Valid`; trusted timestamp present |
| Script verdict | `Passed: true` |

The owner's “everything passed” covers the checklist's installation and first start, signed-program exercises,
policy-history check and uninstall/cleanup. No failure or warning text was reported. These UI results rest on the
owner's report, separate from the automated preflight record.

Microsoft lists 26H2 (build 26300) in the [General Availability Channel with support for Pro through
10 October 2028](https://learn.microsoft.com/en-us/windows/release-health/supported-versions-windows-client).
The [release information](https://learn.microsoft.com/en-us/windows/release-health/windows11-release-information)
lists 26300.10075 as the 19 November 2026 GA-channel optional preview update. Newer December cumulative updates
were available at the time of this check; this record claims a released, supported version, not the latest patch.

This closes the owner GA PC check for the signed candidate. The owner still makes the separate GO decision.
