#!/usr/bin/env bash
set -euo pipefail
: "${1:?Usage: bash tests/LinuxAudio/live.sh /path/to/LinuxAudio.dll}"
exec dbus-run-session -- python3 - "$(realpath "$1")" <<'PY'
import array
import contextlib
import json
import math
import os
from pathlib import Path
import signal
import statistics
import subprocess
import sys
import tempfile
import time
import wave


@contextlib.contextmanager
def child(*args):
    process = subprocess.Popen(args, stdin=subprocess.DEVNULL)
    try:
        yield process
    finally:
        if process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=3)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=3)


def graph():
    result = subprocess.run(["pw-dump"], capture_output=True, timeout=3)
    return json.loads(result.stdout) if result.returncode == 0 else []


def wait_for(description, check, processes):
    deadline = time.monotonic() + 8
    objects = []
    while time.monotonic() < deadline:
        for process in processes:
            if process.poll() is not None:
                raise RuntimeError(f"{process.args[0]} exited ({process.returncode}) while waiting for "
                                   f"{description}. Links: {links(objects)}")
        objects = graph()
        if check(objects):
            return
        time.sleep(0.1)
    raise TimeoutError(f"{description}. Nodes: {list(node_names(objects).values())}; links: {links(objects)}")


def node_names(objects):
    return {entry["id"]: entry["info"]["props"].get("node.name", "")
            for entry in objects if entry["type"] == "PipeWire:Interface:Node"}


def links(objects):
    names = node_names(objects)
    return {(names.get(info["output-node-id"]), names.get(info["input-node-id"]))
            for entry in objects if entry["type"] == "PipeWire:Interface:Link"
            for info in [entry["info"]] if info["state"] in ("paused", "active")}


def recorded_channels(recording):
    with wave.open(str(recording), "rb") as wav:
        if (wav.getframerate(), wav.getnchannels(), wav.getsampwidth()) != (48000, 2, 2):
            raise ValueError(f"Unexpected recording format: {wav.getparams()}")
        samples = array.array("h", wav.readframes(wav.getnframes()))
    if sys.byteorder != "little":
        samples.byteswap()
    return samples[::2], samples[1::2]


def channel_levels(recording):
    levels = []
    for channel in recorded_channels(recording):
        window = 4800
        rms = [math.sqrt(sum(v * v for v in block) / window)
               for start in range(0, len(channel) - window + 1, window)
               for block in [channel[start:start + window]]]
        audible = [value for value in rms if value > 32]
        if len(audible) < 8:
            raise ValueError(f"Less than 0.8 s of tone in {recording.name}: {rms}")
        levels.append(statistics.median(audible))
    return levels


def record(directory, sink, filtered, source):
    recording = directory / (sink + ".wav")
    recorder = "proatmos-test-recorder"
    player = "proatmos-test-player"
    with child("pw-record", "--target", "0", "-P", json.dumps({"node.name": recorder}), "--format", "s16",
               "--rate", "48000", "--channels", "2", str(recording)) as capture:
        def monitor_ports(objects):
            names = node_names(objects)
            ports = {}
            for entry in objects:
                if entry["type"] != "PipeWire:Interface:Port":
                    continue
                info = entry["info"]
                props = info["props"]
                node = names.get(int(props["node.id"]))
                channel = props.get("audio.channel")
                if (node == sink and info["direction"] == "output" or
                        node == recorder and info["direction"] == "input") and channel in ("FL", "FR"):
                    ports[node, channel] = entry["id"]
            return ports
        wait_for(f"stereo ports for {sink}", lambda objects: len(monitor_ports(objects)) == 4, [capture])
        ports = monitor_ports(graph())
        for channel in ("FL", "FR"):
            subprocess.run(["pw-link", str(ports[sink, channel]), str(ports[recorder, channel])],
                           check=True, timeout=3)
        wait_for(f"monitor of {sink}", lambda objects: (sink, recorder) in links(objects), [capture])
        with child("pw-play", "--target", sink, "-P", json.dumps({"node.name": player}),
                   str(directory / source)) as playback:
            def correct_path(objects):
                edges = links(objects)
                if not filtered:
                    return (player, sink) in edges
                return (any(src == player and dst and dst.startswith("pro-atmos.input-")
                            for src, dst in edges)
                        and any(src and src.startswith("pro-atmos.output-") and dst == sink
                                for src, dst in edges))
            wait_for(f"playback links to {sink} (filtered={filtered})", correct_path, [capture, playback])
            if playback.wait(timeout=8) != 0:
                raise RuntimeError("pw-play failed")
        time.sleep(0.15)
    return recording


