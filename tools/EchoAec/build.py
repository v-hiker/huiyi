"""Build the x64 native DLL and the command-line wrapper with /MT; downloads, caches and objects live in EchoDeps."""

import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import zipfile

SOURCE = Path(__file__).resolve().parent
ARTIFACTS = SOURCE.parents[1] / "artifacts"
DEPS = ARTIFACTS / "EchoDeps"
OUTPUT = ARTIFACTS / "EchoAec"
DOWNLOADS = DEPS / "downloads"
APM = "webrtc-audio-processing-2.1"
MESON = "meson-1.9.2-py3-none-any.whl"
INPUTS = (
    (f"{APM}.tar.xz",
     f"https://www.freedesktop.org/software/pulseaudio/webrtc-audio-processing/{APM}.tar.xz",
     "ae9302824b2038d394f10213cab05312c564a038434269f11dbf68f511f9f9fe"),
    ("abseil-cpp-20240722.0.tar.gz",
     "https://github.com/abseil/abseil-cpp/releases/download/20240722.0/abseil-cpp-20240722.0.tar.gz",
     "f50e5ac311a81382da7fa75b97310e4b9006474f9560ac46f54a9967f07d4ae3"),
    ("abseil-cpp_20240722.0-3_patch.zip",
     "https://wrapdb.mesonbuild.com/v2/abseil-cpp_20240722.0-3/get_patch",
     "12dd8df1488a314c53e3751abd2750cf233b830651d168b6a9f15e7d0cf71f7b"),
    (MESON,
     f"https://files.pythonhosted.org/packages/d7/ab/115470e7c6dcce024e43e2e00986864c56e48c59554bb19f4b02ed72814c/{MESON}",
     "1a284dc1912929098a6462401af58dc49ae3f324e94814a38a8f1020cee07cba"),
)


