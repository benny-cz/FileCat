# Current-source Windows ten-format native selection

The Windows x64 selection used CAB candidate commit
`1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`, and source packet SHA-256
`d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`.
Core passed 51/51 shared contract cases. With `FILECAT_ARCHIVE_TXF_NATIVE=1`
and the exact-source portable worker, App passed 67 cases, skipped 25 cases
for other platforms, and failed none. The production portable ZIP passed
all 13 package route cases with worker SHA-256
`993fc64169b87bfbb00c1cbc7916b60439acc4a018f77c3f1001d40135087784`.
The ZIP has SHA-256
`4474dcd8837d2264ce68efd614e469356e1f8ca7e48075f5d5fea70e31a0c6ae`;
its SPDX SBOM has SHA-256
`d4bdec9bdac3aba71e1646965c2bfc2113f784be7032c2bc5e9e1d66f847f0cd`.

The [native ten-format receipt](runs/WP-X1-native-1e2/win-x64-native-ten-formats-1e2.json),
SHA-256 `4060f458fe1c6559d902ea5809c049ba2577fbe0b3a1fe960dd32f3e48598c3a`,
binds a passing native worker test for each of Zip, Tar, TarGzip, TarBzip2,
TarZstd, SevenZip, Gzip, Bzip2, Zstd and Rar5 to three retained TRX files.
The original Core, opt-in App and portable route TRXs respectively have
SHA-256 `8d9fbfd0bb5ce87147841383e48f68192e4ded5e5408f4cd70ccaecd0f21636b`,
`18b530ceb9cd636bdb8960de3c38a33ab3d6ab5691bdad89af878af4f05f31ad`
and `94b5f3971caad8eaf40ab68f0968d848fea7ecf540ed347e425cc99b74c66dca`.
The committed copies replace only machine identity and local path prefixes
with role labels; their test names and outcomes equal the original files.
An initial App selection without the native opt-in skipped 62 of 92 cases;
it was not used for this receipt.

This completes the current-source Windows native ten-format selection and
portable package component. The [installed setup route](CAB_PACKAGE_WINDOWS_CURRENT_20261201.md)
subsequently passed the same 13-case selection. Linux current-source
selection, legacy fuzz floors and `/r2` bundles remain open. No production
CAB route is listed by this result.
