#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 3 ]]; then
    printf 'Usage: %s TARGET PACKAGE OUTPUT_DIRECTORY\n' "$0" >&2
    exit 2
fi

target=$1
package=$(realpath "$2")
mkdir -p "$3"
output=$(realpath "$3")
assets=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT

. /etc/os-release
if [[ $(uname -m) != x86_64 || $target != "$ID-$VERSION_ID" ]]; then
    printf 'Build the offline bundle on the matching x86-64 distribution (%s).\n' "$target" >&2
    exit 2
fi

install -d "$stage/bundle/packages"
bundle="$stage/bundle"
install -m 755 "$assets/install-offline.sh" "$bundle/install.sh"
printf '%s\n' "$target" >"$bundle/TARGET"

case "$target" in
    ubuntu-26.04)
        if [[ $(dpkg-deb -f "$package" Package) != pro-atmos || $(dpkg-deb -f "$package" Architecture) != amd64 ]]; then
            printf 'Expected the Pro-Atmos amd64 DEB.\n' >&2
            exit 2
        fi
        version=$(dpkg-deb -f "$package" Version)
        mkdir -p "$stage/cache/partial"
        touch "$stage/dpkg-status"
        apt-get --yes --download-only --no-install-recommends \
            -o "Dir::State::status=$stage/dpkg-status" \
            -o "Dir::Cache::archives=$stage/cache" \
            -o APT::Sandbox::User="$(id -un)" install "$package"
        for dependency in "$stage"/cache/*.deb; do
            install -m 644 "$dependency" "$bundle/packages/"
        done
        install -m 644 "$package" "$bundle/packages/"
        (
            cd -- "$bundle"
            apt-ftparchive packages packages >Packages
        )
        ;;
    fedora-45)
        if [[ $(rpm -qp --qf '%{NAME} %{ARCH}' "$package") != 'pro-atmos x86_64' ]]; then
            printf 'Expected the Pro-Atmos x86_64 RPM.\n' >&2
            exit 2
        fi
        version=$(rpm -qp --qf '%{VERSION}' "$package")
        install -d "$stage/installroot" "$stage/cache"
        dnf5 --assumeyes --installroot="$stage/installroot" --use-host-config --releasever=45 \
            --repo=fedora,updates --setopt="cachedir=$stage/cache" --setopt="system_cachedir=$stage/cache" \
            --setopt=keepcache=True --setopt=install_weak_deps=False --setopt=localpkg_gpgcheck=False \
            install --downloadonly "$package"
        while IFS= read -r -d '' dependency; do
            install -m 644 "$dependency" "$bundle/packages/"
        done < <(find "$stage/cache" "$stage/installroot" -name '*.rpm' -type f -print0)
        if ! compgen -G "$bundle/packages/*.rpm" >/dev/null; then
            printf 'DNF downloaded no dependencies.\n' >&2
            exit 1
        fi
        install -m 644 "$package" "$bundle/"
        printf '%s\n' "${package##*/}" >"$bundle/APP"
        createrepo_c "$bundle/packages"
        ;;
    *) printf 'Unsupported package target: %s\n' "$target" >&2; exit 2 ;;
esac

(
    cd -- "$bundle"
    find . -type f ! -name SHA256SUMS -print0 | LC_ALL=C sort -z | xargs -0 sha256sum >SHA256SUMS
    sha256sum --strict -c SHA256SUMS >/dev/null
)
archive="ProAtmos-$version-$target-x86_64-offline.tar.gz"
tar -C "$bundle" --sort=name --owner=0 --group=0 -czf "$stage/$archive" .
install -m 644 "$stage/$archive" "$output/.$archive.staged"
mv -f -- "$output/.$archive.staged" "$output/$archive"
(
    cd -- "$output"
    sha256sum "$archive" >"$archive.sha256"
)