def sha256(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def verified_download(name, url, expected, env):
    path = DOWNLOADS / name
    if not path.exists():
        temp = path.with_suffix(path.suffix + ".part")
        try:
            subprocess.run(["curl.exe", "-q", "-fLsS", "--max-time", "180", url, "-o", str(temp)],
                           cwd=DEPS, env=env, check=True)
            if sha256(temp) != expected:
                raise RuntimeError(f"SHA-256 mismatch for {name}")
            temp.replace(path)
        finally:
            temp.unlink(missing_ok=True)
    elif sha256(path) != expected:
        raise RuntimeError(f"SHA-256 mismatch: {path}. Remove the invalid file before retrying.")


def build():
    if sys.platform != "win32" or sys.version_info < (3, 12):
        raise RuntimeError("Run with Windows Python 3.12 or newer (3.14 tested).")
    env = os.environ.copy()
    for variable, folder in {
        "TMP": "tmp", "TEMP": "tmp", "MESON_HOME": "meson-home",
        "NUGET_PACKAGES": "nuget-packages", "NUGET_HTTP_CACHE_PATH": "nuget-http-cache",
        "NUGET_PLUGINS_CACHE_PATH": "nuget-plugins-cache", "NUGET_SCRATCH": "nuget-scratch",
    }.items():
        path = DEPS / folder
        path.mkdir(parents=True, exist_ok=True)
        env[variable] = str(path)
    DOWNLOADS.mkdir(parents=True, exist_ok=True)
    env["MESON_PACKAGE_CACHE_DIR"] = str(DOWNLOADS)
    env["PYTHONPATH"] = str(DEPS / "tools" / "meson")
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    env["PYTHONUTF8"] = "0"  # Read the localized MSVC output in its Windows code page.
    env["ECHO_PYTHON"] = sys.executable

    vswhere = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
    vs = subprocess.check_output([str(vswhere), "-latest", "-version", "[17.0,18.0)", "-products", "*",
                                  "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                                  "-property", "installationPath", "-utf8"], encoding="utf-8", cwd=DEPS).strip()
    vsdir = Path(vs)
    vcvars = vsdir / "VC" / "Auxiliary" / "Build" / "vcvars64.bat"
    ninja = vsdir / "Common7" / "IDE" / "CommonExtensions" / "Microsoft" / "CMake" / "Ninja" / "ninja.exe"
    if not vs or not vcvars.is_file() or not ninja.is_file():
        raise RuntimeError("An existing Visual Studio 2022 x64 C++ toolchain and its bundled Ninja are required.")
    env["ECHO_VCVARS"] = str(vcvars)
    env["PATH"] = str(ninja.parent) + os.pathsep + env["PATH"]

    for name, url, digest in INPUTS:
        verified_download(name, url, digest, env)
    with zipfile.ZipFile(DOWNLOADS / MESON) as wheel:
        wheel.extractall(DEPS / "tools" / "meson")

    src_root = DEPS / "src"
    src = src_root / APM
    # Recover the release files from the pinned archive, then add only the local target.
    with tarfile.open(DOWNLOADS / f"{APM}.tar.xz") as archive:
        archive.extractall(src_root, filter="data")
    # Upstream marks its static libraries with WEBRTC_ENABLE_SYMBOL_EXPORT, which makes every
    # RTC_EXPORT class __declspec(dllexport) inside our DLL. rtc_export.h says RTC_EXPORT expands
    # to nothing for a static build; drop the two defines so the DLL exports only huiyi_aec_process.
    upstream_meson = src / "meson.build"
    text = upstream_meson.read_text(encoding="utf-8")
    exports = "  '-DWEBRTC_LIBRARY_IMPL',\n  '-DWEBRTC_ENABLE_SYMBOL_EXPORT',\n"
    if exports not in text:
        raise RuntimeError("Unexpected upstream meson.build: symbol export flags not found")
    upstream_meson.write_text(text.replace(exports, "", 1), encoding="utf-8")
    example = src / "examples"
    local = example / "echo-aec-local"
    local.mkdir(exist_ok=True)
    for name in ("Aec3.h", "Aec3.cpp", "EchoCore.h", "EchoCore.cpp", "EchoDll.cpp", "huiyi_aec.def", "Main.cpp",
                 "meson.build"):
        shutil.copyfile(SOURCE / name, local / name)
    with (example / "meson.build").open("a", encoding="utf-8") as meson:
        meson.write("\nsubdir('echo-aec-local')\n")

    native_build = DEPS / "upstream-build"
    setup = " --reconfigure" if (native_build / "meson-private" / "coredata.dat").exists() else ""
    targets = ("examples/echo-aec-local/EchoAec.exe", "examples/echo-aec-local/huiyi_aec.dll")
    batch = DEPS / "build-msvc.cmd"
    batch.write_text(
        '@echo off\n'
        'setlocal\n'
        'call "%ECHO_VCVARS%" || exit /b 1\n'
        '"%ECHO_PYTHON%" -B -m mesonbuild.mesonmain setup' + setup +
        f' "%~dp0upstream-build" "%~dp0src\\{APM}" --buildtype=release --default-library=static '
        '-Db_vscrt=mt -Dcpp_std=c++20 -Dabseil-cpp:cpp_std=c++20 '
        '--wrap-mode=nodownload --force-fallback-for=abseil-cpp || exit /b 1\n'
        f'ninja -C "%~dp0upstream-build" -j 8 {" ".join(targets)} || exit /b 1\n'
        f'dumpbin /headers /dependents "%~dp0upstream-build\\examples\\echo-aec-local\\EchoAec.exe" > "%~dp0pe-inspection.txt" || exit /b 1\n'
        f'dumpbin /headers /dependents "%~dp0upstream-build\\examples\\echo-aec-local\\huiyi_aec.dll" >> "%~dp0pe-inspection.txt" || exit /b 1\n',
        encoding="ascii",
    )
    log_path = DEPS / "build.log"
    print(f"Build log: {log_path}", flush=True)
    with log_path.open("wb") as log:
        subprocess.run([os.environ["COMSPEC"], "/d", "/c", batch.name], cwd=DEPS, env=env,
                       stdout=log, stderr=subprocess.STDOUT, check=True)

    OUTPUT.mkdir(parents=True, exist_ok=True)
    for name in ("EchoAec.exe", "huiyi_aec.dll"):
        binary = OUTPUT / name
        shutil.copyfile(native_build / "examples" / "echo-aec-local" / name, binary)
        print(binary)


if __name__ == "__main__":
    build()
