"""The .NET that goes into the Linux and Mac packages."""
import json, re, subprocess

# .NET 10.0.12 does not start where only OpenSSL 4 is installed, such as Fedora 45; this version does.
OLDEST = "10.0.16"


def numbers(version):
    return [int(part) for part in version.split(".")]


def newest(known, target):
    """The newest version of the .NET that the app is built for. A build computer may have a later .NET as well."""
    found = [item["LatestRuntimeFrameworkVersion"] for item in known if item["Identity"] == "Microsoft.NETCore.App" and item.get("TargetFramework") == target]
    assert OLDEST.startswith(target.removeprefix("net") + "."), f"{OLDEST} is not a version of {target}"
    return max([*found, OLDEST], key=numbers)


def for_project(project):
    target = re.search(r"<TargetFramework>(.+?)</TargetFramework>", project.read_text(encoding="utf-8")).group(1)
    answer = subprocess.run(["dotnet", "msbuild", str(project), "-getItem:KnownFrameworkReference"], capture_output=True, text=True, check=True).stdout
    return newest(json.loads(answer)["Items"]["KnownFrameworkReference"], target)
