{
  appimageTools,
  autoPatchelfHook,
  dbus,
  fontconfig,
  fetchurl,
  glib,
  gtk3,
  icu,
  krb5,
  lib,
  libGL,
  libice,
  libsecret,
  libsm,
  libx11,
  libxcursor,
  libxi,
  libxrandr,
  lttng-ust_2_12,
  makeWrapper,
  openssl,
  patchelf,
  pax-utils,
  stdenv,
  webkitgtk_4_1,
  zlib,
  releaseInfo ? builtins.fromJSON (builtins.readFile ./release.json),
  appImageSource ? fetchurl {
    url = "https://www.filecat.eu/releases/${releaseInfo.version}/FileCat-${releaseInfo.version}-x86_64.AppImage";
    hash = releaseInfo.appImageHash;
  },
}:

let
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
  # Libraries .NET opens at run time in every FileCat process, the confined workers included: ICU for globalization
  # and OpenSSL for cryptography. With the closure of the bundle's own libraries they are copied into the bundle;
  # FileCat's own process finds the other runtime libraries where Nix keeps them, through its runpath.
  workerLibraries = [
    icu
    openssl
  ];
  # Libraries only FileCat's own process loads, at run time: D-Bus for screen readers (Avalonia's AT-SPI bridge), the
  # desktop keyring and the page view. The confined workers never load them, so they stay where Nix keeps them
  # instead of being copied into the workers' boundary.
  desktopLibraries = [
    dbus
    gtk3
    libsecret
    webkitgtk_4_1
  ];
  desktopSonames = [ "libdbus-1.so.3" "libgtk-3.so.0" "libsecret-1.so.0" "libwebkit2gtk-4.1.so.0" ];
  runpath = packages: map (package: "${lib.getLib package}/lib") packages;
in
stdenv.mkDerivation (finalAttrs: {
  pname = "filecat";
  version = releaseInfo.version;
  src = appimageTools.extract {
    inherit (finalAttrs) pname version;
    src = appImageSource;
  };
  passthru.image = appImageSource;
  dontBuild = true;
  dontStrip = true;
  dontAutoPatchelf = true;

  nativeBuildInputs = [ autoPatchelfHook makeWrapper patchelf pax-utils ];
  buildInputs = [ stdenv.cc.cc.lib lttng-ust_2_12 zlib ] ++ runtimeLibraries;
  appendRunpaths = runpath (runtimeLibraries ++ desktopLibraries);

  postFixup = ''
    app="$out/lib/filecat"
    native="$app/nix-runtime"
    mkdir "$native"
    addAutoPatchelfSearchPath "$app"
    autoPatchelf "$app"

    # The confined worker can execute and read the application directory, within a bounded size.
    # Keep its loader and the native libraries it loads inside that same boundary, each once, under its soname.
    loader=${stdenv.cc.bintools.dynamicLinker}
    dependencyPath="''${loader%/*}:${lib.makeLibraryPath runtimeLibraries}"
    {
      printf '%s\n' "$loader"
      for directory in "$app" ${lib.escapeShellArgs (runpath workerLibraries)}; do
        for input in "$directory"/*; do
          if [ -f "$input" ] && patchelf --print-needed "$input" >/dev/null 2>&1; then
            LD_LIBRARY_PATH="$dependencyPath" lddtree -l "$input"
          fi
        done
      done
    } | sort -u > native-libraries.list
    while IFS= read -r library; do
      case "$library" in
        "$app"/*) continue ;;
        /nix/store/*) ;;
        "''${loader##*/}") library="$loader" ;;
        *) echo "Unresolved FileCat native library: $library" >&2; exit 1 ;;
      esac
      soname=$(patchelf --print-soname "$library" 2>/dev/null || true)
      target="$native/''${soname:-''${library##*/}}"
      if [ -e "$target" ]; then
        cmp "$library" "$target"
      else
        install -m755 "$library" "$target"
      fi
    done < native-libraries.list

    for binary in "$app"/* "$native"/*; do
      if [ "$binary" = "$native/''${loader##*/}" ] || ! [ -f "$binary" ] || ! patchelf --print-needed "$binary" >/dev/null 2>&1; then
        continue
      fi
      if patchelf --print-interpreter "$binary" >/dev/null 2>&1; then
        patchelf --set-interpreter "$native/''${loader##*/}" "$binary"
      fi
      if [[ "$binary" == "$native/"* ]]; then
        patchelf --set-rpath '$ORIGIN' "$binary"
      else
        rpath=$(patchelf --print-rpath "$binary")
        patchelf --set-rpath '$ORIGIN/nix-runtime'"''${rpath:+:$rpath}" "$binary"
      fi
    done

    # The .NET runtime opens the libraries FileCat loads at run time, so its runpath must lead to each of them.
    runtimeRpath=$(patchelf --print-rpath "$app/libcoreclr.so")
    for soname in ${lib.escapeShellArgs desktopSonames}; do
      found=
      for directory in ${lib.escapeShellArgs (runpath desktopLibraries)}; do
        case ":$runtimeRpath:" in
          *":$directory:"*) if [ -e "$directory/$soname" ]; then found=1; fi ;;
        esac
      done
      if [ -z "$found" ]; then
        echo "FileCat's run-time library $soname is on none of its runpaths" >&2
        exit 1
      fi
    done
  '';

  installPhase = ''
    runHook preInstall
    mkdir -p "$out/bin" "$out/lib/filecat"
    cp -R usr/lib/filecat/. "$out/lib/filecat/"
    chmod -R u+w "$out/lib/filecat"
    makeWrapper "$out/lib/filecat/FileCat" "$out/bin/filecat"
    install -Dm444 filecat.desktop "$out/share/applications/filecat.desktop"
    substituteInPlace "$out/share/applications/filecat.desktop" \
      --replace-fail 'Exec=FileCat %F' 'Exec=filecat %F'
    icons=usr/share/icons/hicolor
    for icon in "$icons"/*/apps/filecat.png; do
      install -Dm444 "$icon" "$out/share/icons/hicolor/''${icon#"$icons/"}"
    done
    install -Dm444 usr/share/metainfo/io.github.benny_cz.FileCat.metainfo.xml \
      "$out/share/metainfo/io.github.benny_cz.FileCat.metainfo.xml"
    runHook postInstall
  '';

  meta = {
    description = "Keyboard-first, multi-panel file manager";
    homepage = "https://www.filecat.eu/";
    license = lib.licenses.mit;
    mainProgram = "filecat";
    platforms = [ "x86_64-linux" ];
    sourceProvenance = with lib.sourceTypes; [ binaryNativeCode ];
  };
})
