# Windows SDK SignTool CAB digest lane

The opt-in `CAB-SIGNTOOL` lane passed on `win-x64` from clean commit
`24cd8ce5d49f964e8e7e1cbe7a6f5590dd052861` (tree
`6d630771ae0d5a73295cc777ce7103c3426164b2`). The machine used
`signtool.exe` from Windows SDK `10.0.26100.0/x64`, SHA-256
`0d0189af3356554a462c2a60d0d59f6006b68d743f5c0cc93c530b083706f075`.
The test used SignTool's documented `/dg` and `/di` flow with a public
temporary `.cer` and a private RSA key kept in the test process. It decoded
the tool's base64 `.dig` file before signing its 32-byte SHA-256 digest.
No timestamp service or certificate-store change was configured.
([Microsoft SignTool options](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool))

| Case | Result |
|---|---|
| Unreserved CAB | SignTool inserted the 20-byte header reserve and 24-byte layout shift. FileCat extracted both original files, admitted the signature in its strict catalog and matched its own signed digest. |
| Changed CAB | The CAB transform plan reported signature removal. The rewrite produced an unsigned renamed cabinet; SignTool signed it again, and FileCat admitted and read the result. The native job's separate consent test covers the user-decision boundary. |
| Changed data bit | `signtool verify /pa /v` returned `0x80096010` (`TRUST_E_BAD_DIGEST`); FileCat's CAB-S-21 digest field reported that the signed hash differed from the covered bytes. |

The [source-bound receipt](runs/CAB-SIGNTOOL-win-x64-24c-20261130/receipt.json)
has SHA-256 `1088f4febfbb9f47a3367657435391b1e19a5e4d328b12feb4aeb8333d21a727`.
`check-test-run.py` accepted the original
[TRX](runs/CAB-SIGNTOOL-win-x64-24c-20261130/FileCat.Core.Tests.trx),
test assembly, case inventory, required `FILECAT_CAB_SIGNTOOL` path and clean
checkout: **3 passed, 0 skipped, 0 failed**. The invocation and summary are
beside the receipt. The original run folder is
`{repo}\.tmp\cab-signtool-win-24c`. All generated CABs, certificate and
digest files were deleted by the tests.

This supplies the machine-local SignTool lane of `TESTS.md` §3.6. The
independent review and campaign conditions of G-SIG, and the other WP-W7
conditions, remain separate.
