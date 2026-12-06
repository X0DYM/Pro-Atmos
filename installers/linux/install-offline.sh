#!/usr/bin/env bash
set -euo pipefail

case ${LC_ALL:-${LC_MESSAGES:-${LANG:-C}}} in
    ru|ru_*|ru.*|ru@*) installer_language=1 ;;
    zh|zh.*|zh_CN*|zh_SG*|zh_Hans*|zh-Hans*) installer_language=2 ;;
    *) installer_language=0 ;;
esac

fail() {
    local status=$1
    shift
    local messages=("$1" "$2" "$3")
    shift 3
    printf '%s\n' "${messages[installer_language]//\%s/${1:-}}" >&2
    exit "$status"
}

if [[ $EUID != 0 ]]; then
    fail 2 'Run this installer as an administrator (sudo bash install.sh).' \
        'Запустите установщик с правами администратора (sudo bash install.sh).' \
        '请以管理员身份运行安装程序（sudo bash install.sh）。'
fi
if [[ $# -ne 0 ]]; then
    fail 2 'This installer takes no arguments.' \
        'Запустите установщик без аргументов.' \
        '请不要向安装程序传递参数。'
fi

bundle=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
if [[ -n $(find "$bundle" -type l -print -quit) ]]; then
    fail 1 'The offline bundle contains an unexpected symbolic link.' \
        'В автономном комплекте обнаружена неожиданная символическая ссылка.' \
        '离线安装包中存在意外的符号链接。'
fi
cp -a -- "$bundle/." "$stage/bundle"
cd -- "$stage/bundle"
if ! sha256sum --strict -c SHA256SUMS >/dev/null; then
    fail 1 'The offline bundle failed the integrity check.' \
        'Не удалось подтвердить целостность автономного комплекта.' \
        '离线安装包未通过完整性检查。'
fi
find . -type f ! -name SHA256SUMS -print0 | LC_ALL=C sort -z | xargs -0 sha256sum >"$stage/observed"
if [[ $(sha256sum < SHA256SUMS) != "$(sha256sum < "$stage/observed")" ]]; then
    fail 1 'The offline bundle does not match its catalog.' \
        'Содержимое автономного комплекта не совпадает с перечнем файлов.' \
        '离线安装包的内容与文件清单不符。'
fi

. /etc/os-release
target=$(cat TARGET)
if [[ $(uname -m) != x86_64 || $target != "$ID-$VERSION_ID" ]]; then
    fail 2 'This bundle requires %s x86-64.' \
        'Для этого комплекта требуется %s x86-64.' \
        '此安装包需要 %s x86-64。' "$target"
fi

case "$target" in
    ubuntu-26.04)
        printf 'deb [trusted=yes] file:%s/bundle ./\n' "$stage" >"$stage/offline.list"
        mkdir -p "$stage/lists/partial" "$stage/cache/partial"
        apt_options=(-o "Dir::Etc::sourcelist=$stage/offline.list" -o 'Dir::Etc::sourceparts=-'
            -o "Dir::State::lists=$stage/lists" -o "Dir::Cache::archives=$stage/cache"
            -o 'Acquire::Languages=none' -o 'APT::Sandbox::User=root')
        apt-get "${apt_options[@]}" update
        DEBIAN_FRONTEND=noninteractive apt-get "${apt_options[@]}" --yes --no-install-recommends --no-remove install pro-atmos
        dpkg-query -W -f='${db:Status-Status}\n' pro-atmos | grep -Fx installed
        ;;
    fedora-45)
        local_package=$(cat APP)
        if [[ ! $local_package =~ ^pro-atmos-[0-9.]+-1\.fc45\.x86_64\.rpm$ ]]; then
            fail 1 'The APP file contains an invalid Pro-Atmos RPM name.' \
                'В файле APP указано неверное имя пакета Pro-Atmos RPM.' \
                'APP 文件中的 Pro-Atmos RPM 文件名无效。'
        fi
        dnf5 --assumeyes --repofrompath="proatmos-offline,file://$stage/bundle/packages" \
            --repo=proatmos-offline --setopt=install_weak_deps=False \
            --setopt=localpkg_gpgcheck=False --setopt=proatmos-offline.gpgcheck=True \
            --setopt=proatmos-offline.repo_gpgcheck=False \
            --setopt=proatmos-offline.gpgkey=file:///usr/share/pki/rpm-gpg/RPM-GPG-KEY-fedora-45-primary \
            install --no-allow-downgrade "./$local_package"
        rpm -q pro-atmos
        ;;
    *) fail 2 'Unsupported package target %s.' \
        'Целевая система %s не поддерживается.' \
        '不支持目标系统 %s。' "$target" ;;
esac

test -x /usr/bin/pro-atmos
/usr/bin/pro-atmos --version
