# Current-source Windows scale and budgets

Windows x64 ran the CAB scale and budget selections on source commit `1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree `a73f7269bf7589ee0211d42f5fa18e6affd3ca91`, using source packet SHA-256 `d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`. The runner enabled `FILECAT_ARCHIVE_SCALE=1` for the scale selection and used the frozen six-item CAB corpus for the budget selection. `check-test-run.py` reopened the complete TRX for each selection, checked all registered required cases and their prerequisites, and bound the test assembly and source packet.

| Selection | Passed | Skipped | Failed | Verified receipt | Raw artifact hashes |
|---|---:|---:|---:|---|---|
| Scale | 13 | 0 | 0 | [receipt](runs/WP-W10-scale-win-x64-1e2.json), SHA-256 `6c12fc7dd76468272ea193a86dc190a6d619e866ee951a79a567ee3908be1ec3` | [hashes](runs/WP-W10-scale-win-x64-1e2-raw-hashes.json), SHA-256 `c190d976c28f0962f42b0da5ba981f1e25c274dee0cd2e8185ae67bf3a42955e` |
| Budgets | 20 | 0 | 0 | [receipt](runs/WP-W10-budgets-win-x64-1e2.json), SHA-256 `f29d8432995954fa54700ef90cd78762cadda080bc9249976eb2077225a19346` | [hashes](runs/WP-W10-budgets-win-x64-1e2-raw-hashes.json), SHA-256 `cc79cd5b4d48ad86dc719a27791f91efde91eec2c639efb51bcfaf585d0c12e3` |

The role-redacted receipt and raw hashes are committed; the original logs and TRX remain in the ignored local run store. The current-source Apple Silicon selections also passed. Linux's current-source scale and budget selections are queued behind its active fuzz campaigns, so G-WRITE (c) and (d) remain Planned.
