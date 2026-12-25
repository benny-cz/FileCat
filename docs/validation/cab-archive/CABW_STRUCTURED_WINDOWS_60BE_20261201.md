# CAB write structured mutation on Windows x64

The five `cab-write` structured targets completed on Windows x64 at source
`60beaa535d717675e7a4e9b6a98fb9d3d296d2e7`. The source packet SHA-256 is
`729d17fde02e488f28bdf501499ff1c4a0f5b81656c68b5fad4f9f23188a42a0`.
The [frozen seed archive](runs/WP-W9-structured-mac-60be-20261130/seeds.tar.gz)
has SHA-256 `8c20425de22dd67e6e18adfd3910be22f8caa989e1962d13d402b43945fc901e`.
The [raw Windows reports](runs/WP-W9-structured-win-60be-20261201/windows-reports.tar.gz)
have SHA-256 `49109cec10fd7e458749ef709e8f4b1977f55174255eb6e42772bf9340d77b13`.
They were sealed from the five completed reports with the build log, `done.txt`
and a Windows machine record. The independent
[verification receipt](runs/WP-W9-structured-win-60be-20261201/windows-verification.json)
has SHA-256 `a4ce54a99246c32ca47270e98d8e58fd806dcdbfe17fc2bd62afb8e7adbca98c`.

The verifier matched every exact seed inventory and accepted all five terminal
reports: **4.557 process CPU-hours**, **119,853,999 calls**, zero failures and
zero skipped oracles. Target CPU seconds were 2,699.8 for `cab-lzx-roundtrip`,
2,726.5 for `cab-mszip-roundtrip`, 3,211.6 for `cab-plan-assessment`, 3,364.4
for `cab-strict-catalog` and 4,403.3 for `cab-writer`. This passes the
four-hour Windows structured component of G-WRITE (a).

The [source-4b0d input parity receipt](runs/WP-X1-structured-win-60be-20261201/source-parity-4b0d.json)
finds no changed fuzz build input between source 60be and source 4b0d. The
later harness correction in `CabReadTargets.cs` changes the signature read
target only; its effect on CAB write structured credit should be recorded in
the final mixed-candidate review. The Ubuntu family seal, final-corpus replay
and independent implementation review remain open; G-WRITE stays Planned.
