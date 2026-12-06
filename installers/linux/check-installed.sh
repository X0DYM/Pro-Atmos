#!/usr/bin/env bash
set -euo pipefail

bundle=$1
bash "$bundle/install.sh"
bash "$bundle/install.sh"
component=io.github.proatmos.ProAtmos
test -r "/usr/share/applications/$component.desktop"
test -r "/usr/share/metainfo/$component.metainfo.xml"
test -L /usr/lib/systemd/user/default.target.wants/pro-atmos-filter.service
for tool in pw-dump pw-cat pw-link; do
    command -v "$tool" >/dev/null
done
grep -q -F 'GenericName[zh_CN]=' "/usr/share/applications/$component.desktop"
grep -q -F 'xml:lang="zh-CN"' "/usr/share/metainfo/$component.metainfo.xml"
(
    cd /
    sed -n '/^Files (SHA-256):$/,$p' usr/lib/pro-atmos/BUILD-LINUX.txt | tail -n +2 | sha256sum --strict -c >/dev/null
)

. /etc/os-release
case "$ID" in
    ubuntu)
        vst_root=/usr/lib/vst3
        ;;
    fedora)
        vst_root=/usr/lib64/vst3
        ;;
    *) exit 2 ;;
esac

vst_bundle="$vst_root/ProAtmos.vst3/Contents"
test -r /usr/lib/pro-atmos/licenses/OFL-NotoSansSC.txt
test -s "$vst_bundle/Resources/fonts/NotoSansSC-Regular.otf"
test -r "$vst_bundle/Resources/fonts/font-picker.conf"
libraries=$(ldd "$vst_bundle/x86_64-linux/ProAtmos.so")
[[ $libraries == *libpangocairo-1.0.so* && $libraries != *'not found'* ]]

case "$ID" in
    ubuntu)
        dpkg-query -W -f='${db:Status-Status}\n' pro-atmos | grep -Fx installed
        apt-get --yes remove pro-atmos
        ;;
    fedora)
        rpm -q pro-atmos
        dnf5 --assumeyes --disable-repo='*' remove --no-autoremove pro-atmos
        ;;
esac

test ! -e /usr/bin/pro-atmos
test ! -e "/usr/share/applications/$component.desktop"
test ! -e "/usr/share/metainfo/$component.metainfo.xml"
test ! -L /usr/lib/systemd/user/default.target.wants/pro-atmos-filter.service
test ! -e "$vst_bundle"
