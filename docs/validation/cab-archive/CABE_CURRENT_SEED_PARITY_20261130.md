# Embedded seed parity with the current source

At commit `df5e4a332598997cfc909ff763789a62bf30efad`, the current-source
`FileCat.Archives` and `ArchiveFuzzHarness` builds succeeded on Windows. The
harness generated a fresh `make-worker-seeds` directory. The
[archive comparator](../../../eng/validation/archive-writing/compare_worker_seed_archives.py)
compared its bytes against the committed
[source-913 embedded seed archive](runs/G-EMB-structured-win-913-20261130/seeds.tar.gz).
The [verification result](runs/EMB-seed-equivalence-20261130/verification.json)
(SHA-256 `93871953ead937e50db9d87c0830efab9d28fe5d1e0aa1f3d0b738a31b14d627`)
records the current harness and Core DLL hashes and **exact matches for all
17 seeds**: seven PE, five CFB/MSI and five host-reader inputs, with no
missing, extra or changed files. The independent Apple Silicon source-913
seed folder also matched the sealed PE image's seven seeds
[byte for byte](runs/CAB-EMB-PE-fuzz-913-20261130/seed-parity.json).

The linked `MsiTestTableWriter` change since source 913 adds an optional
`duplicateMediaColumnNumber` argument whose default is false. No embedded
target passes that argument. The exact seed comparison confirms its default
path produces the same files at the current source. Other Core changes since
source 913 are CAB write-planner refusal text/order, command key bindings,
local listing hidden-flag rules and a theme XML comment. The embedded fuzz
targets use the virtual PE/MSI host and CAB readers; they do not call those
changed paths. This is target-specific input-equivalence evidence for review,
not an independent implementation review or a complete embedded campaign.

A separate comparison of the read and write seed archives found seven signed
fixtures that differed across source generations. Regenerating the current
source's seeds twice changed exactly those same seven files; the test signer
creates a fresh RSA key and uses the current time. All three embedded target
folders stayed byte-identical across those two generations. Signed-fixture
variation is recorded here so later corpus replay uses pinned inputs instead
of assuming independent generations have the same signature bytes.
