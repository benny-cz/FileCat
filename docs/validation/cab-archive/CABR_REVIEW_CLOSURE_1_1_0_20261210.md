# G-READ (e) closed for FileCat 1.1.0 (10 December 2026)

Gate condition G-READ (e) asks for an independent review of the CAB reading implementation and its follow-up, with no
High or Medium finding left open. The review, its follow-up and the verification of the fixes were done on 1 and 2
December 2026; the ledger then said the condition is met for the candidate that carries those fixes. This record
checks that the FileCat 1.1.0 release branch carries them and closes the condition.

## The review records

| Step | Record | SHA-256 | Result as recorded |
|---|---|---|---|
| First review of source `074977cb9`, by a reviewer that had not seen the implementation | [CABR review](CABR_REVIEW_074_20261201.md) | `4e5c852631c78d32cf31669012c764876406d59715d8e3fba3b32f7efdac4dc7` | Findings R-01 to R-12 and questions Q1 to Q5, each with its disposition |
| Follow-up review of the fixes at `2540abbea` | [CABR follow-up](CABR_FOLLOWUP_074_20261202.md) | `5b9eb66c9f0f9efb6d38d8cbeb08b2cdae2c626e8934146509f220b14a359f92` | R-01 to R-12 and Q1 to Q4 resolved, Q5 answered by the source-913 decoder campaign; no High or Medium finding remains |
| Verification of the four stages' follow-up fixes | [Fixes verification](CAB_FIXES_VERIFICATION_074_20261202.md) | `952ba5e1618c5ab8e6147ab31dff0ee16a13704510c087961ccebcc711aa2285` | No High or Medium finding remains; the last fixes are in `c7657d3b5` |

The CAB code that changed after these reviews had independent reviews of its own: the reworked root guard
([review of `c7657d3b5`](CABS_GUARD_REVIEW_C7657D3B5_20261202.md), [verification](CABS_GUARD_VERIFICATION_4E073E5A0_20261202.md),
[focused verification](CABS_GUARD_REVERIFICATION_67A50B435_20261202.md), [follow-up of `c0c81d28d`](CABS_GUARD_FOLLOWUP_BB00FFB64_20261202.md)),
the shakedown fixes ([post-review verification](CAB_POSTREVIEW_VERIFICATION_20261203.md)) and the final writing
candidate ([final review of `3cf34ba85`](CAB_FINAL_REVIEW_3CF3_20261205.md)).

## The 1.1.0 release branch carries the reviewed code

Checked on 10 December 2026 on branch `claude/release-1-1-0` at `b608793a5`:

- `c7657d3b5`, the last fix of the verification, and `347b1632e`, the ROUTE-FINAL candidate that followed every
  review above, are ancestors of the branch (`git merge-base --is-ancestor`).
- No file under `src/` whose path names CAB, LZX or MSZIP changed between `347b1632e` and `b608793a5`
  (`git diff --stat`).
- Shared archive code did change after `347b1632e`: the archive workers, the archive provider and the app's archive
  commands, for the terminal UI and the UX work. Those changes are not CAB-specific; the 1.1.0 candidate's
  requalification of CAB reading and writing (corpus R, the complete suites and the writing cases) runs against them.

G-READ (e) is Passed for the 1.1.0 candidate. A later change to the CAB reader repeats the review of what it changes.
