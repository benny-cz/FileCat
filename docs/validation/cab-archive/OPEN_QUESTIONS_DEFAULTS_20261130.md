# CAB plan default decisions, 30 November 2026

The owner answered the question covering OQ-2, OQ-3, OQ-4, OQ-5, OQ-8 and
OQ-9: **“Record all plan defaults (Recommended)”**. This records the defaults
of [plan §10.2](../../design/FILECAT_CAB_ARCHIVE_IMPLEMENTATION_PLAN.md) without
changing the CAB implementation plan.

| Question | Selected disposition |
|---|---|
| OQ-2 | FileCat shows a cabinet's read-only, hidden and system attributes but does not apply them to extracted files. |
| OQ-3 | A changed LZX CAB folder is re-encoded at level 3 (Smaller). |
| OQ-4 | Stage 1 and any extra qualified by its candidate cut are assigned to 1.1.0; stage 3 is assigned to 1.2.0. |
| OQ-5 | After a successful separate Save copy from a CAB edit session, append CAB-RV-09: “The cabinet itself was not changed.” There is no extra confirmation before saving the copy. |
| OQ-8 | Unmarked cabinet names use the fixed Western European reading; there is no name-encoding picker. |
| OQ-9 | An edit commit keeps the prior CAB member's read-only, hidden and system bits and sets its archive bit. |

These choices do not approve a production CAB writing route or satisfy the
Quantum source requirement. Those gates retain their own evidence and decisions.
