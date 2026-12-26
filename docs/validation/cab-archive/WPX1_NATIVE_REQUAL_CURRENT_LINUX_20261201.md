# Current-source Linux ten-format native selection

Ubuntu `linux-x64` tested CAB candidate commit
`1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`, from the Git source packet
SHA-256 `d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`.
The opt-in native selection's sealed evidence packet has SHA-256
`437241dee52424f80ec1d23b0eb1c20684e9df1ee19bc909ba195cc6ef41d7f4`.
Core passed 51/51. App passed 46 cases, skipped 46 cases for other platforms,
and failed none. This opt-in run followed the passing installed `.deb` route;
the earlier run without the package opt-in passed 33 cases and skipped 59.

The [native ten-format receipt](runs/WP-X1-native-1e2/linux-x64-native-ten-formats-1e2.json),
SHA-256 `7c3e8f29deb946c97204941b2c1feb15a682355bc9a3807645b69069ac963cc8`,
binds a passing App result for each of Zip, Tar, TarGzip, TarBzip2, TarZstd,
SevenZip, Gzip, Bzip2, Zstd and Rar5, plus the 13/13 installed package route.
The receipt checked the exact source packet, test totals and all ten test names
against the prior selection. Its three committed TRX copies replace only host
identity and local path prefixes; test names and outcomes match the raw TRX
files retained in the sealed packets. The raw Core, App and package-route TRX
SHA-256 values are respectively `535c826b98f34453c033d4e03110b0a37c634f703899878d77f0917c5e2ed679`,
`35be2b3133a96cfbf9a5676b8629dd454aa723cea41e1ffa045ebf98758b4121`
and `ef7a20570563118348896e59585e120f2ab214378d9ede504d5333125b3d36a0`.

This completes the three-platform current-source ten-format selection at
source 1e2. The affected legacy fuzz floors and `/r2` bundles remain open.
The later LZX encoder change requires affected-source requalification before
G-REQUAL can pass. CAB remains absent from the production writer list.
