# Current-source Linux package routes

Ubuntu built the production `.deb` and AppImage from CAB candidate commit
`1e2ee6931d7314a8bdc4a80a62b36a68013a2b4c`, tree
`a73f7269bf7589ee0211d42f5fa18e6affd3ca91`, using the source packet
SHA-256 `d26c25a0a80aafc4bf64be0682748821e150df74871dbf707e512fb05b24deb0`.
The sealed build and route packet has SHA-256
`54af12d83eb80be7208d9ead667d1ba04308ecb70a0f4f60ea5dd3503ede50ea`.
The `.deb` SHA-256 is
`81e1ffa45cd3617080906b9cc3586d66d57b37b195ad2e17776fbaa987cef55a`;
the AppImage SHA-256 is
`ee0a3ec71b00f9fcf75e4b0dff12ab6a6f9328784d621f3fd8748affa8bd7e4e`.
Both package files were copied to local scratch and their hashes rechecked.

The `.deb` installed under `/opt/filecat`. Its `FileCat` worker SHA-256 is
`4c3eadbeb841ed05b783d5e99cef523658b9189a898965e1179629ac03207927`;
the copied worker bytes matched that hash. The exact-source App test assembly
SHA-256 is
`c1ce345fc4329f87494ceec09fd54ae432d92eba200864941df2f61b862ca0a9`.
The installed production route passed 13/13 App cases, the installed worker
location passed 1/1 Core case, and the mounted AppImage refusal passed 1/1
Core case. The AppImage FUSE mount was cleared by the route runner.

The [package route receipt](runs/WP-W10-package-1e2/linux-package-route-1e2.json),
SHA-256 `b2f03c786e3e3e6d2e93f0fc8cf783be4bd405009f98869282c0e7e8a5f17218`,
binds the package and worker hashes, the compiled test assembly, the three
passing TRX files and the unchanged 13-case route selection. The committed TRX
copies have host identity and local path prefixes redacted without changing
test names or outcomes. The raw route, location and AppImage refusal TRX
SHA-256 values are respectively `ef7a20570563118348896e59585e120f2ab214378d9ede504d5333125b3d36a0`,
`92ae09ba914076b92cd0466589dc7bc8c58fe835042d1f69482196c4a870655f`
and `baaeda7df91000ff9d3f3ef076b5b8000bb1064c09986381da8c45eb2a52de8b`.
The packages, worker, raw packet and test assembly remain in ignored local
validation scratch storage.

This establishes the source-1e2 Linux package lanes. The later LZX encoder
change still needs its affected-source requalification before the writing and
ten-format gates can pass.
