# CAB rewrite and worker qualification lane

The expanded `WP-W6` Core selection passed **22/22** on `win-x64`,
`linux-x64`, and `osx-arm64`. Each platform extracted the exact Git archive
of commit `a5cde0f2bd00c871a91f2a709ba71d403259ccf0` (tree
`6c75e90176742b0fef048f23aaccbca5c77fd93a`). Its SHA-256 was
`cb6c4851ec0dc70ac51a65949a94bc3c4d0aeaae25a5707bd67a227a9030616b`.
The packet's case inventory SHA-256 was
`81a6490887ae28b289ecf47146301d574f6417edb0a0baa729571b85ca6ee8bf`.
`check-test-run.py` accepted every retained TRX, assembly, inventory, and
source packet.

| RID | Receipt | Receipt SHA-256 | TRX SHA-256 |
|---|---|---|---|
| `win-x64` | [receipt](runs/WP-W6-win-x64-a5cde0-20261129/receipt.json) | `2b1bb8a604e55defa639d68c6eabab7f4226021b57d1edc84e83bf1d7b5df7b4` | `03f18c4586187a397977a0d4895aeee6c0484bde36627a868a3eb296cd150343` |
| `linux-x64` | [receipt](runs/WP-W6-linux-x64-a5cde0-20261129/receipt.json) | `a0c3dcd3795901b7b54aa0b389ffc1dcb6f21132f8c2dac2240c6d7c62756e06` | `495abddd8bc3b7735ed9ca24d74c3c1a4e8363387bc000ae10b38e238c34c3da` |
| `osx-arm64` | [receipt](runs/WP-W6-osx-arm64-a5cde0-20261129/receipt.json) | `a31aa0fe4b6ba6db572eff0dd46dfde0cb608375091de56d36983b4b9e13946b` | `5b47a808fce8e3e2e542d9a97a702896936efcf5f7e2cea2701c9b2132bb29a2` |

The selection includes the [earlier rewrite cases](CABW6_REWRITE_THREE_PLATFORMS_20261129.md)
and adds a source that changes as raw records are copied, cancellation after
stored blocks with the stage retained for its caller, real transform and
fresh verification children for stored, MSZIP, and LZX creation, and real
assessment, transform, and verification children for a mixed-cabinet update.
The wire test accepts CAB format 10 and rejects format 11.

WP-W6 remains Planned. The retained-memory measurement for a shared LZX
encoder and the LZX cancellation case of `TESTS.md` §2.25 are still open;
its prerequisites WP-W5 and WP-L4 are also open. This receipt establishes
only the registered selection at the tested commit.
