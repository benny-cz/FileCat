{
  autoPatchelfHook,
  buildDotnetModule,
  dotnetCorePackages,
  fetchurl,
  fontconfig,
  glib,
  icu,
  krb5,
  lib,
  libGL,
  libice,
  libsm,
  libx11,
  libxcursor,
  libxi,
  libxrandr,
  lttng-ust_2_12,
  openssl,
  stdenv,
  zlib,
  sourceArchive ? fetchurl {
    url = "https://www.filecat.eu/releases/1.1.1/FileCat-1.1.1-source.tar.gz";
    hash = "sha256-IeiuCZlhOCvI4VHjJn3rWfXPlNEjOuV1WzvHkGh12Gk=";
  },
}:

let
  sdk = dotnetCorePackages.sdk_10_0;
  runtime = dotnetCorePackages.runtime_10_0;
  runtimeLibraries = [
    fontconfig
    glib
    icu
    krb5
    libGL
    libice
    libsm
    libx11
    libxcursor
    libxi
    libxrandr
    openssl
  ];
in
assert lib.assertMsg (lib.versionAtLeast runtime.version "10.0.16")
  "FileCat requires the .NET 10.0.16 security update. This Nixpkgs revision provides ${runtime.version}.";
buildDotnetModule (finalAttrs: {
  pname = "filecat";
  version = "1.1.1";
  src = sourceArchive;
  projectFile = "src/FileCat.App/FileCat.App.csproj";
  nugetDeps = ./desktop-deps.json;
  dotnet-sdk = sdk;
  dotnet-runtime = runtime;
  nativeBuildInputs = [ autoPatchelfHook ];
  buildInputs = [ lttng-ust_2_12 stdenv.cc.cc.lib zlib ] ++ runtimeLibraries;
  runtimeDeps = runtimeLibraries;
  appendRunpaths = map (package: "${lib.getLib package}/lib") runtimeLibraries;
  executables = [ "FileCat" ];

  postPatch = ''
    substituteInPlace global.json --replace-fail '"10.0.101"' '"${sdk.version}"'
  '';

  dotnetFlags = [
    "-p:Version=${finalAttrs.version}"
    "-p:StartupHookSupport=false"
    "-p:FileCatUpdateDependencyLocks=true"
  ];

  postInstall = ''
    rm -f "$out/lib/filecat/"FileCat.ShellHost* "$out/lib/filecat/"FileCat.PrivilegedHost*
    install -Dm444 eng/TerminalHostComparison/filecat-launch-guard.tmpfiles.conf \
      "$out/lib/tmpfiles.d/filecat-launch-guard.conf"
    install -Dm444 LICENSE "$out/share/licenses/filecat/LICENSE"
    install -Dm444 THIRD-PARTY-NOTICES.md "$out/share/licenses/filecat/THIRD-PARTY-NOTICES.md"
    cp -R licenses/dependencies "$out/share/licenses/filecat/dependencies"
    cp -R licenses/sharpcompress licenses/xadmaster licenses/rardecode "$out/share/licenses/filecat/"
    # The license of the Unicode CLDR data that is compiled into FileCat.Core.dll; the 1.1.1 sources have neither.
    if [ -d licenses/cldr ]; then cp -R licenses/cldr "$out/share/licenses/filecat/"; fi
  '';

  meta = {
    description = "Keyboard-first, multi-panel file manager";
    homepage = "https://www.filecat.eu/";
    license = lib.licenses.mit;
    mainProgram = "FileCat";
    platforms = [ "x86_64-linux" ];
  };
})
