"""Offline distribution helpers; only tag workflows perform publication."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
RIDS = ("linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64")
NOTICES = ROOT / "notices"
ASSETS = ROOT / "src/Stroem.Cli/obj/project.assets.json"


def version(tag, component="cli"):
    prefix = "core-v" if component == "core" else "v"
    number = r"(?:0|[1-9][0-9]*)"
    identifier = r"(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)"
    if not re.fullmatch(re.escape(prefix) + rf"{number}\.{number}\.{number}(?:-{identifier}(?:\.{identifier})*)?", tag):
        raise ValueError(f"Invalid {component} release tag: {tag}")
    return tag[len(prefix):]


def copy_notices(publish, tree, rid, assets):
    """Use published identities, never a hard-coded runtime version or network lookup."""
    deps = json.loads((publish / "stroem.deps.json").read_text(encoding="utf-8"))
    if not deps["runtimeTarget"]["name"].endswith("/" + rid):
        raise ValueError("Publish RID does not match archive RID")
    manifest = json.loads((NOTICES / "manifest.json").read_text(encoding="utf-8"))
    folders = json.loads(Path(assets).read_text(encoding="utf-8"))["packageFolders"]
    index = {}
    runtime_count = 0
    for identity, library in sorted(deps["libraries"].items()):
        if library["type"] == "project":
            continue  # Both repository assemblies are covered by the separate root MIT LICENSE.
        if library["type"] == "runtimepack":
            name, number = identity.removeprefix("runtimepack.").split("/")
            if name != f"Microsoft.NETCore.App.Runtime.{rid}":
                raise ValueError(f"Unreviewed runtime pack: {identity}")
            runtime_count += 1
            package = next((Path(p) / name.lower() / number for p in folders
                            if (Path(p) / name.lower() / number).is_dir()), None)
            if package is None:
                raise ValueError(f"Missing restored runtime notices: {identity}")
            identity = f"{name}/{number}"
            entry = {"notices": {}}
            sources = [(package / filename, filename,
                        {"source": f"https://api.nuget.org/v3-flatcontainer/{name.lower()}/{number}/{name.lower()}.{number}.nupkg#{filename}"})
                       for filename in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")]
        elif library["type"] == "package":
            if identity not in manifest["packages"]:
                raise ValueError(f"Unreviewed dependency notices: {identity}")
            entry = dict(manifest["packages"][identity])
            paths = entry.pop("notices")
            if not paths:
                raise ValueError(f"Missing dependency notices: {identity}")
            entry.update({"nugetSha512": library["sha512"], "notices": {}})
            sources = [(NOTICES / path, Path(path).name, manifest["files"][path]) for path in paths]
        else:
            raise ValueError(f"Unreviewed dependency type: {identity}")
        for source, filename, provenance in sources:
            content = source.read_bytes()  # A missing/empty/changed required notice must fail packaging.
            if not content.strip():
                raise ValueError(f"Empty required notice: {source}")
            digest = hashlib.sha256(content).hexdigest()
            if "sha256" in provenance and provenance["sha256"] != digest:
                raise ValueError(f"Changed required notice: {source}")
            destination = tree / "licenses" / identity / filename
            destination.parent.mkdir(parents=True, exist_ok=True)
            destination.write_bytes(content)
            entry["notices"][filename] = {**provenance, "sha256": digest}
        index[identity] = entry
    if runtime_count != 1:
        raise ValueError("Expected exactly one self-contained runtime pack")
    (tree / "licenses/PROVENANCE.json").write_text(json.dumps(index, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def package_cli(tag, rid, publish, output, assets=ASSETS):
    identity = version(tag)
    if rid not in RIDS:
        raise ValueError(f"Unsupported RID: {rid}")
    publish, output = Path(publish), Path(output)
    executable = "stroem.exe" if rid.startswith("win-") else "stroem"
    if not (publish / executable).is_file():
        raise ValueError(f"Missing {executable} in publish output")
    output.mkdir(parents=True, exist_ok=True)
    # Copy, never modify the caller's publish directory; include SQLite native assets.
    with tempfile.TemporaryDirectory(prefix="stroem-archive-") as temp:
        tree = Path(temp) / "content"
        shutil.copytree(publish, tree)
        for name in ("LICENSE", "README.md"):
            shutil.copyfile(ROOT / name, tree / name)
        copy_notices(publish, tree, rid, assets)
        archive = output / f"stroem-cli-{identity}-{rid}"
        if rid.startswith("win-"):
            archive = archive.with_name(archive.name + ".zip")
            with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as packed:
                for file in sorted(tree.rglob("*")):
                    if file.is_file():
                        packed.write(file, file.relative_to(tree).as_posix())
        else:
            archive = archive.with_name(archive.name + ".tar.gz")
            with tarfile.open(archive, "w:gz") as packed:
                for file in sorted(tree.iterdir()):
                    packed.add(file, arcname=file.name)
    return archive


def checksums(directory):
    directory = Path(directory)
    files = sorted(p for p in directory.iterdir() if p.is_file() and p.name != "SHA256SUMS")
    if not files:
        raise ValueError("No artifacts to checksum")
    lines = [f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}\n" for p in files]
    (directory / "SHA256SUMS").write_text("".join(lines), encoding="utf-8", newline="\n")


def smoke(executable):
    executable = str(Path(executable).resolve())
    with tempfile.TemporaryDirectory(prefix="stroem-smoke-") as temp:
        state = Path(temp).resolve()
        env = os.environ.copy()
        for name in ("HOME", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "XDG_DATA_HOME", "XDG_CONFIG_HOME"):
            env[name] = str(state)
        for name in ("HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy"):
            env[name] = "http://127.0.0.1:9"
        env["NO_PROXY"] = env["no_proxy"] = ""
        def run(*args):
            return subprocess.run([executable, *args], check=True, capture_output=True,
                                  text=True, timeout=30, cwd=state, env=env).stdout
        help_text = run("--help")
        if not all(word in help_text for word in ("stroem", "profile", "prices")):
            raise ValueError("Unexpected CLI help")
        result = json.loads(run("profile", "show", "--json", "--database", str(state / "state.db")))
        if (result.get("data") is not None or result.get("selection") is not None
                or not any("No provider/agreement selected" in w for w in result.get("warnings", []))
                or "stromligning.dk" not in result.get("attribution", "")):
            raise ValueError("Expected an attributed, empty local selection")
    print("Standalone help and isolated profile smoke passed")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    validate = commands.add_parser("version")
    validate.add_argument("tag")
    validate.add_argument("--component", choices=("cli", "core"), default="cli")
    package = commands.add_parser("package-cli")
    package.add_argument("--tag", required=True)
    package.add_argument("--rid", required=True, choices=RIDS)
    package.add_argument("--publish", required=True, type=Path)
    package.add_argument("--output", required=True, type=Path)
    checksum = commands.add_parser("checksums")
    checksum.add_argument("directory", type=Path)
    verify = commands.add_parser("smoke")
    verify.add_argument("executable", type=Path)
    args = parser.parse_args()
    if args.command == "version":
        print(version(args.tag, args.component))
    elif args.command == "package-cli":
        print(package_cli(args.tag, args.rid, args.publish, args.output))
    elif args.command == "checksums":
        checksums(args.directory)
    else:
        smoke(args.executable)


if __name__ == "__main__":
    main()
