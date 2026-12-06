%global debug_package %{nil}
%global _build_id_links none
%global source_date_epoch_from_changelog 0
%global __os_install_post %{nil}
%global __provides_exclude_from ^/usr/lib(64)?/(pro-atmos|vst3)/.*$
%global __requires_exclude_from ^/usr/lib(64)?/(pro-atmos|vst3)/.*$

Name: pro-atmos
Version: %{app_version}
Release: 1%{?dist}
Summary: System equalizer and spatial sound for headphones
Summary(ru): Системный эквалайзер и пространственный звук для наушников
Summary(zh_CN): 系统均衡器和耳机空间音频
License: GPL-3.0-or-later
Source0: payload.tar
ExclusiveArch: x86_64
Requires: pipewire
Requires: pipewire-utils
Requires: pipewire-pulseaudio
Requires: pipewire-alsa
Requires: wireplumber >= 0.5.13
Requires: bluez
Requires: libX11
Requires: libICE
Requires: libSM
Requires: libXi
Requires: libXrandr
Requires: libXcursor
Requires: xorg-x11-server-Xwayland
Requires: zenity
Requires: fontconfig
Requires: freetype
Requires: pango
Requires: cairo
Requires: mesa-libGL
Requires: libva
Requires: libgcc
Requires: libstdc++
Requires: glibc
Requires: libicu
Requires: openssl-libs
Requires: krb5-libs
Requires: libbrotli
Requires: opus
Requires: zlib-ng-compat
Requires: ca-certificates
Requires: tzdata
Requires: systemd
Requires: util-linux

%description
Select an audio output and apply parametric EQ, headphone correction
or virtual rooms to media played through PipeWire.

%description -l ru
Выберите выход и настройте параметрический эквалайзер, коррекцию наушников
или виртуальную комнату для воспроизведения через PipeWire.

%description -l zh_CN
为通过 PipeWire 播放的音频选择输出设备，并应用参数均衡器、耳机频响校正或虚拟房间。

%install
mkdir -p "%{buildroot}"
tar -xf "%{SOURCE0}" -C "%{buildroot}"

%post
/usr/lib/pro-atmos/session-unit daemon-reload || :

%preun
if [ "$1" -eq 0 ]; then
    /usr/lib/pro-atmos/session-unit stop 'pro-atmos-preview-*.service' || :
    /usr/lib/pro-atmos/session-unit stop pro-atmos-filter.service || :
fi

%postun
if [ "$1" -eq 0 ]; then
    set -- daemon-reload
@reload-active-sessions@
fi

%files
%license /usr/share/doc/pro-atmos/copyright
/usr/bin/pro-atmos
/usr/lib/pro-atmos
%{?vst3:/usr/lib64/vst3/ProAtmos.vst3}
/usr/lib/systemd/user/pro-atmos-filter.service
/usr/lib/systemd/user/default.target.wants/pro-atmos-filter.service
/usr/share/applications/io.github.proatmos.ProAtmos.desktop
/usr/share/icons/hicolor/scalable/apps/io.github.proatmos.ProAtmos.svg
/usr/share/metainfo/io.github.proatmos.ProAtmos.metainfo.xml
