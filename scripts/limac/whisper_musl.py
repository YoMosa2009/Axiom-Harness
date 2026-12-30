"""Whisper.net ships no engine for musl systems such as Alpine, so the musl package builds its own: whisper.cpp at the
commit that Whisper.net 1.9.1 uses (its release 1.8.5), in an Alpine container, for processors with and without AVX2.
Needs Docker.    python scripts/limac/whisper_musl.py FOLDER      puts the libraries where Whisper.net looks, for test runs"""
import hashlib, os, shutil, subprocess, sys
from pathlib import Path
from fetch import fetch

ROOT = Path(__file__).resolve().parents[2]
CACHE = ROOT / ".cache" / "whisper-musl"
# Whisper.net 1.9.1 (its commit 98278acc) takes whisper.cpp at f24588a272ae8e23280d9c220536437164e6ed28, the tag v1.8.5.
# The SHA-256 is the one Homebrew's formula for 1.8.5 gives for this address.
SOURCE = "https://github.com/ggml-org/whisper.cpp/archive/refs/tags/v1.8.5.tar.gz"
SHA256 = "cd702189cb5e608c8bc487f4b151db593c4455925b37cc06ef76b44861911db1"
IMAGE = "alpine:3.22"
LIBRARIES = ["libwhisper.so", "libggml-whisper.so", "libggml-base-whisper.so", "libggml-cpu-whisper.so"]
# Where Whisper.net looks on any Linux, musl too: the first needs AVX, AVX2 and FMA; the second is plain x86-64.
VARIANTS = {"runtimes/linux-x64": "ON", "runtimes/noavx/linux-x64": "OFF"}
# The names of the libraries as Whisper.net's own CMakeLists.txt gives them.
PROJECT = """cmake_minimum_required(VERSION 3.15)
project(whisper-for-axiom C CXX)
add_subdirectory(whisper.cpp)
foreach(part ggml ggml-base ggml-cpu)
  set_target_properties(${part} PROPERTIES OUTPUT_NAME ${part}-whisper)
endforeach()
"""
# Runs in the container. One thread pool of ggml's own (no libgomp), libraries without version numbers in their names
# (musl finds a library by its file name), and each finding the others beside itself.
BUILD = r"""set -e
apk add --no-cache build-base cmake linux-headers > /dev/null
mkdir /tmp/w && tar xzf /work/source.tar.gz -C /tmp/w && mv /tmp/w/whisper.cpp-* /tmp/w/whisper.cpp
cp /work/CMakeLists.txt /tmp/w/
for simd in ON OFF; do
  flags=
  for name in AVX AVX2 FMA F16C BMI2 SSE42; do flags="$flags -DGGML_$name=$simd"; done
  cmake -S /tmp/w -B /tmp/build-$simd -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON -DCMAKE_PLATFORM_NO_VERSIONED_SONAME=ON \
    -DCMAKE_BUILD_WITH_INSTALL_RPATH=ON '-DCMAKE_INSTALL_RPATH=$ORIGIN' -DGGML_NATIVE=OFF -DGGML_OPENMP=OFF -DGGML_CCACHE=OFF $flags > /tmp/cmake.txt
  cmake --build /tmp/build-$simd --target whisper -j "$(nproc)" > /tmp/make.txt || { tail -40 /tmp/make.txt; exit 1; }
  mkdir -p /work/out/$simd
  for library in %s; do
    cp "$(find /tmp/build-$simd -name $library | head -1)" /work/out/$simd/
    strip --strip-unneeded /work/out/$simd/$library
  done
done
chown -R "$OWNER" /work
""" % " ".join(LIBRARIES)


def build():
    if all((CACHE / "out" / simd / name).is_file() for simd in VARIANTS.values() for name in LIBRARIES):
        return
    if not shutil.which("docker") or not hasattr(os, "getuid"):
        raise SystemExit("the musl package builds its speech engine in an Alpine container: run this on Linux with Docker")
    CACHE.mkdir(parents=True, exist_ok=True)
    source = CACHE / "source.tar.gz"
    if not source.is_file():
        print("fetching whisper.cpp 1.8.5", flush=True)
        fetch(SOURCE, source)
    if hashlib.sha256(source.read_bytes()).hexdigest() != SHA256:
        source.unlink()
        raise SystemExit("the whisper.cpp source did not match its SHA-256 and was deleted; run again")
    (CACHE / "CMakeLists.txt").write_text(PROJECT, encoding="utf-8", newline="\n")
    shutil.rmtree(CACHE / "out", ignore_errors=True)
    print("building whisper.cpp in", IMAGE, flush=True)
    subprocess.run(["docker", "run", "--rm", "-e", f"OWNER={os.getuid()}:{os.getgid()}", "-v", f"{CACHE}:/work", IMAGE, "sh", "-c", BUILD], check=True)


def add(folder):
    """Puts both variants of the libraries in place under FOLDER."""
    build()
    size = 0
    for place, simd in VARIANTS.items():
        target = Path(folder) / place
        target.mkdir(parents=True, exist_ok=True)
        for name in LIBRARIES:
            data = (CACHE / "out" / simd / name).read_bytes()
            # A version number in a name that one asks of another would not be found on musl.
            if data[:4] != b"\x7fELF" or b"-whisper.so." in data:
                raise SystemExit(f"{name} is not as expected")
            (target / name).write_bytes(data)
            (target / name).chmod(0o755)
            size += len(data)
    print(f"  whisper.cpp for musl: {size / 1e6:.1f} MB in two variants", flush=True)


if __name__ == "__main__":
    add(sys.argv[1])