def check_impulses(recording, mode, filtered):
    left, right = recorded_channels(recording)
    peak = max(map(abs, left))
    pulses = []
    for i, sample in enumerate(left):
        if abs(sample) > max(100, 0.8 * peak) and (not pulses or i - pulses[-1] > 3000):
            pulses.append(i)
    if len(pulses) < 8:
        raise ValueError(f"{mode}: expected at least eight left-channel impulses, found {len(pulses)}")
    right_peak = statistics.median(max(map(abs, right[max(0, i - 48):i + 240]))
                                   for i in pulses[1:-1])
    right_tail = statistics.median(max(map(abs, right[i + 192:i + 720])) for i in pulses[1:-1])
    print(f"{mode}, {recording.stem}: L peak {peak}, R peak {right_peak:g}, R 4–15 ms {right_tail:g} (PCM16)")
    mixing = filtered and mode != "crossfeed-bypass"
    if mixing and right_peak <= 8 or not mixing and max(map(abs, right)) > 2:
        raise ValueError(f"{mode}: unexpected signal on the right ear")
    if filtered and mode == "crossfeed-bypass":
        measured = 20 * math.log10(peak / 24000)
        print(f"Crossfeed bypass, {recording.stem}: 20*log10({peak}/24000) = {measured:.3f} dB")
        if abs(measured + 2.7) > 0.05:
            raise ValueError("Crossfeed bypass changed the fixed -2.7 dB trim")
    if filtered and mode == "room" and right_tail <= 2:
        raise ValueError("Missing reflections in the 4–15 ms window of the binaural room")


def check_gain(directory, sink, baseline, expected):
    result = channel_levels(record(directory, sink, expected != 0, "tone.wav"))
    for channel, before, after in zip(("L", "R"), baseline, result):
        measured = 20 * math.log10(after / before)
        print(f"{sink} {channel}: 20*log10({after:.2f}/{before:.2f}) = {measured:.3f} dB")
        if abs(measured - expected) > 0.35:
            raise ValueError(f"{sink} {channel}: expected {expected} ± 0.35 dB")


def check_voicing(directory, fixture, sink):
    frequencies = (40, 80, 1400, 8000, 14000)
    window = 4800
    phase = [[point * math.tau * frequency / 48000 for point in range(window)] for frequency in frequencies]
    weights = [(list(map(math.sin, angle)), list(map(math.cos, angle))) for angle in phase]
    samples = array.array("h")
    for i in range(window):
        mono = sum(weights[j][0][i] for j in range(len(frequencies)))
        samples.extend((round(3000 * mono), round(-2300 * mono)))
    if sys.byteorder != "little":
        samples.byteswap()
    with wave.open(str(directory / "voicing.wav"), "wb") as wav:
        wav.setparams((2, 2, 48000, 0, "NONE", "not compressed"))
        wav.writeframes(samples.tobytes() * 20)

    def amplitudes(recording):
        channels = []
        for channel in recorded_channels(recording):
            per_frequency = [[] for _ in frequencies]
            for start in range(0, len(channel) - window + 1, window):
                block = channel[start:start + window]
                if sum(value * value for value in block) < 40000 * window:
                    continue
                for (sine, cosine), estimates in zip(weights, per_frequency):
                    estimates.append(math.hypot(sum(x * w for x, w in zip(block, sine)),
                                                sum(x * w for x, w in zip(block, cosine))))
            channels.append([statistics.median(estimates) for estimates in per_frequency])
        return channels

    baseline = amplitudes(record(directory, sink, False, "voicing.wav"))
    graph_config = directory / "voicing.conf"
    for strength in (0, 25, 50, 100):
        expected = json.loads(subprocess.check_output(
            ["dotnet", fixture, "--voicing-fixture", graph_config, sink, str(strength)], timeout=30
        ))
        with child("pipewire", "-c", str(graph_config)) as effect:
            wait_for("voicing filter", lambda objects: any(
                name.startswith("pro-atmos.input-") for name in node_names(objects).values()), [effect])
            measured = amplitudes(record(directory, sink, True, "voicing.wav"))
        for channel, before, after in zip(("L", "R"), baseline, measured):
            deltas = [20 * math.log10(a / b) for b, a in zip(before, after)]
            err = max(abs(a - b) for a, b in zip(deltas, expected))
            print(f"voicing {strength:3}% {channel}: maximum error at {frequencies} Hz is {err:.3f} dB")
            if err > 0.10:
                raise ValueError(f"Unexpected voicing at {strength}%, {channel}: {deltas}, expected {expected}")


