# Expanded embedded cabinet fixture gate

The built PE and MSI fixtures of `TESTS.md` §2.12 and §2.13 passed on
`win-x64`, `osx-arm64`, and `linux-x64`. The expanded case inventory has SHA-256
`60d2aea8280c85a551a903c9e385ebe3ec759924505374b139348cfa7f9408e8`.
The [receipt](runs/G-EMB-a-three-platforms-54d.json), SHA-256
`791391900beece9dcd37921932cd97eda1fa9dce83c0c0136a57a1f5a1d3c9d2`,
binds each RID's original TRX and test assembly hashes to the tested source and
lists all registered case IDs. The six TRX files are retained in the
[run directory](runs/G-EMB-a-three-platforms-54d/).

| RID | WP-E1 Core | WP-E2 Core | WP-E2 App |
|---|---:|---:|---:|
| `win-x64` | 57 passed | 32 passed | 9 passed |
| `osx-arm64` | 57 passed | 32 passed | 9 passed |
| `linux-x64` | 57 passed | 32 passed | 9 passed |

No case failed or skipped. The Core TRX on each platform contains both Core
selections, 89 passing cases; the App TRX contains 9. The validation parser's
`read_results` and `case_results` functions reconciled the original TRX
counters and every registered case against the inventory on each RID.

The new edge cases exercise a mini and ordinary CAB stream with the same
numerical start, a fragmented 4,095-byte mini stream, an out-of-range mini
index, the shared 16 MiB chain-index budget, a PE overlay with no resources or
with a certificate offset outside the file, a zero-record CAB folder at its
end, a bad overlay size followed by valid cabinets, inconsistent MSI column
numbers, malformed UTF-8 in code pages 0 and 65001, a hard link to the MSI
host, repeated rediscovery of a rejected neighbor, parent replacement, and a
PE scan cutoff before any cabinet. Two CFB short-chain regression cases are
now registered too. The [machine-local IExpress lane](CABE_IEXPRESS_CURRENT_20261130.md)
had already passed on Windows.

Windows ran candidate commit `54dd15e9708df872f5eadae5d3056bbbbb758d5c`
(tree `f098a9598ec6cf07ff641fba778f5c4a1ac58dec`). The Mac and Ubuntu ran
the source packet of commit `15c300060834c6ab4943e093877f75f48e15df37`
(SHA-256 `803dbaeb933cd826f583ed16b185ec1ab2db1fb193d21c6a04b0a8517463e450`)
with the nine test-only overlays and expanded inventory recorded in the
receipt. `git diff` verified that all `src/` files are identical between the
base and candidate, and SHA-256 checks on both Unix machines verified each
overlay and the inventory. The Unix App assembly was built from the same
production and App test sources. Its earlier build remained valid for the
focused App rerun.

This completes G-EMB (a), the three-platform built-fixture condition. G-EMB
(b) had already passed. The embedded fuzz campaign of G-EMB (c) and independent
review of G-EMB (d) remain before the whole gate and WP-E2 can pass.
