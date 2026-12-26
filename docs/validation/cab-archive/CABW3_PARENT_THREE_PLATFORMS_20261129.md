# CAB parent assessment and proof lane

The `WP-W3` Core selection passed **41/41** on `win-x64`, `linux-x64` and
`osx-arm64`. All three runs used the exact Git archive of commit
`29376fd3c4849a8138cdcfcb0d712ab8f37ba80f` (tree
`92defce276762e658896f6364f94a40a3b3e67dc`). The source packet SHA-256
was `9bbf280fa1acdec177b8b2b87d66bc171eb6f0aeda993fcc9571daba84c6686e`;
the case inventory SHA-256 was
`311af1fcd45d64be3d6d2bb3826f89b4b51af90e2ccc7829a94b515b57345b5f`.
`check-test-run.py` accepted each original TRX against that packet and inventory.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W3-win-x64-29376-20261129/receipt.json) | `8629356756edd93e22047eca8b5da71cc6312463fd65cb28abe4ae0bd5fe74be` | `354caabc9044b0fff5b26984da301204bfc4683a4bda7d56843a8ce293ec536b` |
| `linux-x64` | [receipt](runs/WP-W3-linux-x64-29376-20261129/receipt.json) | `cb4d600bc6b24fb018a870d5cba3ad660077e6718bff0ccb8272debc7b984980` | `2452ba37280ca102ee6d78ba00c711bfbbd1d9ecf0aae0cef64dbc1cf462776a` |
| `osx-arm64` | [receipt](runs/WP-W3-osx-arm64-29376-20261129/receipt.json) | `26375aa7418fbb5340d1d0c56ecc37524c1ba6351d24d73bf556830811b7647a` | `0c6e4a8b2ed8c32f127ce7b3b2077d7d2dd35a0c59517feade9c4c6ec96e4632` |

The seven added cases send valid generic record digests with invalid CAB
revisions, members, features and witness values; verify that plausible swaps
and false checksum counts fail the parent's physical source scan; exercise
real verification workers for CAB-V-01 and CAB-V-02; and give a scripted fresh
verifier matching witnesses over changed raw bytes. The direct comparison
cases change folder reserve, checksum, block reserve and stored payload bytes
independently. Proof-map cases cover null lists, missing, duplicate, overlapping
and out-of-range indices, including a zero-block folder. A cabinet with zero
folders verifies with two empty lists and an explicit proof.

WP-W3 remains Planned while the remaining `TESTS.md` §2.17 and §5.7 cases are
completed. CAB Quantum admission still awaits the `CABQ-source` requirement.