def check(directory, fixture):
    os.environ.pop("PULSE_SERVER", None)
    for name in list(os.environ):
        if name.startswith(("PIPEWIRE_", "WIREPLUMBER_")):
            del os.environ[name]
    for variable, name in {"HOME": "home", "XDG_RUNTIME_DIR": "run", "XDG_CACHE_HOME": "cache",
                           "XDG_CONFIG_HOME": "config", "XDG_STATE_HOME": "state",
                           "XDG_DATA_HOME": "data"}.items():
        path = directory / name
        path.mkdir(mode=0o700)
        os.environ[variable] = str(path)
    os.environ["PIPEWIRE_RUNTIME_DIR"] = os.environ["XDG_RUNTIME_DIR"]
    os.environ["PIPEWIRE_REMOTE"] = "pipewire-0"
    config = directory / "config"
    wp = config / "wireplumber/wireplumber.conf.d"
    wp.mkdir(parents=True)
    (wp / "99-test.conf").write_text("""
        wireplumber.profiles = { main = {
            monitor.alsa = disabled monitor.alsa-midi = disabled monitor.bluez = disabled
            monitor.bluez-midi = disabled monitor.v4l2 = disabled monitor.libcamera = disabled
        } }
    """)
    sinks = ("proatmos-test-a", "proatmos-test-b")
    pw = config / "pipewire/pipewire.conf.d"
    pw.mkdir(parents=True)
    devices = [{"factory": "adapter", "args": {
        "factory.name": "support.null-audio-sink", "node.name": sink, "media.class": "Audio/Sink",
        "audio.position": ["FL", "FR"], "monitor.channel-volumes": False,
        "adapter.auto-port-config": {"mode": "dsp", "monitor": True, "position": "preserve"}
    }} for sink in sinks]
    (pw / "99-test.conf").write_text(json.dumps({"context.objects": devices}, indent=2))
    with wave.open(str(directory / "tone.wav"), "wb") as wav:
        wav.setparams((2, 2, 48000, 0, "NONE", "not compressed"))
        period = array.array("h", [round(amplitude * math.sin(2 * math.pi * n / 48))
                                   for n in range(48) for amplitude in (12000, 9000)])
        if sys.byteorder != "little":
            period.byteswap()
        wav.writeframes(period.tobytes() * 2000)
    with wave.open(str(directory / "left.wav"), "wb") as wav:
        wav.setparams((2, 2, 48000, 0, "NONE", "not compressed"))
        period = (24000).to_bytes(2, "little") + bytes(6000 * 4 - 2)
        wav.writeframes(period * 16)
    graph_config = directory / "graph.conf"
    subprocess.run(["dotnet", fixture, "--fixture", graph_config, sinks[0], "-6"], check=True, timeout=30)
    with child("pipewire") as server:
        wait_for("two isolated sinks", lambda objects: set(sinks) <= set(node_names(objects).values()), [server])
        with child("wireplumber") as session:
            wait_for("WirePlumber default metadata", lambda objects: any(
                item["type"] == "PipeWire:Interface:Metadata" and
                item.get("props", {}).get("metadata.name") == "default" for item in objects), [server, session])
            baseline = {sink: channel_levels(record(directory, sink, False, "tone.wav")) for sink in sinks}
            with child("pipewire", "-c", str(graph_config)) as effect:
                wait_for("product filter", lambda objects: any(
                    name.startswith("pro-atmos.input-") for name in node_names(objects).values()), [effect])
                for sink, expected in zip(sinks, (-6, 0)):
                    check_gain(directory, sink, baseline[sink], expected)
                sink, neighbor = sinks
                old_id = next(number for number, name in node_names(graph()).items() if name == sink)
                subprocess.run(["pw-cli", "destroy", str(old_id)], check=True, timeout=3)
                wait_for("selected sink removed", lambda objects: sink not in node_names(objects).values(), [effect])
                check_gain(directory, neighbor, baseline[neighbor], 0)
                restored = {**devices[0]["args"], "object.linger": True}
                subprocess.run(["pw-cli", "create-node", "adapter", json.dumps(restored)], check=True, timeout=3)
                wait_for("selected sink reconnected", lambda objects: sink in node_names(objects).values(), [effect])
                check_gain(directory, sink, baseline[sink], -6)
            for mode in ("room", "crossfeed", "crossfeed-bypass"):
                subprocess.run(["dotnet", fixture, "--fixture", graph_config, sinks[0], "0", mode],
                               check=True, timeout=30)
                with child("pipewire", "-c", str(graph_config)) as effect:
                    wait_for(mode, lambda objects: any(
                        name.startswith("pro-atmos.input-") for name in node_names(objects).values()), [effect])
                    for sink in sinks:
                        filtered = sink == sinks[0]
                        check_impulses(record(directory, sink, filtered, "left.wav"), mode, filtered)
            check_voicing(directory, fixture, sinks[0])


def interrupted(signum, frame):
    raise KeyboardInterrupt


signal.signal(signal.SIGTERM, interrupted)
with tempfile.TemporaryDirectory(prefix="pro-atmos-live-") as scratch:
    check(Path(scratch), sys.argv[1])
PY
