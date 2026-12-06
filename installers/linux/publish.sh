#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 2 ]]; then
    printf 'Usage: %s TARGET OUTPUT_DIRECTORY\n' "$0" >&2
    exit 2
fi

target=$1
mkdir -p "$2"
output=$(realpath "$2")
assets=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cd -- "$assets/../.."

. /etc/os-release
case "$target" in
    ubuntu-26.04|fedora-45) ;;
    *) printf 'Unsupported package target: %s\n' "$target" >&2; exit 2 ;;
esac
if [[ $(uname -m) != x86_64 || $target != "$ID-$VERSION_ID" ]]; then
    printf 'Use an x86-64 build environment running %s.\n' "$target" >&2
    exit 2
fi

export DOTNET_NOLOGO=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false
expected_sdk=$(python3 -c 'import json; print(json.load(open("global.json"))["sdk"]["version"])')
if [[ $(dotnet --version) != "$expected_sdk" ]]; then
    printf 'Expected .NET SDK %s.\n' "$expected_sdk" >&2
    exit 2
fi

app_project=ProAtmos.Desktop/ProAtmos.Desktop.csproj
version=$(dotnet msbuild "$app_project" -nologo -getProperty:Version)
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT

revision='unavailable (source archive)'
tree_state='unavailable'
if [[ -e .git ]]; then
    revision=$(git rev-parse --verify HEAD)
    tree_status=$(git status --porcelain=v1 --untracked-files=normal)
    tree_state='clean'
    if [[ -n "$tree_status" ]]; then
        tree_state='modified'
    fi
fi

record_sources() {
    find global.json LICENSE ProAtmos.Desktop ProAtmos.Core ProAtmos.Platform.Linux ProAtmos.Vst3 \
        ProAtmos/Direct/EqPresets scripts/licenses installers/linux \
        \( -name bin -o -name obj \) -prune -o -type f -print0 | LC_ALL=C sort -z | xargs -0 sha256sum
}

record_sources >"$stage/sources"
dotnet publish "$app_project" -c Release -p:DesktopHost=Linux -p:StandaloneDesktop=true \
    -p:RestoreLockedMode=true -p:ContinuousIntegrationBuild=true -o "$stage/application"
python3 ProAtmos.Vst3/prepare-vendors.py artifacts/vst3-dependencies
(
    cd ProAtmos.Vst3
    cmake --preset linux-x64
    cmake --build --preset linux-x64
    ctest --preset linux-x64
)
plugin=artifacts/vst3-linux-x64/VST3/Release/ProAtmos.vst3
record_sources >"$stage/current-sources"
if ! cmp -s "$stage/sources" "$stage/current-sources"; then
    printf 'Source files changed during the build. Publish again.\n' >&2
    exit 1
fi
if [[ -e .git && $(git rev-parse --verify HEAD) != "$revision" ]]; then
    printf 'Git revision changed during the build. Publish again.\n' >&2
    exit 1
fi
{
    printf 'Git revision: %s\nWorking tree: %s\n' "$revision" "$tree_state"
    printf '.NET SDK: %s\n' "$expected_sdk"
    cmake --version | sed -n '1p'
    c++ --version | sed -n '1p'
    git -C artifacts/vst3-dependencies/vst3sdk rev-parse HEAD | sed 's/^/Steinberg VST3 SDK: /'
    printf 'Build inputs (SHA-256):\n'
    cat "$stage/sources"
} >"$stage/application/BUILD-SOURCE.txt"
bash "$assets/build-package.sh" "$target" "$version" "$stage/application" "$output" "$plugin"
case "$target" in
    ubuntu-26.04) package="$output/pro-atmos_${version}_amd64.deb" ;;
    fedora-45) package="$output/pro-atmos-$version-1.fc45.x86_64.rpm" ;;
esac
bash "$assets/build-offline.sh" "$target" "$package" "$output"
(
    cd -- "$output"
    sha256sum "${package##*/}" >"${package##*/}.sha256"
)
