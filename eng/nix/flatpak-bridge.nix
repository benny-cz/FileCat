# The launch service of FileCat's Flatpak, from the .deb of its release, with NixOS's paths in its units.
{
  dpkg,
  fetchurl,
  lib,
  python3,
  stdenvNoCC,
  systemd,
  releaseInfo ? builtins.fromJSON (builtins.readFile ./release.json),
}:

stdenvNoCC.mkDerivation (finalAttrs: {
  pname = "filecat-flatpak-bridge";
  version = releaseInfo.version;
  src = fetchurl {
    url = "https://www.filecat.eu/releases/${finalAttrs.version}/filecat-flatpak-bridge_${finalAttrs.version}_all.deb";
    hash = releaseInfo.flatpakBridgeHash or (throw "FileCat ${releaseInfo.version} has no launch service for the Flatpak; later releases have one.");
  };

  nativeBuildInputs = [ dpkg ];
  buildInputs = [ python3 ];
  dontUnpack = true;
  dontBuild = true;

  installPhase = ''
    runHook preInstall
    dpkg-deb --extract "$src" package
    install -Dm755 package/usr/libexec/filecat/filecat-account-bridge.py "$out/libexec/filecat/filecat-account-bridge.py"
    install -Dm644 package/usr/share/filecat-flatpak-bridge/filecat-launch-guard.conf \
      "$out/share/filecat-flatpak-bridge/filecat-launch-guard.conf"
    install -Dm644 package/usr/share/doc/filecat-flatpak-bridge/README "$out/share/doc/filecat-flatpak-bridge/README"
    install -Dm644 package/usr/share/doc/filecat-flatpak-bridge/copyright \
      "$out/share/licenses/filecat-flatpak-bridge/LICENSE"
    for unit in service socket; do
      install -Dm644 "package/usr/lib/systemd/system/filecat-account-bridge.$unit" \
        "$out/lib/systemd/system/filecat-account-bridge.$unit"
    done
    substituteInPlace "$out"/lib/systemd/system/filecat-account-bridge.{service,socket} \
      --replace-fail /usr/bin/systemd-tmpfiles ${systemd}/bin/systemd-tmpfiles \
      --replace-fail /usr/share/filecat-flatpak-bridge/ "$out/share/filecat-flatpak-bridge/"
    substituteInPlace "$out/lib/systemd/system/filecat-account-bridge.service" \
      --replace-fail /usr/bin/python3 ${python3.interpreter} \
      --replace-fail /usr/libexec/filecat/ "$out/libexec/filecat/"
    runHook postInstall
  '';

  meta = {
    description = "Launch locks for FileCat's Flatpak";
    homepage = "https://www.filecat.eu/";
    license = lib.licenses.mit;
    platforms = lib.platforms.linux;
  };
})
