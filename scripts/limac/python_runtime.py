"""The Python that the Linux and Mac packages bring, as the Windows app does with Python.Included: CPython with its standard
library only, from python-build-standalone (astral-sh), pinned by release and SHA-256.
    python scripts/limac/python_runtime.py FOLDER RUNTIME      puts FOLDER/python in place, for test runs"""
import fnmatch, hashlib, shutil, sys, tarfile, zlib
from pathlib import Path
from fetch import fetch

ROOT = Path(__file__).resolve().parents[2]
CACHE = ROOT / ".cache" / "python-runtime"
VERSION, RELEASE, COMMIT = "3.13.18", "20261215", "e71e6429170678ded6b7c5033cb9a71254df6260"  # COMMIT: the release's tag.
BUILDS = {  # from the release's SHA256SUMS
    "osx-arm64": ("aarch64-apple-darwin", "d48c41b0e03bb060c3a87e18b00e4b1947671fb0286fa6c9066e1637f40c82c8"),
    "osx-x64": ("x86_64-apple-darwin", "f42a1c210e73a27dcbecb5bafc0ef6733b5d9f2606c73fc714ecef3e3428cfc0"),
    "linux-x64": ("x86_64-unknown-linux-gnu", "ff74eb4cbfedf13968cb04545b4626bbcd1c05bf976f7dbaa625cb5143ef44b7"),
    "linux-musl-x64": ("x86_64-unknown-linux-musl", "f093e613b828749f8c2bfc7eee4196a0bb1f45604f505d98a48ebe1d4d536f1d"),
}
# The licences of CPython and of the libraries built into it, which the smaller archive does not hold: LICENSE.<name>.txt
# at COMMIT, each with the hash that git gives its content (SHA-1 over "blob <length>", a zero byte and the file).
LICENSES = {
    "bdb": "0601b45e01c6bda505d9d6697c77a28edf378722", "bzip2": "a5c4cdbc3f5e894f765d903f3c5939d7aa009615",
    "cpython": "1007a80520a7ff53a8dd5d8847bd4c0a34d46442", "expat": "ce9e5939291e45f9633f540efc6ae58a26c041ef",
    "libedit": "52c8707dc590da3ef3b8a487475e4fe0b191f976", "libffi": "acb2f7a07d7c5093f258ce7f6e8711fa63e68747",
    "liblzma": "2d7885199716b722b52832f73fa75285459b08ae", "libuuid": "ec87a77f17f3f9415bd05ae1fb21c6009765f8b1",
    "mpdecimal": "c7688a928cd5292e5c2a729431fab7b30fd44a05", "ncurses": "3a229753681327c4089d8fdaf9293658c7befe4a",
    "openssl-3": "49cc83d2ee29d13453188217f0e4edd70c7f842f", "sqlite": "68b36ebd1990e92998ca64a30af0a726357ebdea",
    "zlib": "b7a69d058e616651eae27b3f90c0b7fd36c099b2",
}
# Not needed to run code: the tests of Python, the editor, windows (tkinter and Tcl/Tk), pip, headers, static libraries.
# The embeddable Python of the Windows app has none of these either.
UNNEEDED = ["include", "share", "lib/pkgconfig", "lib/tcl*", "lib/tk*", "lib/itcl*", "lib/thread*", "lib/tix*", "lib/libtcl*", "lib/libtk*",
            "lib/python3.13/test", "lib/python3.13/idlelib", "lib/python3.13/tkinter", "lib/python3.13/turtledemo", "lib/python3.13/turtle.py",
            "lib/python3.13/ensurepip", "lib/python3.13/site-packages", "lib/python3.13/config-3.13*",
            "lib/python3.13/lib-dynload/_tkinter*", "lib/python3.13/lib-dynload/_test*", "lib/python3.13/lib-dynload/_ctypes_test*",
            "lib/python3.13/lib-dynload/xxlimited*"]


def wanted(name):
    """Whether this file of the archive, given below its "python" folder, goes into the package."""
    parts = name.split("/")
    if "__pycache__" in parts or name.endswith(".a") or (parts[0] == "bin" and name != "bin/python3.13"):
        return False
    return not any(len(parts) >= len(rule) and all(map(fnmatch.fnmatchcase, parts, rule)) for rule in (text.split("/") for text in UNNEEDED))


def download(url, path):
    if not path.is_file():
        print("fetching", path.name, flush=True)
        fetch(url, path)


def add(folder, runtime):
    """Puts FOLDER/python in place. Links are left out: an update package may hold none, and nothing kept needs one."""
    triple, sha256 = BUILDS[runtime]
    name = f"cpython-{VERSION}+{RELEASE}-{triple}-install_only_stripped.tar.gz"
    CACHE.mkdir(parents=True, exist_ok=True)
    download(f"https://github.com/astral-sh/python-build-standalone/releases/download/{RELEASE}/{name}", CACHE / name)
    with (CACHE / name).open("rb") as file:
        if hashlib.file_digest(file, "sha256").hexdigest() != sha256:
            (CACHE / name).unlink()
            raise SystemExit(f"{name} did not match its SHA-256 and was deleted; run again")

    target = Path(folder) / "python"
    shutil.rmtree(target, ignore_errors=True)
    count = size = packed = 0
    with tarfile.open(CACHE / name) as archive:
        for member in archive:
            parts = member.name.split("/")
            if not (member.isfile() or member.islnk()) or parts[0] != "python" or ".." in parts or not wanted("/".join(parts[1:])):
                continue
            data = archive.extractfile(member).read()
            path = target.joinpath(*parts[1:])
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
            path.chmod(0o755 if member.mode & 0o111 else 0o644)
            count, size, packed = count + 1, size + len(data), packed + len(zlib.compress(data, 6))
    for needed in ("bin/python3.13", "lib/python3.13/os.py"):
        if not (target / needed).is_file():
            raise SystemExit(f"{name} holds no file {needed}")

    (target / "licenses").mkdir()
    for license, blob in LICENSES.items():
        file = f"LICENSE.{license}.txt"
        cached = CACHE / f"{COMMIT[:8]}-{file}"
        download(f"https://raw.githubusercontent.com/astral-sh/python-build-standalone/{COMMIT}/{file}", cached)
        text = cached.read_bytes()
        if hashlib.sha1(b"blob %d\0" % len(text) + text).hexdigest() != blob:
            cached.unlink()
            raise SystemExit(f"{file} did not match its hash and was deleted; run again")
        (target / "licenses" / file).write_bytes(text)
    print(f"  Python {VERSION} for {runtime}: {count} files, {size / 1e6:.1f} MB, about {packed / 1e6:.1f} MB compressed", flush=True)


if __name__ == "__main__":
    add(sys.argv[1], sys.argv[2])
