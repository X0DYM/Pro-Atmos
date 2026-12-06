#!/usr/bin/env bash
set -euo pipefail
python3 - "${1:?Pass LinuxAudio.dll inside a disposable desktop session}" <<'PY'
import json
import os
from pathlib import Path
import subprocess
import sys
import time

def command(*args):
    return subprocess.run(args, check=True, text=True, capture_output=True, timeout=8).stdout

def nodes():
    return {
        entry["info"]["props"].get("node.name"): entry["id"]
        for entry in json.loads(command("pw-dump", "-N"))
        if entry.get("type") == "PipeWire:Interface:Node"
    }

config = Path(os.environ.get("XDG_CONFIG_HOME") or Path.home() / ".config") / "pro-atmos/filter-chain.conf"
sinks = ["proatmos-test-service-a", "proatmos-test-service-b"]
if config.exists() or set(sinks).intersection(nodes()):
    raise SystemExit("A clean disposable user and two unused test sinks are required.")
if command("systemctl", "--user", "show", "--property=LoadState", "--value", "pro-atmos-filter.service").strip() != "loaded":
    raise SystemExit("The installed Pro-Atmos filter user unit is required.")
try:
    for sink in sinks:
        props = {"factory.name": "support.null-audio-sink", "node.name": sink, "media.class": "Audio/Sink",
                 "audio.channels": 2, "audio.position": ["FL", "FR"], "audio.rate": 48000, "object.linger": True}
        command("pw-cli", "create-node", "adapter", json.dumps(props, indent=2))
    for _ in range(50):
        if set(sinks).issubset(nodes()):
            break
        time.sleep(0.1)
    subprocess.run(["dotnet", sys.argv[1], "--service", *sinks], check=True, timeout=60)
finally:
    for sink, node_id in nodes().items():
        if sink in sinks:
            command("pw-cli", "destroy", str(node_id))
PY
