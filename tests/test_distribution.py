"""Offline distribution behavior (T004-TC01/02/03/05). No releases or electricity API calls."""
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import platform
import shutil
from unittest.mock import patch
import sys
import tarfile
import tempfile
import unittest
import zipfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


class ReleaseTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("release", ROOT / "scripts/release.py")
        cls.release = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.release)

    def test_TC05_native_archive_preserves_dependency_notices(self):
        os_name = {"linux": "linux", "darwin": "osx", "win32": "win"}[sys.platform]
        arch = "arm64" if platform.machine().lower() in ("arm64", "aarch64") else "x64"
        rid = f"{os_name}-{arch}"
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            subprocess.run(["dotnet", "publish", str(ROOT / "src/Stroem.Cli"), "-c", "Release",
                            "-r", rid, "-p:PublishProfile=Standalone", "-o", str(root / "publish")], check=True)
            archive = self.release.package_cli("v0.1.0", rid, root / "publish", root / "output")
            if rid.startswith("win"):
                with zipfile.ZipFile(archive) as packed:
                    files = {name: packed.read(name) for name in packed.namelist()
                             if name == "LICENSE" or name.startswith("licenses/")}
            else:
                with tarfile.open(archive) as packed:
                    files = {m.name: packed.extractfile(m).read() for m in packed.getmembers()
                             if m.isfile() and (m.name == "LICENSE" or m.name.startswith("licenses/"))}
            runtime = f"licenses/Microsoft.NETCore.App.Runtime.{rid}/11.0.0/"
            self.assertIn(runtime + "LICENSE.TXT", files.keys())
            self.assertIn(b".NET Foundation and Contributors", files[runtime + "LICENSE.TXT"])
            self.assertIn(b"Permission is hereby granted", files[runtime + "LICENSE.TXT"])
            self.assertIn(b"License notice for Unicode data", files[runtime + "THIRD-PARTY-NOTICES.TXT"])
            self.assertIn(b"Intel Corporation", files[runtime + "THIRD-PARTY-NOTICES.TXT"])
            self.assertIn(b"Patrik Svensson", files["licenses/Spectre.Console/0.55.0/LICENSE.md"])
            self.assertIn(b"Apache License", files["licenses/SQLitePCLRaw.core/3.0.5/LICENSE.TXT"])
            self.assertIn(b"SourceGear", files["licenses/SQLitePCLRaw.core/3.0.5/NOTICE.TXT"])
            self.assertIn(b"Public Domain", files["licenses/SQLite/3.53.4/LICENSE.txt"])
            self.assertEqual(files["LICENSE"], (ROOT / "LICENSE").read_bytes())
            self.assertNotEqual(files["LICENSE"], files[runtime + "LICENSE.TXT"])
            index = json.loads(files["licenses/PROVENANCE.json"])
            self.assertIn(f"Microsoft.NETCore.App.Runtime.{rid}/11.0.0", index)
            self.assertIn("Microsoft.Data.Sqlite.Core/11.0.1", index)
            folders = json.loads(self.release.ASSETS.read_text())["packageFolders"]
            restored = next(Path(p) / f"microsoft.netcore.app.runtime.{rid}/11.0.0" for p in folders
                            if (Path(p) / f"microsoft.netcore.app.runtime.{rid}/11.0.0").is_dir())
            for filename in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
                self.assertEqual(files[runtime + filename], (restored / filename).read_bytes())
                self.assertEqual(index[f"Microsoft.NETCore.App.Runtime.{rid}/11.0.0"]["notices"][filename]["sha256"],
                                 hashlib.sha256(files[runtime + filename]).hexdigest())
            shutil.unpack_archive(archive, root / "extracted")
            subprocess.run([sys.executable, str(ROOT / "scripts/release.py"), "smoke",
                            str(root / "extracted" / ("stroem.exe" if rid.startswith("win") else "stroem"))], check=True)

    def test_TC03_version_boundaries(self):
        for component, tag in [("cli", "v1.2.3"), ("core", "core-v2.0.0-rc.1")]:
            self.assertEqual(self.release.version(tag, component), tag.removeprefix("core-").removeprefix("v"))
        for component, tag in [("cli", "core-v1.2.3"), ("core", "v1.2.3"), ("cli", "v../bad"), ("cli", "v01.2.3"), ("cli", "v1.2"), ("cli", "v1.2.3-01")]:
            with self.subTest(tag=tag), self.assertRaises(ValueError):
                self.release.version(tag, component)

    def notice_fixture(self, root, rid):
        """Minimal offline publish/cache; RID fixtures do not pretend to execute foreign binaries."""
        publish = root / "publish"
        publish.mkdir(parents=True)
        (publish / "stroem").write_text("binary")
        (publish / "stroem.exe").write_text("binary")
        (publish / "library.dll").write_text("dependency")
        runtime = f"Microsoft.NETCore.App.Runtime.{rid}/11.0.0"
        package = root / "cache" / runtime.lower()
        package.mkdir(parents=True)
        shutil.copyfile(ROOT / "notices/microsoft-sqlite/LICENSE.TXT", package / "LICENSE.TXT")
        (package / "THIRD-PARTY-NOTICES.TXT").write_text("Runtime notice propagation fixture, not distribution license terms.")
        manifest = json.loads((ROOT / "notices/manifest.json").read_text())
        libraries = {key: {"type": "package", "sha512": "fixture"} for key in manifest["packages"]}
        libraries["runtimepack." + runtime] = {"type": "runtimepack"}
        (publish / "stroem.deps.json").write_text(json.dumps({
            "runtimeTarget": {"name": f".NETCoreApp,Version=v11.0/{rid}"}, "libraries": libraries}))
        assets = root / "assets.json"
        assets.write_text(json.dumps({"packageFolders": {str(root / "cache"): {}}}))
        return publish, assets, package

    def test_TC05_all_rid_archive_notices_and_provenance(self):
        with tempfile.TemporaryDirectory() as temp:
            for rid in self.release.RIDS:
                with self.subTest(rid=rid):
                    root = Path(temp) / rid
                    publish, assets, runtime = self.notice_fixture(root, rid)
                    archive = self.release.package_cli("v1.2.3", rid, publish, root / "output", assets)
                    if rid.startswith("win"):
                        with zipfile.ZipFile(archive) as packed:
                            files = {name: packed.read(name) for name in packed.namelist()}
                    else:
                        with tarfile.open(archive) as packed:
                            files = {m.name: packed.extractfile(m).read() for m in packed.getmembers() if m.isfile()}
                    identity = f"Microsoft.NETCore.App.Runtime.{rid}/11.0.0"
                    for filename in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
                        self.assertEqual(files[f"licenses/{identity}/{filename}"], (runtime / filename).read_bytes())
                    provenance = json.loads(files["licenses/PROVENANCE.json"])
                    manifest = json.loads((ROOT / "notices/manifest.json").read_text())
                    self.assertEqual(set(provenance), {*manifest["packages"], identity})
                    for key, entry in manifest["packages"].items():
                        self.assertEqual(provenance[key]["copyright"], entry["copyright"])
                        for source in entry["notices"]:
                            filename = Path(source).name
                            data = files[f"licenses/{key}/{filename}"]
                            self.assertEqual(data, (ROOT / "notices" / source).read_bytes())
                            self.assertEqual(provenance[key]["notices"][filename]["sha256"], hashlib.sha256(data).hexdigest())
                    self.assertEqual(files["LICENSE"], (ROOT / "LICENSE").read_bytes())

    def test_TC07_autocrlf_checkout_preserves_notices_and_archives(self):
        # A separate Git repository/index tests real checkout conversion, not just attributes text.
        # No commits, index updates or configuration writes in the task repository.
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            repository, checkout = root / "repository", root / "checkout"
            repository.mkdir()
            checkout.mkdir()
            config = root / "gitconfig"
            config.write_text("")
            env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
            env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=str(config))
            paths = subprocess.check_output(
                ["git", "ls-files", "--cached", "--others", "--exclude-standard", "-z"], cwd=ROOT, env=env
            ).decode().split("\0")
            for name in filter(None, paths):
                destination = repository / name
                destination.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(ROOT / name, destination)
            # Unattributed control must convert, proving core.autocrlf actually takes effect.
            (repository / "checkout-control.txt").write_bytes(b"first\nsecond\n")
            subprocess.run(["git", "init", "--quiet", str(repository)], check=True, env=env)
            subprocess.run(["git", "-c", "core.autocrlf=false", "add", "--all"], cwd=repository, check=True, env=env)
            subprocess.run(["git", "-c", "core.autocrlf=true", "checkout-index", "--all",
                            "--prefix=" + checkout.as_posix() + "/"], cwd=repository, check=True, env=env)
            self.assertEqual((checkout / "checkout-control.txt").read_bytes(), b"first\r\nsecond\r\n")
            manifest = json.loads((checkout / "notices/manifest.json").read_text())
            mismatches = [name for name, info in manifest["files"].items()
                          if hashlib.sha256((checkout / "notices" / name).read_bytes()).hexdigest() != info["sha256"]]
            self.assertEqual(mismatches, [], "Fresh autocrlf=true checkout changed hashed notice bytes")
            self.assertEqual((checkout / "scripts/smoke-core.sh").read_bytes(), (ROOT / "scripts/smoke-core.sh").read_bytes())
            self.assertNotIn(b"\r\n", (checkout / "scripts/smoke-core.sh").read_bytes())
            # Run the existing six-RID archive/provenance checks against the freshly checked-out code/data.
            result = subprocess.run([sys.executable, "-B", "-m", "unittest", "discover", "-s", "tests",
                                     "-p", "test_distribution.py", "-k", "TC05_all_rid_archive_notices", "-v"],
                                    cwd=checkout, env=env, capture_output=True, text=True, timeout=60)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertIn("Ran 1 test", result.stderr)
            self.assertIn("OK", result.stderr)

    def test_TC06_normalized_notice_source_and_archive_provenance(self):
        transform = "trim trailing ASCII spaces per line; remove redundant final blank lines; retain one final LF"
        raw_hashes = {
            "sqlite/LICENSE.txt": "99464c3a88df7b708ce59e462cdcb85f72dfc9b1335b4fcc68be56131b634b95",
            "sqlitepclraw-core/NOTICE.TXT": "5a1ab2f670f86dd2f8d42e40a8459cc278ca6d5225a7e2a5fa3ea0184396a6d9",
            "sqlitepclraw-config/NOTICE.TXT": "5a1ab2f670f86dd2f8d42e40a8459cc278ca6d5225a7e2a5fa3ea0184396a6d9",
        }
        manifest = json.loads((ROOT / "notices/manifest.json").read_text())
        self.assertEqual({name for name, info in manifest["files"].items() if "normalization" in info}, set(raw_hashes))
        for name, raw_hash in raw_hashes.items():
            with self.subTest(source=name):
                info = manifest["files"][name]
                self.assertEqual(info["sourceSha256"], raw_hash)
                self.assertEqual(info["normalization"], transform)
                vendored = (ROOT / "notices" / name).read_bytes()
                # Reconstruct the previously captured raw source's exact whitespace,
                # not another license copy or an online dependency of the test.
                if name == "sqlite/LICENSE.txt":
                    raw = vendored + b"\n"
                    self.assertIn(b"SQLite is Public Domain", vendored)
                else:
                    raw = vendored.replace(b"// of the License at\n", b"// of the License at \n")
                    raw = raw.replace(b"//\n", b"// \n") + b"\n\n"
                    self.assertIn(b"Copyright \xc2\xa9 Microsoft Open Technologies, Inc.", vendored)
                    self.assertIn(b"SourceGear", vendored)
                self.assertEqual(hashlib.sha256(raw).hexdigest(), raw_hash)
                normalized = b"\n".join(line.rstrip(b" ") for line in raw.split(b"\n")).rstrip(b"\n") + b"\n"
                self.assertEqual(vendored, normalized)
                self.assertEqual(raw.translate(None, b" \t\r\n"), vendored.translate(None, b" \t\r\n"))
                self.assertEqual(hashlib.sha256(vendored).hexdigest(), info["sha256"])
                self.assertNotEqual(info["sha256"], info["sourceSha256"])
        with tempfile.TemporaryDirectory() as temp:
            for rid in ("linux-x64", "win-arm64"):
                root = Path(temp) / rid
                publish, assets, _ = self.notice_fixture(root, rid)
                archive = self.release.package_cli("v1.2.3", rid, publish, root / "output", assets)
                shutil.unpack_archive(archive, root / "extracted")
                packaged = root / "extracted/licenses"
                provenance = json.loads((packaged / "PROVENANCE.json").read_text())
                for identity, entry in manifest["packages"].items():
                    for source in entry["notices"]:
                        if source not in raw_hashes:
                            continue
                        name = Path(source).name
                        self.assertEqual(provenance[identity]["notices"][name], manifest["files"][source])
                        self.assertEqual((packaged / identity / name).read_bytes(), (ROOT / "notices" / source).read_bytes())

    def test_TC05_missing_empty_changed_or_unknown_notices_fail(self):
        for problem in ("missing-runtime-license", "missing-runtime-notices", "empty-runtime", "missing-dependency", "changed-dependency", "unknown-version", "missing-runtime-pack", "wrong-rid"):
            with self.subTest(problem=problem), tempfile.TemporaryDirectory() as temp:
                root = Path(temp)
                publish, assets, runtime = self.notice_fixture(root, "linux-x64")
                notices = root / "notices"
                shutil.copytree(ROOT / "notices", notices)
                if problem == "missing-runtime-license":
                    (runtime / "LICENSE.TXT").unlink()
                elif problem == "missing-runtime-notices":
                    (runtime / "THIRD-PARTY-NOTICES.TXT").unlink()
                elif problem == "empty-runtime":
                    (runtime / "LICENSE.TXT").write_text("")
                elif problem == "missing-dependency":
                    (notices / "spectre-cli/LICENSE.md").unlink()
                elif problem == "changed-dependency":
                    (notices / "spectre-cli/LICENSE.md").write_text("corrupted")
                else:
                    deps = json.loads((publish / "stroem.deps.json").read_text())
                    if problem == "unknown-version":
                        deps["libraries"]["Spectre.Console/99.0.0"] = {"type": "package"}
                    elif problem == "missing-runtime-pack":
                        del deps["libraries"]["runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/11.0.0"]
                    else:
                        deps["runtimeTarget"]["name"] = ".NETCoreApp,Version=v11.0/win-x64"
                    (publish / "stroem.deps.json").write_text(json.dumps(deps))
                with patch.object(self.release, "NOTICES", notices), self.assertRaises((ValueError, OSError)):
                    self.release.package_cli("v1.2.3", "linux-x64", publish, root / "output", assets)
                self.assertEqual(list((root / "output").glob("*.tar.gz")), [])

    def test_TC03_archives_and_checksums(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            for rid in ("linux-x64", "win-arm64"):
                publish, assets, _ = self.notice_fixture(root / rid, rid)
                output = root / rid / "output"
                archive = self.release.package_cli("v1.2.3", rid, publish, output, assets)
                self.assertIn(f"stroem-cli-1.2.3-{rid}", archive.name)
                if rid.startswith("win"):
                    with zipfile.ZipFile(archive) as packed:
                        names = packed.namelist()
                else:
                    with tarfile.open(archive) as packed:
                        names = packed.getnames()
                self.assertIn("library.dll", names)
                self.assertIn("LICENSE", names)
                self.assertIn("README.md", names)
                self.release.checksums(output)
                expected = hashlib.sha256(archive.read_bytes()).hexdigest()
                self.assertEqual((output / "SHA256SUMS").read_text(), f"{expected}  {archive.name}\n")
                self.release.checksums(output)  # must not hash SHA256SUMS itself
                self.assertEqual(len((output / "SHA256SUMS").read_text().splitlines()), 1)
            with self.assertRaises(ValueError):
                self.release.package_cli("v1.2.3", "bad-rid", publish, root / "bad")

    def test_TC02_smoke_checks_output_and_isolates_state(self):
        # Exercise the smoke orchestration without executing a platform-specific binary.
        calls = []
        def run(args, **kwargs):
            calls.append((args, kwargs))
            if "--help" in args:
                return subprocess.CompletedProcess(args, 0, stdout="USAGE stroem profile prices")
            database = Path(args[args.index("--database") + 1])
            self.assertFalse(database.exists())
            return subprocess.CompletedProcess(args, 0, stdout=json.dumps({
                "data": None, "selection": None, "warnings": ["No provider/agreement selected."],
                "attribution": "Strømligning https://stromligning.dk CC BY-NC 4.0"}))
        with patch.object(self.release.subprocess, "run", side_effect=run):
            self.release.smoke(Path("stroem"))
        self.assertEqual(len(calls), 2)
        self.assertFalse(Path(calls[1][0][-1]).exists())
        self.assertEqual(calls[1][1]["env"]["HTTP_PROXY"], "http://127.0.0.1:9")
        with patch.object(self.release.subprocess, "run", return_value=subprocess.CompletedProcess([], 0, stdout="wrong")):
            with self.assertRaises(ValueError):
                self.release.smoke(Path("stroem"))


class CoreSmokeTests(unittest.TestCase):
    def test_TC01_independent_consumer(self):
        with tempfile.TemporaryDirectory() as output:
            subprocess.run(["bash", str(ROOT / "scripts/smoke-core.sh"), "0.1.0-smoke", output], check=True, cwd=ROOT)
            with zipfile.ZipFile(Path(output) / "Stroem.Core.0.1.0-smoke.nupkg") as package:
                self.assertIn("README.md", package.namelist())
                self.assertIn("LICENSE", package.namelist())
                self.assertIn("lib/net11.0/Stroem.Core.xml", package.namelist())
                metadata = ET.fromstring(package.read("Stroem.Core.nuspec"))
                ns = {"n": metadata.tag.split("}")[0].removeprefix("{")}
                self.assertEqual(metadata.find(".//n:license", ns).text, "MIT")
                self.assertEqual(metadata.find(".//n:repository", ns).get("url"), "https://github.com/chrisahx/stroemligning-cli")
                self.assertEqual(metadata.findall(".//n:dependency", ns), [])
                self.assertEqual([n for n in package.namelist() if n.endswith(".dll")], ["lib/net11.0/Stroem.Core.dll"])


if __name__ == "__main__":
    unittest.main()
