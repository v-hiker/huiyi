"""Run the delivered DLL and Windows executable against synthetic WAVs only."""

import array
import ctypes
import math
from pathlib import Path
import random
import struct
import subprocess
import tempfile
import threading
import time
import wave

RATE = 16000
DELAYS = {"linear": 64, "full": 128}
HUIYI = Path(__file__).resolve().parents[2]
EXE = HUIYI / "artifacts" / "EchoAec" / "EchoAec.exe"
DLL = HUIYI / "artifacts" / "EchoAec" / "huiyi_aec.dll"
DEP = HUIYI / "artifacts" / "EchoDeps"
_DLL = None


def pcm(values):
    return array.array("h", (round(x) for x in values)).tobytes()


def write_wav(path, data, *, rate=RATE, channels=1):
    with wave.open(str(path), "wb") as wav:
        wav.setparams((channels, 2, rate, 0, "NONE", "not compressed"))
        wav.writeframes(data)


def invoke(directory, *args):
    return subprocess.run([EXE, directory, *args], text=True, capture_output=True, timeout=30)


def no_temp(directory):
    assert not list(directory.glob("clean-mic.wav.*.tmp")), directory


def dll_function():
    global _DLL
    if _DLL is None:
        library = ctypes.CDLL(str(DLL))
        call = library.huiyi_aec_process
        call.argtypes = [ctypes.c_int32, ctypes.POINTER(ctypes.c_int16), ctypes.POINTER(ctypes.c_int16),
                         ctypes.c_int32, ctypes.POINTER(ctypes.c_int16)]
        call.restype = ctypes.c_int32
        _DLL = call
    return _DLL


def run_dll(render, mic, mode=None):
    """Whole-track call to huiyi_aec.dll: equal-length input buffers, same-length output."""
    mode_id = 1 if mode == "full" else 0
    n = len(mic)
    assert n > 0 and len(render) == n
    r, m = array.array("h", render), array.array("h", mic)
    out = array.array("h", bytes(2 * n))
    pr = (ctypes.c_int16 * n).from_buffer(r)
    pm = (ctypes.c_int16 * n).from_buffer(m)
    po = (ctypes.c_int16 * n).from_buffer(out)
    status = dll_function()(mode_id, pr, pm, n, po)
    assert status == 0, f"huiyi_aec_process returned {status}"
    return out


def run_pair(directory, render, mic, mode=None):
    delay = DELAYS[mode or "linear"]
    directory.mkdir()
    write_wav(directory / "render.wav", pcm(render))
    write_wav(directory / "mic.wav", pcm(mic))
    args = ("--mode", mode) if mode else ()
    result = invoke(directory, *args)
    assert result.returncode == 0, result.stderr
    assert f"compensated_delay_samples={delay}" in result.stdout, result.stdout
    assert "WebRTC EchoCanceller3 (AEC3)" in result.stdout, result.stdout
    pad = (len(mic) + delay + 159) // 160 * 160 - len(mic)
    assert f"zero_pad_input_samples={pad} discard_output_tail_samples={pad-delay}" in result.stdout, result.stdout
    with wave.open(str(directory / "clean-mic.wav"), "rb") as wav:
        assert wav.getparams()[:4] == (1, 2, RATE, len(mic)), wav.getparams()
        out = array.array("h", wav.readframes(len(mic)))
        assert len(out) == len(mic)
    no_temp(directory)
    assert run_dll(render, mic, mode) == out, f"DLL output differs from EXE for {mode or 'linear'}"
    return out


def band_noise(n, seed, amplitude):
    random_source = random.Random(seed)
    slow = fast = 0.0
    samples = []
    for i in range(n):
        white = random_source.uniform(-1, 1)
        fast += 0.57 * (white - fast)
        slow += 0.12 * (white - slow)
        envelope = 0.64 + 0.26 * math.sin(2 * math.pi * 2.17 * i / RATE)
        samples.append(round(amplitude * envelope * (fast - slow)))
    return samples


def dot(x, y):
    return sum(a * b for a, b in zip(x, y, strict=True))


def fit(x, target):
    cross = dot(x, target)
    target_power = dot(target, target)
    return 20 * math.log10(cross / target_power), cross / math.sqrt(dot(x, x) * target_power)


