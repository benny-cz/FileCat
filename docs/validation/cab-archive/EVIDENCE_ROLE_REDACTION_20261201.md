# CAB evidence role redaction

The [redaction manifest](runs/role-redaction-20261201/manifest.json) maps the
original and retained SHA-256 for 485 evidence files. It distinguishes 317
files with direct identity redactions from 168 dependent records or
clarification notes. The original 50 tar packets, 24 command logs or
recipes, and two standalone gzip packets are preserved in local scratch;
their original hashes remain in the manifest.

Absolute local checkout and home paths, account names and hostnames in the
retained CAB evidence were replaced with role labels. The compressed packets
also had account names in tar metadata; 40 machine descriptions and build logs
needed body redaction. Another 24 retained command logs and shell recipes had
local paths. Packet member lists and types are unchanged, and every
member body equals its original except for those exact role substitutions.
The transformation did not alter a TRX test name or outcome. Every changed TRX
and JSON file still parses, every retained SHA-256 in the manifest matches its
file, and no original file SHA-256 remains as a reference in the retained
evidence outside the manifest. All 55 tar packets and their 50,727 members,
plus both standalone gzip payloads, were scanned for identities after the
repair, with zero findings. This is a presentation and reference repair, not a
new test run or a change to the tested source tree.

Thirteen earlier packet notes now distinguish source transfer checks on the
original packets from the SHA-256 of their retained role-redacted copies.

After redaction, `verify_structured_lanes.py` accepted the retained Windows
CAB reader passes (nine targets, 4.811 CPU-hours), the Windows shared pass
(ten targets, 4.229 CPU-hours), and the macOS trust-answer pass (one target,
4.995 CPU-hours). Each replay reported zero failures and no skipped oracle.

## Second pass for later records

Four records committed after the first pass still carried local account paths: the source-074 Linux and macOS
matrix W writer reports, the Linux budget machine description and the tuple-2 Windows determinism TRX. The same
role substitutions were applied to them, and their SHA-256 references were propagated through the records that
cite them. The [second manifest](runs/role-redaction-20261201-r2/manifest.json) maps the original and retained
SHA-256 for these 16 files (eight direct redactions, eight dependent records). No TRX test name or outcome changed,
every changed JSON file still parses, and no identity text remains in the CAB evidence folder. As with the first
pass, this repairs presentation and references; it is not a new test run.
