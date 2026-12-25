# Source-913 CAB Test fuzz seal

The authorized Ubuntu `linux-x64` VM completed `cab-test-long-913-1` against
candidate `9139963aafb1d02eb913b4e3a4c66b12f89d7228`. The clean run used
**9,682.326 CPU seconds** and made **987,442 calls** (757,158 accepted,
230,284 refused). It exceeded the two CPU-hour target floor with no crashes,
slow artifacts, skipped oracles or output-budget failure. Required reach was
`test-damaged` 657,454, `test-checked` 184,620 and `test-decoded-only` 1,625.

The raw 82,531,096-byte transport is retained locally under
`{repo}\.tmp\worktrees\cab-archive\.tmp\storage-evidence\ubuntu\cab-fuzz-913-cab-test-long-913-1-evidence.tar.gz`,
SHA-256 `1e480a9cc51b1f107b275745a2f5cc5a404797b0317a57db3ba5730db38b8101`.
The tracked [sidecar](runs/G-READ-cab-test-fuzz-913-20261201/transport.tar.json),
[host verification](runs/G-READ-cab-test-fuzz-913-20261201/verification.json)
and [Windows seed parity](runs/G-READ-cab-test-fuzz-913-20261201/seed-parity.json)
have SHA-256 values
`c33dcd5d645648a7dc06ed18d16dbf2e5fbd7c118a83c65adcf8ba18432a6d6d`,
`61e7f365c42d5db99c8abcd659054181cfbd44b596b1dfdb95519723ef616b96`
and `18354a4696512790658d2ac2f9bf2068116d19329560520a9c27401d5582acf1`.
The host verifier reopened the transport, checked the source packet,
instrumented image, terminal run, canary, replay, short qualification and
production methods. All **22/22** source-generated seeds matched the
independently built [Windows read seed archive](runs/G-READ-structured-win-913-20261130/seeds.tar.gz)
(SHA-256 `8cdb53dac0a9932bb78dd057fea97b54adb72fc4b8520db267681f55bedbd308`).

This is the sixth of nine clean source-913 read target floors. The read
family's 24 CPU-hour floor, three other target floors, final corpus replay,
current-candidate input-equivalence review and independent implementation
review remain open; G-READ (a) stays Planned.
