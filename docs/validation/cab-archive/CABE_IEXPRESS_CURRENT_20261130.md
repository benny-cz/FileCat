# IExpress cabinet machine-local lane

The opt-in Windows lane `WP-E1-IEXPRESS` passed from clean commit
`027ee6507073131b8eb098eb7165e5ca77a109af` (tree
`a12b5e5decb31f2487fe2848f2ac8244e814ca7b`). The Windows test machine
ran `iexpress.exe` version `11.00.26100.6` with `FILECAT_CAB_IEXPRESS=1`.
The test made two owned files in a temporary directory, generated a SED file,
and ran `iexpress.exe /N /Q` there. It found the one
`RCDATA-CABINET-1033.cab` resource in the generated package and read both
inner files through FileCat's CAB reader to their original bytes. The test
cleaned up its package and input files.

The [source-bound receipt](runs/WP-E1-IEXPRESS-win-x64-027-20261130/receipt.json)
has SHA-256 `43193f59f06e335b2c4d9a0e8f5d7867ae9dca8ab2fc7caa41e75411c6acc6eb`.
`check-test-run.py` accepted the original
[TRX](runs/WP-E1-IEXPRESS-win-x64-027-20261130/FileCat.Core.Tests.trx),
test assembly, inventory, required environment value, and clean checkout:
one passed, zero skipped, zero failed. The runner invocation and summary are
retained beside the receipt. The exact run folder remains in
`{repo}\.tmp\wp-e1-iexpress-win-027`.

This completes the machine-local IExpress case of `TESTS.md` §3.5 and the
IExpress part of §8-19. `G-EMB (a)` remains open for the other fixture and
three-platform conditions.
