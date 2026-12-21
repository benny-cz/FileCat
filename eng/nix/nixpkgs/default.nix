{
  buildDotnetModule,
  dotnetCorePackages,
  fetchurl,
  icu,
  lib,
  openssl,
  sourceArchive ? fetchurl {
    url = "https://www.filecat.eu/releases/1.1.1/FileCat-1.1.1-source.tar.gz";
    hash = "sha256-IeiuCZlhOCvI4VHjJn3rWfXPlNEjOuV1WzvHkGh12Gk=";
  },
}:

let
  sdk = dotnetCorePackages.sdk_10_0;
  runtime = dotnetCorePackages.runtime_10_0;
in
assert lib.assertMsg (lib.versionAtLeast runtime.version "10.0.16")
  "FileCat requires the .NET 10.0.16 security update. This Nixpkgs revision provides ${runtime.version}.";
buildDotnetModule (finalAttrs: {
  pname = "filecat-tui";
  version = "1.1.1";
  src = sourceArchive;
  projectFile = "src/FileCat.Terminal.CompatHost/FileCat.Terminal.CompatHost.csproj";
  nugetDeps = ./deps.json;
  dotnet-sdk = sdk;
  dotnet-runtime = runtime;
  runtimeDeps = [ icu openssl ];
  executables = [ "filecat-tui" ];

  postPatch = ''
    substituteInPlace global.json --replace-fail '"10.0.101"' '"${sdk.version}"'
  '';

  dotnetFlags = [
    "-p:Version=${finalAttrs.version}"
    "-p:StartupHookSupport=false"
    # The upstream lock covers all release RIDs. This build restores one RID
    # offline from the Nix-pinned NuGet store.
    "-p:FileCatUpdateDependencyLocks=true"
  ];

  postInstall = ''
    install -Dm444 eng/linux/filecat-tui.1 "$out/share/man/man1/filecat-tui.1"
    install -Dm444 eng/TerminalHostComparison/filecat-launch-guard.tmpfiles.conf \
      "$out/lib/tmpfiles.d/filecat-launch-guard.conf"
    install -Dm444 LICENSE "$out/share/licenses/filecat-tui/LICENSE"
    install -Dm444 eng/TerminalNotices/THIRD-PARTY-NOTICES.md "$out/share/licenses/filecat-tui/THIRD-PARTY-NOTICES.md"
    cp -R licenses/terminal-dependencies "$out/share/licenses/filecat-tui/dependencies"
    cp -R licenses/sharpcompress licenses/xadmaster licenses/rardecode "$out/share/licenses/filecat-tui/"
  '';

  meta = {
    description = "Keyboard-first, multi-panel terminal file manager";
    homepage = "https://www.filecat.eu/";
    license = lib.licenses.mit;
    mainProgram = "filecat-tui";
    platforms = [ "x86_64-linux" ];
  };
})
