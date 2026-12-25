# Source-913 shared native fuzz family

The Ubuntu `linux-x64` image for commit `9139963aafb1d02eb913b4e3a4c66b12f89d7228`
finished and sealed 13 clean runs for the 11 shared state, worker-protocol,
and recovery targets. The host verifier independently reopened every sealed
transport and checked its candidate and packet binding, canary discovery and
replay, short qualification, synthetic seed inventory, instrumented production
methods, terminal systemd result, and absence of crash artifacts. The
[campaign listing](runs/WP-X1-shared-source913-20261201/campaign-list.json)
has SHA-256 `c8c67a10a12c0001766c80fcfa543674708f39f10c8802c4d0f000e9e96b1450`;
the [full host report](runs/WP-X1-shared-source913-20261201/campaign-report.json)
has SHA-256 `29db5a9678524cfa43669f61164bf097618f45fab1920e4681b2c760822aa6a8`.
The raw transports remain in the ignored local evidence store.

The runs total **30.295 CPU-hours and 907,652,513 calls**. Each target exceeds
its two-hour floor, and the shared family exceeds 24 CPU-hours. The
`input-schema-4-attributes` counter reached 939,849. The `record-kind-9`
counter reached only **40**, below its required 1,000. The verifier therefore
reports `floors_met: false`; this campaign alone does not close the gate.

At local candidate `4693358d699c43ec5b9bd63642486112479073bd`, the worker
target's raw transcript mutation rarely preserves an entire valid
CAB folder-witness response. A new structured input mode now starts from a
response recorded from the real in-process CAB worker and varies the two
boundaries that split its folder-witness record into three valid control
fragments. The target still checks the exact request and reassembles and
compares the complete witness response; its existing raw frame seeds continue
to fuzz malformed kinds, lengths, and payloads. Both new seeds and the
original CAB assessment seed passed direct replay. A 30-second Windows
structured smoke run made 143,084 calls, accepted 19,691, had no failure,
and reached `record-kind-9` 16,002 times. Its
[run report](runs/WP-X1-shared-source913-20261201/worker-chunk-structured-win-x64-30s.json)
has SHA-256 `959e6eb0f026a448174ac7207bddaebea689f975b5fd820095c95ce49f4ab299`.
An Apple Silicon 30-second structured run made 299,084 calls, accepted 41,078,
had no failure, and reached `record-kind-9` 33,394 times. Its
[run report](runs/WP-X1-shared-source913-20261201/worker-chunk-structured-osx-arm64-30s.json)
has SHA-256 `f0c73d31d6f1014c1142a1cc31d63ed193313aa956a502e78706a80560ad78e7`.
The Ubuntu native short qualification of the same candidate made 205,643
calls, reached `record-kind-9` 1,135 times, and ended cleanly without artifacts.
The [seed parity record](runs/WP-X1-shared-source913-20261201/worker-seed-parity-913-to-469.json),
SHA-256 `45327f77e4d8df0d5da07de789919114dddfd7f2bb9d9ccdb94a2672502023c0`,
compares the two images' input bytes: all 11 original worker seeds are identical,
and the corrected harness adds only the two structured witness-chunk seeds.
These short runs are diagnostic; the new long native run and source-equivalence
review are still required.
