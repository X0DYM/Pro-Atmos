import argparse
import hashlib
import pathlib
import subprocess
import urllib.request

SDK_VERSION = "v3.8.1_build_84"
SDK_COMMIT = "3cdf9ca5d1f5b1b21e0a86832aa4abe55607bd96"
SDK_REPO = "https://github.com/steinbergmedia/vst3sdk.git"
JSON_URL = "https://raw.githubusercontent.com/nlohmann/json/v3.12.0/single_include/nlohmann/json.hpp"
JSON_DIGEST = "aaf127c04cb31c406e5b04a63f1ae89369fccde6d8fa7cdda1ed4f32dfc5de63"
JSON_LICENSE_URL = "https://raw.githubusercontent.com/nlohmann/json/v3.12.0/LICENSE.MIT"
JSON_LICENSE_DIGEST = "46a65cffd1ea955132d95a8dd921640714a8d6b537d2e4e482d31145ae95b603"


def git(executable, *args):
    return subprocess.check_output([executable, *map(str, args)], text=True).strip()


def verified_file(path, url, digest, offline):
    if not path.exists() and not offline:
        with urllib.request.urlopen(url, timeout=30) as response:
            data = response.read(2_000_000)
        if hashlib.sha256(data).hexdigest() != digest:
            raise SystemExit(f"Download digest mismatch for {path.name}")
        temporary = path.with_suffix(".tmp")
        temporary.write_bytes(data)
        temporary.replace(path)
    if not path.exists() or hashlib.sha256(path.read_bytes()).hexdigest() != digest:
        raise SystemExit(f"Missing or unverified vendor file: {path}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("destination", type=pathlib.Path)
    parser.add_argument("--git", default="git")
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    root = args.destination.resolve()
    root.mkdir(parents=True, exist_ok=True)
    sdk = root / "vst3sdk"
    if not sdk.exists() and not args.offline:
        git(args.git, "clone", "--branch", SDK_VERSION, "--depth", 1, SDK_REPO, sdk)
    if git(args.git, "-C", sdk, "rev-parse", "HEAD") != SDK_COMMIT:
        raise SystemExit("VST 3 SDK revision mismatch")
    if not args.offline:
        git(args.git, "-C", sdk, "submodule", "update", "--init", "--recursive", "--depth", 1)
    statuses = git(args.git, "-C", sdk, "submodule", "status", "--recursive")
    if not statuses or any(line.lstrip().startswith(("-", "+", "U")) for line in statuses.splitlines()):
        raise SystemExit("VST 3 SDK submodule revision mismatch")
    if git(args.git, "-C", sdk, "status", "--short", "--ignore-submodules=none"):
        raise SystemExit("VST 3 SDK contains local changes")

    json = root / "nlohmann"
    json.mkdir(exist_ok=True)
    verified_file(json / "json.hpp", JSON_URL, JSON_DIGEST, args.offline)
    verified_file(json / "LICENSE.MIT", JSON_LICENSE_URL, JSON_LICENSE_DIGEST, args.offline)


if __name__ == "__main__":
    main()
