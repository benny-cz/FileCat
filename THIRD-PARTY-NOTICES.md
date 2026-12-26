# Third-party notices

FileCat is MIT-licensed (see `LICENSE`). The table records its dependency license declarations.
Full license and notice texts retained from pinned packages and their declared source revisions
are in `licenses/dependencies`, with exact source identities and hashes in `index.json`.
The snapshot includes the pinned .NET 10.0.16 runtime pack texts (the apphost packs' texts too), build-only
packages and RID alternatives; it does not establish which components ship in each artifact or complete native
license eligibility. AppImage/native obligations remain under review before stable release.
FileCat builds SharpCompress from source without its UnRAR-derived RAR and PPMd code and ships it as
`FileCat.SharpCompress.dll`; `licenses/sharpcompress` (its component inventory `COMPONENTS.md`, `NOTICE`
and full license texts) ships with every package. Regenerate the exact
SPDX inventory whenever dependencies or the SDK change: `eng/publish.ps1` writes the Windows
`portable`, `fdd`, and `setup-payload` manifests; `eng/package-linux.sh` writes the Linux `tar`,
`deb`, and `appimage` manifests; and `eng/package-macos.sh` writes the macOS `macos-app` manifest.
Their filenames are `artifacts/sbom-<version>-<rid>-<artifact-kind>.spdx.json`. Review every
manifest together with the retained notice snapshot.
The Linux AppImages also include the wrapper texts: `licenses/appimage-runtime` in the
x86_64 AppImage and `licenses/appimage-runtime-aarch64` in the aarch64 AppImage. Each
index pins its runtime input, which FileCat keeps in `eng/linux/appimage-runtime`, and the
source archives of these texts. The runtime statically links libfuse (LGPL-2.1), so every
AppImage release also publishes `FileCat-<version>-<rid>-appimage-runtime-source.tar.gz`:
the exact libfuse, squashfuse and type2-runtime sources, a README and `rebuild.sh`, which
rebuilds the runtimes and relinks an AppImage with a modified libfuse.

| Component | Version | License | Notes |
|---|---|---|---|
| .NET runtime and libraries | 10.0.16 | MIT | Self-contained builds include the pinned runtime; framework-dependent builds use the separately serviced runtime |
| .NET application host (`Microsoft.NETCore.App.Host.<rid>`) | 10.0.16 | MIT | The launcher in every package, framework-dependent ones included: `FileCat.exe` and `FileCat.ShellHost.exe` on Windows, `FileCat` on Linux and macOS. Each is the pack's `apphost` template with the app's DLL name written in; on Windows it also carries that DLL's own Win32 resources and, once signed, FileCat's Authenticode signature, and on macOS an ad-hoc signature replaces Microsoft's. Its license and notice texts are the runtime pack's, byte for byte. Each package's SBOM lists it as a component |
| Avalonia (Avalonia, Desktop, Skia, HarfBuzz, Win32, X11, Native, FreeDesktop, AtSpi, Remote.Protocol, Themes.Fluent) | 12.1.4 | MIT | UI framework |
| Avalonia.Angle.Windows.Natives | 2.1.27548.20260419 | BSD-3-Clause (ANGLE) | Native OpenGL ES over Direct3D on Windows |
| SkiaSharp (+ native assets) | 3.119.4 | MIT; native Skia BSD-3-Clause | 2D graphics |
| SkiaSharp.NativeAssets.Linux.NoDependencies | 3.119.2 | MIT; bundled native notices | Resolved through the PDF renderer's package (PDFtoImage), but no FileCat package ships its files: the Linux packages ship `libSkiaSharp.so` from SkiaSharp.NativeAssets.Linux 3.119.4 (the SkiaSharp row), and their dependency manifests do not list this package. Exact package license and third-party notice bytes retained |
| PDFtoImage | 5.2.1 | MIT | PDF page rasterization inside FileCat's restricted viewer worker; no PDF actions, links or forms run |
| bblanchon.PDFium (Win32, Linux, macOS) | 147.0.7690 | NuGet declares Apache-2.0; PDFium includes BSD-3-Clause and other notices | Native PDF renderer. The NuGet packages omit license/notice files, so FileCat retains the exact `chromium/7690` vendor release archives' MIT root LICENSE and 15 third-party license members per platform. Native binary hashes match the NuGet/publish inputs on Windows x64/ARM64, Linux x64 and macOS ARM64. Final artifact-specific notice/SBOM review remains open |
| HarfBuzzSharp (+ native assets) | 8.3.1.3 | MIT; native HarfBuzz "Old MIT" | Text shaping |
| Avalonia Fluent menu item theme (changed copy) | 12.1.4 | MIT | `src/FileCat.App/Themes/MenuItemTheme.axaml` is copied from `src/Avalonia.Themes.Fluent/Controls/MenuItem.xaml` at the tag 12.1.4 of https://github.com/AvaloniaUI/Avalonia, with three changes: the key text, its direction and the shortening of long titles. Copyright (c) AvaloniaUI OÜ; the license text is Avalonia's, in `licenses/dependencies` |
| MicroCom.Runtime | 0.11.6 | MIT | COM interop helper used by Avalonia |
| Tmds.DBus.Protocol | 0.94.1 | MIT | Linux desktop integration (D-Bus) |
| CommunityToolkit.Mvvm | 8.4.0 | MIT | MVVM source generators |
| Microsoft.Web.WebView2 (Core API and loader) | 1.0.3179.45 | BSD-3-Clause | The viewer's web page view on Windows (D-51). FileCat uses an external WebView2 Runtime and does not redistribute that browser runtime |
| SSH.NET (FileCat build) | 2026.0.0 (commit 7b2fd3db) | MIT AND ISC | SFTP and SSH (ADR-17). Built from `src/ThirdParty/SshNet` with typed SFTP permissions requests. Copyright (c) Renci, Oleg Kapeljushnik, Gert Driesen and contributors. The BCrypt code retains its ISC notice and credits Damien Miller and Ryan D. Emerle. Full texts at `licenses/sshnet/LICENSE` and `licenses/sshnet/LICENSE-bcrypt`. |
| BouncyCastle.Cryptography | 2.7.0 | MIT | Cryptography used by SSH.NET, and Ed25519 and BLAKE2b for minisign signatures beside files |
| Microsoft.Extensions.Logging.Abstractions | 8.0.3 | MIT | Logging interfaces used by SSH.NET |
| Microsoft.Extensions.DependencyInjection.Abstractions | 8.0.2 | MIT | Resolved App runtime dependency |
| FluentFTP | 55.0.0 | MIT | FTP and FTPS (ADR-17 addendum, P8) |
| SharpCompress (FileCat's build, `FileCat.SharpCompress.dll`) | 0.50.5 (commit e4193af8) | MIT AND Apache-2.0 AND MS-PL AND BSD-2-Clause AND BSD-3-Clause AND Zlib | Read-only 7z, xz, bzip2, and zstd (ADR-07, P8); Copyright (c) Adam Hathcock and SharpCompress contributors. Built from `src/ThirdParty/SharpCompress`, cut down to its 7z, bzip2, xz and zstd readers: none of its RAR support and PPMd variant H, which it ported from UnRAR, and none of its other formats (among them ZIP's Info-ZIP-derived implode and reduce decoders). 7z PPMd decodes through FileCat's PPMd model (rardecode row). SharpCompress itself is MIT; its parts from other projects keep their own licenses, all OSI-approved, listed file by file in `licenses/sharpcompress/COMPONENTS.md`, with `NOTICE` and the full texts, shipped with FileCat |
| rardecode (ported RAR/PPMd and password primitives) | v2.4.5 | BSD-2-Clause | `src/FileCat.Archives/Rar` ports its RAR decoding, `src/FileCat.Archives/Writing/Rar5EncryptionPrimitives.cs` its bounded RAR5 password/checksum derivation, and `src/ThirdParty/SharpCompress/Compressors/PPMd/PpmdModelH.cs` its PPMd variant H model, which RAR 3 and 7z PPMd share; Copyright (c) 2015 Nicholas Waples. Full text below and in `licenses/rardecode/LICENSE`; no UnRAR source |
| XADMaster (ported source in FileCat's RAR 1.5 decoder) | commit 7cb9ee0a | LGPL-2.1-or-later | `src/FileCat.Archives.Rar15` ports its RAR 1.5 decoding (XADRAR15Handle) into the separate, replaceable `FileCat.Archives.Rar15.dll`; Copyright (c) 2017-present MacPaw Way Ltd., originally by Dag Ågren. Notice below; full text in `licenses/xadmaster/LICENSE`, shipped with FileCat; no UnRAR source |
| LTRData.DiscUtils (Core, Streams, Iso9660, Udf) | 1.0.89 | MIT | Read-only ISO 9660 and UDF images (ADR-07, P8); DiscUtils by Kenneth Bell and contributors, maintained by LTR Data |
| LTRData.Extensions | 1.0.23 | MIT | Helpers used by DiscUtils; Copyright (c) 2011 - 2026, Olof Lagerkvist, LTR Data (the signed package's own declaration). Its MIT notice is in full below; the package ships no license file, so the canonical MIT text is retained as well |
| AppImage type2-runtime (Linux AppImages only) | commit fedfad51; x86_64: upstream GitHub asset 657374641; aarch64: FileCat's own build of the same sources (2026-12-18); both kept in `eng/linux/appimage-runtime` and pinned by checksum | MIT root; libfuse LGPL-2.1; other linked components have their own licenses | x86_64: the official producer log binds Alpine 3.21 digest `ce6475…3507`, libfuse 3.15.0, squashfuse 0.5.2, musl 1.2.5-r11, zstd 1.5.6-r2, zlib 1.3.2-r1 and mimalloc 2.1.7-r0. aarch64: FileCat's build log binds the arm64 image of the same Alpine index, libfuse 3.15.0, squashfuse 0.5.2, musl 1.2.5-r12, zstd 1.6.0-r1, zlib 1.4-r0 and mimalloc 2.1.7-r0. Original source license texts are retained in `licenses/appimage-runtime` and `licenses/appimage-runtime-aarch64`. The runtime's corresponding source, with a rebuild and relink script, is published with every AppImage release as `FileCat-<version>-<rid>-appimage-runtime-source.tar.gz`. The tarball and Debian package omit this wrapper |
| Inno Setup installer engine, loader and uninstaller (Windows setup package only) | 6.7.1 | Inno Setup license (modified BSD) | Generated installer bytes; Copyright (C) 1997-2026 Jordan Russell, portions Copyright (C) 2000-2026 Martijn Laan. Full license installed as `licenses/InnoSetup-6.7.1.txt`; compiler inputs pinned in `eng/toolchains/inno-setup.json` |
| Unicode CLDR plural rules (cldr-core, supplemental/plurals.json) | 49.0.0 | Unicode-3.0 | Build input `eng/localization/cldr/plurals.json`: its plural rules are compiled into the language registry in `FileCat.Core.dll`. Copyright © 2001–2026 Unicode, Inc. Full text in `licenses/cldr/LICENSE`, shipped with FileCat |

Selected LZMA SDK BCJ2 encoding source is also used by the development archive-writing engine:
`src/FileCat.Archives/Writing/SevenZipBcj2Encoder.cs` adapts `Bcj2Enc.c` and `Bcj2.h` from SDK 26.05,
commit `b88c6bc09339de32f7d18bbab900686b244f42ba`. Each file declares **Igor Pavlov: Public domain**.
FileCat adds bounded stream-only IO, source hashing, cancellation and ownership controls. The exact individual
source notices/blob/SHA-256 identities are retained in
`eng/validation/archive-writing/sevenzip-feasibility/ppmd-filter-sources.json`. This uses those individually
permitted source files, not the full 7-Zip/UnRAR distribution. Production writer qualification remains open.

Test-only (not shipped): sample archives from SharpCompress's test suite (MIT), listed in
`tests/FileCat.Core.Tests/TestData/Archives/README.md`; the SharpCompress 0.50.5 package (MIT; its RAR and PPMd
variant H decoders are ported from UnRAR) as the reference reader FileCat's RAR and 7z PPMd decoding is compared
with; pyftpdlib (MIT) as the FTP/FTPS server in tests; disk images
made by FileCat's own `eng/make-recovery-fixtures.sh` (generated text only; `TestData/Recovery/README.md`).

Build-time only (not shipped): Avalonia.BuildServices (MIT) — its usage-statistics task is disabled in
`Directory.Build.targets`; appimagetool 1.9.1 (MIT, pinned by
checksum in `eng/package-linux.sh`) builds the AppImages.

No code from Open Salamander, and no code or assets from Total Commander or FAR Manager,
are included; they served as behavioral references only.
The FileCat icon is original artwork (`eng/make-icon.ps1`).

## LTRData.Extensions (MIT)

`LTRData.Extensions.dll`, a helper library of LTRData.DiscUtils. The signed NuGet package declares the MIT
license by expression and this copyright, and carries no license file of its own.

MIT License

Copyright (c) 2011 - 2026, Olof Lagerkvist, LTR Data

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the
following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial
portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO
EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE
USE OR OTHER DEALINGS IN THE SOFTWARE.

## rardecode (BSD-2-Clause)

FileCat's RAR reader, and the PPMd variant H model in `FileCat.SharpCompress.dll` that RAR 3 and 7z PPMd
share, and the RAR5 password/checksum primitives in `FileCat.Archives`/`FileCat.Archives.Writing`, contain code ported
from rardecode (https://github.com/nwaples/rardecode).

```
Copyright (c) 2015, Nicholas Waples
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## XADMaster (LGPL-2.1-or-later)

FileCat's RAR 1.5 decompression, the separate assembly `FileCat.Archives.Rar15.dll`, is a C# port of
code from XADMaster (https://github.com/MacPaw/XADMaster, commit
7cb9ee0abbb163f261e4cb74501e15067032319c), The Unarchiver's archive library.

```
Copyright (c) 2017-present, MacPaw Way Ltd. All rights reserved.
XADMaster was originally written by Dag Ågren.

This library is free software; you can redistribute it and/or
modify it under the terms of the GNU Lesser General Public
License as published by the Free Software Foundation; either
version 2.1 of the License, or (at your option) any later version.

This library is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
Lesser General Public License for more details.
```

The full license text is `licenses/xadmaster/LICENSE`, which FileCat's packages ship with this file.
The library's complete corresponding source is `src/FileCat.Archives.Rar15` in FileCat's public
source repository; you may modify it and replace the DLL with your own build
(`licenses/xadmaster/README.md`).