def best_lag(render, echo, known_max):
    probe = list(range(known_max, known_max + 12011, 11))
    return max(range(known_max + 1), key=lambda lag: sum(render[i - lag] * echo[i] for i in probe))


def signal_checks(root):
    length = 9 * RATE + 37
    render = band_noise(length, 71, 14000)
    near = band_noise(length, 927, 12000)
    taps = [(960, 0.58), (1003, -0.14), (1079, 0.09)]
    echo = [round(sum(gain * render[i - lag] for lag, gain in taps if i >= lag)) for i in range(length)]
    lag = best_lag(render, echo, 1600)
    assert lag == taps[0][0], lag
    far = run_pair(root / "仅远端 (60 ms)", render, echo)
    steady = slice(3 * RATE, None)
    erle = 10 * math.log10(dot(echo[steady], echo[steady]) / dot(far[steady], far[steady]))
    assert erle >= 15, erle
    print(f"known acoustic delay: {lag} samples ({1000 * lag / RATE:.1f} ms); far-only ERLE: {erle:.2f} dB after 3 s")

    only_near = run_pair(root / "near only", [0] * length, near)
    gain, corr = fit(only_near, near)
    assert abs(gain) <= 0.5 and corr >= 0.99, (gain, corr)
    print(f"near-only: gain {gain:+.2f} dB, zero-lag correlation {corr:.5f}")

    # Let the filter learn the echo path, then keep both talkers active.
    dual = slice(4 * RATE, None)
    mic = echo[:dual.start] + [a + b for a, b in zip(echo[dual], near[dual], strict=True)]
    out = run_pair(root / "double talk", render, mic)
    explicit = run_pair(root / "double talk explicit linear", render, mic, "linear")
    assert out == explicit
    print("default and explicit linear modes match sample for sample")
    gain, corr = fit(out[dual], near[dual])
    before_error = [a - b for a, b in zip(mic[dual], near[dual], strict=True)]
    after_error = [a - b for a, b in zip(out[dual], near[dual], strict=True)]
    improvement = 10 * math.log10(dot(before_error, before_error) / dot(after_error, after_error))
    assert -4 <= gain <= 1 and corr >= 0.80 and improvement >= 6, (gain, corr, improvement)
    print(f"double talk: near gain {gain:+.2f} dB, correlation {corr:.5f}, error vs near alone improved {improvement:.2f} dB")

    full = run_pair(root / "double talk full", render, mic, "full")
    gain, corr = fit(full[dual], near[dual])
    error = [a - b for a, b in zip(full[dual], near[dual], strict=True)]
    improvement = 10 * math.log10(dot(before_error, before_error) / dot(error, error))
    assert full != out and -11 < gain < -7 and corr > 0.60, (gain, corr)
    print(f"full double talk: near gain {gain:+.2f} dB, correlation {corr:.5f}, error improvement {improvement:+.2f} dB")

    # Exercise the frame/flush boundary and validate actual alignment, not just WAV length.
    for mode in DELAYS:
        for n in (1, 32, 33, 96, 97, 159, 160, 161):
            marker = [0] * n
            marker[-1] = 8000
            result = run_pair(root / f"tail-{mode}-{n}", [0] * n, marker, mode)
            assert result[-1] >= 7900 and max((abs(x) for x in result[:-1]), default=0) < 100, (mode, n, result)
    print("both modes: last-sample marker retained at its original index across frame/flush boundaries")


