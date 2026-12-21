# Development RPM layout for the already-reviewed Linux x64 payloads. A release
# candidate must supply its own version, release, signed inputs and pipeline gate.
%{!?filecat_payload_version:%{error:Define filecat_payload_version for the matching tarballs}}
%{!?filecat_rpm_version:%{error:Define filecat_rpm_version}}
%{!?filecat_rpm_release:%{error:Define filecat_rpm_release}}
%global debug_package %{nil}
# Self-contained .NET files have their own SBOM. Do not rewrite them in RPM post-processing.
%global __brp_strip %{nil}
%global __brp_strip_comment_note %{nil}
%global __brp_strip_static_archive %{nil}
# .NET's optional tracing provider links liblttng-ust.so.0; Fedora 45 has no
# provider for that SONAME. The normal terminal launcher runs without it.
%global __requires_exclude ^liblttng-ust\\.so\\.0\\(\\)\\(64bit\\)$

Name:           filecat
Version:        %{filecat_rpm_version}
Release:        %{filecat_rpm_release}%{?dist}
Summary:        Multi-panel file manager
License:        MIT
URL:            https://www.filecat.eu/
ExclusiveArch:  x86_64
Source0:        FileCat-%{filecat_payload_version}-linux-x64.tar.gz
Source1:        filecat-tui-%{filecat_payload_version}-linux-x64.tar.gz
Source2:        io.github.benny_cz.FileCat.metainfo.xml
Source3:        filecat-launch-guard.tmpfiles.conf
Requires:       filecat-launch-guard = %{version}-%{release}
# .NET and Avalonia load these at run time, where RPM's scan of linked libraries does not see them; the .deb names
# the same ones. Without ICU both clients stop at start, as a minimal Fedora 45 showed (18 December 2026).
Requires:       libicu
Requires:       openssl-libs
Requires:       libX11
Requires:       libICE
Requires:       libSM
Recommends:     xdg-utils
Recommends:     glib2
Recommends:     shared-mime-info
Recommends:     libsecret
Recommends:     webkit2gtk4.1

%description
FileCat desktop file manager and its self-contained .NET runtime.

%package -n filecat-tui
Summary:        FileCat terminal file manager
Requires:       filecat-launch-guard = %{version}-%{release}
Requires:       libicu
Requires:       openssl-libs

%description -n filecat-tui
FileCat terminal file manager and its self-contained .NET runtime.

%package -n filecat-launch-guard
Summary:        Shared FileCat machine launch guard
Requires(post): /usr/bin/systemd-tmpfiles

%description -n filecat-launch-guard
Provisions stable root-owned lock files shared by the desktop and terminal clients.

%prep
%setup -q -c -T -n filecat-rpm-build
tar --no-same-owner -xzf %{SOURCE0}
tar --no-same-owner -xzf %{SOURCE1}

%build

%install
install -d -m 0755 %{buildroot}/opt/filecat %{buildroot}/opt/filecat-tui
cp -a FileCat-%{filecat_payload_version}/. %{buildroot}/opt/filecat/
cp -a filecat-tui-%{filecat_payload_version}/. %{buildroot}/opt/filecat-tui/
install -D -m 0644 FileCat-%{filecat_payload_version}/filecat.desktop \
  %{buildroot}%{_datadir}/applications/filecat.desktop
install -D -m 0644 %{SOURCE2} \
  %{buildroot}%{_datadir}/metainfo/io.github.benny_cz.FileCat.metainfo.xml
install -D -m 0644 FileCat-%{filecat_payload_version}/filecat.png \
  %{buildroot}%{_datadir}/icons/hicolor/256x256/apps/filecat.png
install -D -m 0644 %{SOURCE3} \
  %{buildroot}%{_tmpfilesdir}/filecat-launch-guard.conf
install -d -m 0755 %{buildroot}%{_bindir} %{buildroot}%{_mandir}/man1
ln -s ../../opt/filecat/FileCat %{buildroot}%{_bindir}/filecat
ln -s ../../opt/filecat-tui/filecat-tui %{buildroot}%{_bindir}/filecat-tui
gzip -9n < filecat-tui-%{filecat_payload_version}/filecat-tui.1 \
  > %{buildroot}%{_mandir}/man1/filecat-tui.1.gz
chmod 0644 %{buildroot}%{_mandir}/man1/filecat-tui.1.gz
rm -f %{buildroot}/opt/filecat/filecat.desktop \
  %{buildroot}/opt/filecat/filecat.png \
  %{buildroot}/opt/filecat/filecat-launch-guard.conf \
  %{buildroot}/opt/filecat/install-desktop-entry.sh \
  %{buildroot}/opt/filecat/install-launch-guard.sh \
  %{buildroot}/opt/filecat-tui/filecat-launch-guard.conf \
  %{buildroot}/opt/filecat-tui/install-launch-guard.sh \
  %{buildroot}/opt/filecat-tui/filecat-tui.1
if find %{buildroot} -perm /022 ! -type l -print -quit | grep -q .; then
  echo 'RPM stage contains group- or other-writable files' >&2
  exit 1
fi

%post -n filecat-launch-guard
/usr/bin/systemd-tmpfiles --create %{_tmpfilesdir}/filecat-launch-guard.conf

%files
/opt/filecat
%{_bindir}/filecat
%{_datadir}/applications/filecat.desktop
%{_datadir}/metainfo/io.github.benny_cz.FileCat.metainfo.xml
%{_datadir}/icons/hicolor/256x256/apps/filecat.png

%files -n filecat-tui
/opt/filecat-tui
%{_bindir}/filecat-tui
%{_mandir}/man1/filecat-tui.1.gz

%files -n filecat-launch-guard
%{_tmpfilesdir}/filecat-launch-guard.conf
