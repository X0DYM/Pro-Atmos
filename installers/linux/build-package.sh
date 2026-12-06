#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 4 || $# -gt 5 ]]; then
    printf 'Usage: %s TARGET VERSION PUBLISH_DIRECTORY OUTPUT_DIRECTORY [ProAtmos.vst3]\n' "$0" >&2
    exit 2
fi

target=$1
version=$2
payload=$(realpath "$3")
mkdir -p "$4"
output=$(realpath "$4")
assets=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
project=$(cd -- "$assets/../.." && pwd)
vst3=${5:-}
component=io.github.proatmos.ProAtmos
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT

if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    printf 'Invalid package version: %s\n' "$version" >&2
    exit 2
fi
if [[ ! -x "$payload/ProAtmos.Desktop" ]] ||
    ! readelf -h "$payload/ProAtmos.Desktop" | grep -q 'Advanced Micro Devices X86-64'; then
    printf 'The payload must contain an executable linux-x64 ProAtmos.Desktop apphost.\n' >&2
    exit 2
fi

case "$target" in
    ubuntu-26.04) vst_directory=usr/lib/vst3 ;;
    fedora-45) vst_directory=usr/lib64/vst3 ;;
    *) printf 'Unsupported package target: %s\n' "$target" >&2; exit 2 ;;
esac

root="$stage/root"
application="$root/usr/lib/pro-atmos"
user_units="$root/usr/lib/systemd/user"
install -d "$application" "$root/usr/bin" "$user_units/default.target.wants"
cp -a -- "$payload/." "$application/"
if [[ -n $vst3 ]]; then
    if [[ ! -f "$vst3/Contents/x86_64-linux/ProAtmos.so" ]]; then
        printf 'The supplied VST3 bundle is missing the x86_64 Linux plug-in.\n' >&2
        exit 2
    fi
    install -d "$root/$vst_directory"
    cp -a -- "$vst3" "$root/$vst_directory/ProAtmos.vst3"
fi
ln -s ../lib/pro-atmos/ProAtmos.Desktop "$root/usr/bin/pro-atmos"
install -m 755 "$assets/session-unit" "$application/session-unit"
install -m 644 "$assets/pro-atmos-filter.service" "$user_units/"
ln -s ../pro-atmos-filter.service "$user_units/default.target.wants/pro-atmos-filter.service"
install -D -m 644 "$project/LICENSE" "$root/usr/share/doc/pro-atmos/copyright"
install -D -m 644 "$project/scripts/licenses/OPRA.md" "$application/licenses/OPRA.md"
install -m 644 "$project/scripts/licenses/NAudio.txt" "$application/licenses/NAudio.txt"
install -D -m 644 "$assets/$component.desktop" "$root/usr/share/applications/$component.desktop"
install -D -m 644 "$assets/$component.svg" "$root/usr/share/icons/hicolor/scalable/apps/$component.svg"
install -d "$root/usr/share/metainfo"
release_date=$(date -u -d "@${SOURCE_DATE_EPOCH:-$(git -C "$project" log -1 --format=%ct 2>/dev/null || date +%s)}" +%F)
sed -e "s/@VERSION@/$version/g" -e "s/@RELEASE_DATE@/$release_date/g" \
    "$assets/$component.metainfo.xml" >"$root/usr/share/metainfo/$component.metainfo.xml"
desktop-file-validate "$root/usr/share/applications/$component.desktop"
appstreamcli validate --no-net --override=url-homepage-missing=info "$root/usr/share/metainfo/$component.metainfo.xml"

build="$application/BUILD-LINUX.txt"
{
    printf 'Target: %s x86_64\nVersion: %s\n' "$target" "$version"
    printf 'Source revision: %s\n' "$(git -C "$project" rev-parse HEAD 2>/dev/null || printf unavailable)"
    printf 'Files (SHA-256):\n'
    cd -- "$root"
    find usr -type f ! -path 'usr/lib/pro-atmos/BUILD-LINUX.txt' -print0 | LC_ALL=C sort -z | xargs -0 sha256sum
} >"$build"

case "$target" in
    ubuntu-26.04)
        install -d "$root/DEBIAN"
        size=$(du -sk "$root" | cut -f1)
        sed -e "s/@VERSION@/$version/g" -e "s/@SIZE@/$size/g" "$assets/ubuntu.control" >"$root/DEBIAN/control"
        cat >"$root/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -eu
if [ "$1" = configure ]; then
    /usr/lib/pro-atmos/session-unit daemon-reload
fi
EOF
        cat >"$root/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -eu
case "$1" in
    remove|deconfigure)
        /usr/lib/pro-atmos/session-unit stop 'pro-atmos-preview-*.service'
        /usr/lib/pro-atmos/session-unit stop pro-atmos-filter.service
        ;;
esac
EOF
        {
            printf '#!/bin/sh\nset -eu\ncase "$1" in remove|purge|disappear) ;; *) exit 0 ;; esac\nset -- daemon-reload\n'
            tail -n +3 "$assets/session-unit"
        } >"$root/DEBIAN/postrm"
        chmod 755 "$root/DEBIAN/postinst" "$root/DEBIAN/prerm" "$root/DEBIAN/postrm"
        package="$stage/pro-atmos_${version}_amd64.deb"
        dpkg-deb --root-owner-group --build "$root" "$package"
        dpkg-deb --info "$package"
        install -m 644 "$package" "$output/${package##*/}"
        ;;
    fedora-45)
        install -d "$stage/rpm/SOURCES"
        tar --sort=name --owner=0 --group=0 -C "$root" -cf "$stage/rpm/SOURCES/payload.tar" usr
        body="$stage/reload-active-sessions"
        tail -n +3 "$assets/session-unit" | sed 's/%/%%/g' >"$body"
        sed -e "/^@reload-active-sessions@/r $body" -e '/^@reload-active-sessions@/d' \
            "$assets/pro-atmos.spec" >"$stage/pro-atmos.spec"
        options=(--define "_topdir $stage/rpm" --define "app_version $version" --define 'dist .fc45'
            --define '_buildhost pro-atmos-release')
        [[ -z $vst3 ]] || options+=(--define 'vst3 1')
        rpmbuild -bb "${options[@]}" "$stage/pro-atmos.spec"
        package="$stage/rpm/RPMS/x86_64/pro-atmos-$version-1.fc45.x86_64.rpm"
        rpm -qip "$package"
        install -m 644 "$package" "$output/${package##*/}"
        ;;
esac