def dll_checks():
    call = dll_function()
    n = 160
    render = array.array("h", [0] * n)
    mic = array.array("h", [0] * n)
    output = array.array("h", [1234] * n)
    pr = (ctypes.c_int16 * n).from_buffer(render)
    pm = (ctypes.c_int16 * n).from_buffer(mic)
    po = (ctypes.c_int16 * n).from_buffer(output)
    null = ctypes.cast(0, ctypes.POINTER(ctypes.c_int16))
    rejected = {
        "mode -1": (-1, pr, pm, n, po),
        "mode 2": (2, pr, pm, n, po),
        "null render": (1, null, pm, n, po),
        "null mic": (1, pr, null, n, po),
        "null clean": (1, pr, pm, n, null),
        "zero samples": (1, pr, pm, 0, po),
        "negative samples": (1, pr, pm, -1, po),
    }
    for label, arguments in rejected.items():
        assert call(*arguments) == 1, label
    assert all(sample == 1234 for sample in output), "rejected call modified the output buffer"
    assert call(0, pr, pm, n, po) == 0
    assert call(1, pr, pm, n, po) == 0

    length = 3 * RATE + 37
    render = band_noise(length, 31, 14000)
    mic = [0] * 960 + [round(0.6 * sample) for sample in render[:-960]]
    expected = run_dll(render, mic, "full")
    assert len(expected) == length
    results = [None] * 4
    errors = []

    def worker(index):
        try:
            results[index] = run_dll(render, mic, "full")
        except Exception as error:  # Surface thread failures on the main thread.
            errors.append(error)

    threads = [threading.Thread(target=worker, args=(index,)) for index in range(len(results))]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join()
    assert not errors, errors
    assert all(result == expected for result in results), "concurrent DLL calls differ from the sequential result"
    print("DLL rejects invalid modes, null buffers and non-positive lengths; four concurrent calls match sequential output")


def bad_input_checks(root):
    def rejected(name, prepare, reason):
        directory = root / name
        directory.mkdir()
        mic = directory / "mic.wav"
        render = directory / "render.wav"
        out = directory / "clean-mic.wav"
        write_wav(render, pcm([0] * 193))
        prepare(mic, out)
        original = out.read_bytes() if out.exists() else None
        result = invoke(directory)
        assert result.returncode == 1 and reason in result.stderr, result
        assert (out.read_bytes() if out.exists() else None) == original, name
        no_temp(directory)

    rejected("missing", lambda *_: None, "cannot open")
    rejected("wrong-rate", lambda mic, _: write_wav(mic, pcm([0] * 193), rate=8000), "16 kHz mono PCM16")
    rejected("stereo", lambda mic, _: write_wav(mic, pcm([0] * 386), channels=2), "16 kHz mono PCM16")
    rejected("length", lambda mic, _: write_wav(mic, pcm([0] * 192)), "same sample count")
    rejected("empty", lambda mic, _: write_wav(mic, b""), "empty data chunk")
    rejected("truncated", lambda mic, _: mic.write_bytes(b"RIFF" + struct.pack("<I", 512) + b"WAVE"), "RIFF/WAVE length")
    rejected("exists", lambda _, out: out.write_bytes(b"must not be overwritten"), "already exists")
    result = subprocess.run([EXE], text=True, capture_output=True, timeout=10)
    assert result.returncode == 2 and "Usage:" in result.stderr, result
    result = invoke(r"\\echoaec-test.invalid\not-local")
    assert result.returncode == 1 and "not a network or device path" in result.stderr, result
    print("abnormal inputs: missing, wrong rate, stereo, unequal lengths, empty, truncated, existing output, no arguments invalid mode and UNC path rejected")


def output_race(root):
    directory = root / "publish race"
    directory.mkdir()
    data = bytes(RATE * 2 * 120)
    render, mic = directory / "render.wav", directory / "mic.wav"
    write_wav(render, data)
    write_wav(mic, data)
    before = [path.read_bytes() for path in (render, mic)]
    output = directory / "clean-mic.wav"
    with subprocess.Popen([EXE, directory, "--mode", "full"], text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as child:
        # Wait until processing started, then simulate a competing producer of the final name.
        deadline = time.monotonic() + 10
        while not list(directory.glob("clean-mic.wav.*.tmp")) and child.poll() is None and time.monotonic() < deadline:
            time.sleep(0.002)
        with output.open("xb") as sentinel:
            sentinel.write(b"competing output")
        _, stderr = child.communicate(timeout=30)
    assert child.returncode == 1 and "cannot publish clean-mic.wav" in stderr, stderr
    assert output.read_bytes() == b"competing output"
    no_temp(directory)
    assert [path.read_bytes() for path in (render, mic)] == before
    print("late publish conflict: final file and both inputs unchanged; partial temporary WAV removed")


if __name__ == "__main__":
    DEP.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="selftest-", dir=DEP) as directory:
        root = Path(directory)
        signal_checks(root)
        print("EchoAec.exe and huiyi_aec.dll matched sample for sample in every synthetic scenario")
        dll_checks()
        bad_input_checks(root)
        output_race(root)
