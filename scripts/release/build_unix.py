"""The Mac and Linux files of one release, into .out/release:  build_unix.py VERSION PREVIOUS RUNTIME...
Runs in .github/workflows/release.yml; the Mac packages need a Mac, because only a Mac can make a disk image. PREVIOUS may
be empty. A system without a package in that release gets no small update package, and its copies download the full one.
GATEWAY and GITHUB_APP are values the Windows build gets too; with REQUIRE_BUILTINS=1 nothing is built without them."""
import json, os, shutil, subprocess, sys, tarfile, tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / ".out"
LIMAC = ROOT / "scripts" / "limac"


def run(*command):
    subprocess.run([str(part) for part in command], cwd=ROOT, check=True)


def fetch_previous(previous, runtime, work):
    """Unpacks the published package that the small update package starts from. False when there is none."""
    name = f"Axiom-v{previous}-{runtime}.tar.gz"
    if not previous or subprocess.run(["gh", "release", "download", f"v{previous}", "--repo", os.environ["RELEASES"], "--pattern", name, "--dir", str(work)]).returncode != 0:
        print(f"no {name}: {runtime} gets no small update package", flush=True)
        return False
    with tarfile.open(work / name) as package:
        package.extractall(OUT / "payload" / previous / runtime, filter="data")
    (work / name).unlink()
    return True


def build(version, previous, runtime, work, built_in):
    release = OUT / "release"
    has_base = fetch_previous(previous, runtime, work)
    run(sys.executable, LIMAC / "package.py", "--version", version, *(["--from", previous] if has_base else []), *built_in, runtime)
    package = OUT / f"Axiom-v{version}-{runtime}.tar.gz"
    if runtime.startswith("osx"):
        run("sh", LIMAC / "make-dmg.sh", package, release)
    else:
        run(sys.executable, LIMAC / "setup_file.py", package)
        (OUT / f"Yardcat-Setup-v{version}-{runtime}.run").rename(release / f"Yardcat-Setup-v{version}-{runtime}.run")
    package.rename(release / package.name)
    if has_base:
        small = OUT / f"Axiom-v{version}-{runtime}-delta-from-v{previous}.axdelta"
        small.rename(release / small.name)
    # Room for the next system.
    for folder in (OUT / "payload" / version / runtime, OUT / "payload" / (previous or version) / runtime, ROOT / ".cache" / "publish" / runtime):
        shutil.rmtree(folder, ignore_errors=True)


def main(version, previous, *runtimes):
    values = {name: os.environ.get(name, "").strip() for name in ("GATEWAY", "GITHUB_APP")}
    missing = [name for name, value in values.items() if not value]
    if missing and os.environ.get("REQUIRE_BUILTINS") == "1":
        raise SystemExit("missing: " + ", ".join(missing))
    (OUT / "release").mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as place:
        work, built_in = Path(place), []
        if values["GATEWAY"]:
            (work / "gateway.txt").write_text(values["GATEWAY"], encoding="utf-8")
            built_in += ["--gateway-file", work / "gateway.txt"]
        if values["GITHUB_APP"]:
            (work / "connectors.json").write_text(json.dumps({"GitHubClientId": values["GITHUB_APP"]}), encoding="utf-8")
            built_in += ["--connectors-file", work / "connectors.json"]
        for runtime in runtimes:
            build(version, previous, runtime, work, built_in)


if __name__ == "__main__":
    main(*sys.argv[1:])
