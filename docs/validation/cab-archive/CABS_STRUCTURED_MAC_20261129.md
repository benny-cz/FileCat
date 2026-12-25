# CAB signature structured mutation on macOS

> The linked packet is a role-redacted retained copy. Source transfer checks used the
> original packet; its hash and the retained hash are mapped in the
> [redaction record](EVIDENCE_ROLE_REDACTION_20261201.md).

The `cab-trust-answer` structured-mutation lane ran on the authorized `osx-arm64` test machine against source commit `458e68ddc` on 29 November 2026. The source packet had SHA-256 `040bd115be25ab82f7a2ba17573cbcf5828a7dd5bf601b8becbe38c5e51f6eed`; an independent comparison of its 10,665 tar entries against `git archive 458e68ddc` found them identical. The seed packet has SHA-256 `67218bd264160a98f9c7ab8535bef5f2539aad7e2221569c13fcd50b01217fb2`.

The retained [lane archive](runs/WP-S1-structured-mac-20261129/structured-osx-arm64.tar.gz) has SHA-256 `1386cf7e93a6ef08e39951fe79d811f98714a898f0f30789a26439e99538fdba`; the [seed archive](runs/WP-S1-structured-mac-20261129/seeds.tar.gz) is retained beside it. `verify_structured_lanes.py` accepted the pair with a four CPU-hour floor: 4.995 CPU-hours, 29,722,922,732 calls, zero failures and zero oracle skips. The raw report has `complete: true`, `failure: null`, 1,403,463,561 accepted inputs and 28,319,459,171 refused inputs. Its process CPU was 17,981.371 seconds over 18,000.001 wall seconds.

This is the macOS cross-platform structured lane of `CABS-fuzz`. The [Windows structured lane](CABS_STRUCTURED_WINDOWS_20261129.md) has since passed. The Linux candidate campaign seal and final corpus replay on macOS and Windows remain necessary before G-SIG (c) can pass. Later source changes to methods this target reaches require the repeat rule of `TESTS.md` §6.4.
