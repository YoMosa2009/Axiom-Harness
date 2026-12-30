"""Publishes one release for Windows, Mac and Linux together (.github/workflows/release.yml, job "publish"):
    python scripts/release/publish_all.py FOLDER VERSION COMMIT [--repo OWNER/NAME] [--check-only]
FOLDER holds every finished file and release-notes.md. Everything goes into a draft first, which nobody sees. Only when
the draft holds exactly these files, with the same sizes and SHA-256, is it published. So a release never lacks the file
that an installed copy looks for. Any existing release or draft of this version stops it; nothing is ever replaced."""
import argparse, hashlib, json, re, subprocess, sys
from pathlib import Path

SYSTEMS = ("win-x64", "osx-arm64", "osx-x64", "linux-x64", "linux-musl-x64")


def required(version):
    """What people download by hand, and what installed copies download by themselves."""
    names = {f"Axiom-v{version}-win-x64-clean.zip", f"Yardcat-Setup-v{version}-win-x64.exe"}
    for system in SYSTEMS[1:]:
        names |= {f"Axiom-v{version}-{system}.tar.gz", f"Yardcat-Setup-v{version}-{system}." + ("dmg" if system.startswith("osx") else "run")}
    return names


def is_small_update(name, version):
    """Windows copies know only names without a system in them; Mac and Linux copies only names with theirs."""
    return re.fullmatch(rf"Axiom-v{re.escape(version)}-(?:(?:{'|'.join(SYSTEMS[1:])})-)?delta-from-v\d+(?:\.\d+){{2,3}}\.axdelta", name) is not None


def files_to_publish(folder, version):
    files = {path.name: path for path in folder.iterdir() if path.name != "release-notes.md"}
    missing = sorted(required(version) - set(files))
    strange = sorted(name for name in set(files) - required(version) if not is_small_update(name, version))
    empty = sorted(name for name, path in files.items() if not path.is_file() or path.stat().st_size == 0)
    if missing or strange or empty:
        raise SystemExit("nothing published. Missing: %s. Not expected: %s. Empty: %s" % tuple(", ".join(names) or "none" for names in (missing, strange, empty)))
    return files


def sha256(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def gh(*arguments):
    done = subprocess.run(["gh", *arguments], capture_output=True, text=True, encoding="utf-8")
    if done.returncode != 0:
        raise SystemExit(f"gh {arguments[0]} {arguments[1]} failed: {done.stderr.strip()}")
    return done.stdout


def releases(repo, tag):
    """Drafts have no tag of their own yet, so they are only in the list."""
    return [release for release in json.loads(gh("api", f"repos/{repo}/releases?per_page=100")) if release["tag_name"] == tag]


def differences(files, release):
    there = {asset["name"]: (asset["size"], (asset.get("digest") or "").removeprefix("sha256:")) for asset in release["assets"] if asset["state"] == "uploaded"}
    here = {name: (path.stat().st_size, sha256(path)) for name, path in files.items()}
    return sorted(name for name in here.keys() | there.keys() if here.get(name) != there.get(name))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("version")
    parser.add_argument("commit")
    parser.add_argument("--repo", default="YoMosa2009/Axiom-Harness")
    parser.add_argument("--check-only", action="store_true")
    options = parser.parse_args()
    version, tag, notes = options.version, "v" + options.version, options.folder / "release-notes.md"
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise SystemExit("the version must be three numbers")
    if not notes.is_file() or not notes.read_text(encoding="utf-8").strip():
        raise SystemExit("release-notes.md is missing or empty")
    files = files_to_publish(options.folder, version)
    for name, path in sorted(files.items()):
        print(f"{sha256(path)}  {path.stat().st_size:>11}  {name}", flush=True)
    if options.check_only:
        print("complete; nothing published")
        return
    if releases(options.repo, tag):
        raise SystemExit(f"a release or draft {tag} exists already. Nothing was changed; look at it first")
    gh("release", "create", tag, "--repo", options.repo, "--target", options.commit, "--title", f"Yardcat V{version}", "--notes-file", str(notes), "--draft")
    gh("release", "upload", tag, *(str(path) for _, path in sorted(files.items())), "--repo", options.repo)
    found = releases(options.repo, tag)
    if len(found) != 1 or not found[0]["draft"]:
        raise SystemExit("the draft was not found again; nothing published")
    wrong = differences(files, found[0])
    if wrong:
        raise SystemExit("the draft differs from the built files and stays a draft: " + ", ".join(wrong))
    gh("release", "edit", tag, "--repo", options.repo, "--draft=false", "--latest")
    print(f"published {tag} with {len(files)} files")


if __name__ == "__main__":
    main()
