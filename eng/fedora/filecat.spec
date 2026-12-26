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
# The launch service of FileCat's Flatpak (eng/flatpak-bridge).
Source4:        filecat-account-bridge.py
Source5:        filecat-account-bridge.service
Source6:        filecat-account-bridge.socket
Source7:        filecat-launch-guard.conf
Source8:        filecat-flatpak-bridge.preset
Source9:        host-readme.txt
Source10:       LICENSE
BuildRequires:  systemd-rpm-macros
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
# Fonts for Chinese and for Hebrew. Suggested only: a recommendation would bring them to everybody.
Suggests:       google-noto-sans-cjk-vf-fonts
Suggests:       google-noto-sans-hebrew-vf-fonts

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

%package -n filecat-flatpak-bridge
Summary:        Launch locks for FileCat's Flatpak
BuildArch:      noarch
Requires:       python3 >= 3.10
Requires:       systemd >= 252
%{?systemd_requires}

%description -n filecat-flatpak-bridge
FileCat starts only while it holds a lock of the computer and one of the account. They keep two FileCats from
changing the same files at once, and a scan of a disk apart from running FileCats. FileCat's Flatpak cannot reach
them from its sandbox. This small service, which systemd starts with the first FileCat, hands them out. FileCat's
other packages do not need it.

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
install -D -m 0755 %{SOURCE4} %{buildroot}%{_libexecdir}/filecat/filecat-account-bridge.py
install -D -m 0644 %{SOURCE5} %{buildroot}%{_unitdir}/filecat-account-bridge.service
install -D -m 0644 %{SOURCE6} %{buildroot}%{_unitdir}/filecat-account-bridge.socket
install -D -m 0644 %{SOURCE7} %{buildroot}%{_datadir}/filecat-flatpak-bridge/filecat-launch-guard.conf
install -D -m 0644 %{SOURCE8} %{buildroot}%{_presetdir}/85-filecat-flatpak-bridge.preset
install -D -m 0644 %{SOURCE9} %{buildroot}%{_docdir}/filecat-flatpak-bridge/README
install -D -m 0644 %{SOURCE10} %{buildroot}%{_datadir}/licenses/filecat-flatpak-bridge/LICENSE
install -d -m 0755 %{buildroot}%{_bindir} %{buildroot}%{_mandir}/man1
ln -s ../../opt/filecat/FileCat %{buildroot}%{_bindir}/filecat
ln -s ../../opt/filecat-tui/filecat-tui %{buildroot}%{_bindir}/filecat-tui
ln -s ../../opt/filecat-tui/filecat-tui-admin %{buildroot}%{_bindir}/filecat-tui-admin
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

%post -n filecat-flatpak-bridge
%systemd_post filecat-account-bridge.socket
# A first installation: the preset has turned the socket on, unless the administrator's own presets say otherwise.
if [ $1 -eq 1 ] && [ -d /run/systemd/system ] && systemctl is-enabled --quiet filecat-account-bridge.socket; then
  systemctl start filecat-account-bridge.socket || :
fi

%preun -n filecat-flatpak-bridge
%systemd_preun filecat-account-bridge.socket filecat-account-bridge.service

%postun -n filecat-flatpak-bridge
%systemd_postun_with_restart filecat-account-bridge.socket

%files
/opt/filecat
%{_bindir}/filecat
%{_datadir}/applications/filecat.desktop
%{_datadir}/metainfo/io.github.benny_cz.FileCat.metainfo.xml
%{_datadir}/icons/hicolor/256x256/apps/filecat.png

%files -n filecat-tui
/opt/filecat-tui
%{_bindir}/filecat-tui
%{_bindir}/filecat-tui-admin
%{_mandir}/man1/filecat-tui.1.gz

%files -n filecat-launch-guard
%{_tmpfilesdir}/filecat-launch-guard.conf

%files -n filecat-flatpak-bridge
%{_libexecdir}/filecat
%{_unitdir}/filecat-account-bridge.service
%{_unitdir}/filecat-account-bridge.socket
%{_presetdir}/85-filecat-flatpak-bridge.preset
%{_datadir}/filecat-flatpak-bridge
%doc %{_docdir}/filecat-flatpak-bridge
%license %{_datadir}/licenses/filecat-flatpak-bridge
