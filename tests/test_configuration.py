"""Content/configuration guards for T004-TC03/04 (not product-behavior TDD)."""
import fnmatch
import json
from pathlib import Path
import re
import subprocess
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]


class ConfigurationTests(unittest.TestCase):
    def test_TC03_sdk_projects_and_release_boundaries(self):
        self.assertEqual(json.loads((ROOT / "global.json").read_text())["sdk"]["version"], "11.0.100")
        workflows = ROOT / ".github/workflows"
        cli = (workflows / "release-cli.yml").read_text()
        core = (workflows / "release-core.yml").read_text()
        self.assertIn("tags: ['v*']", cli)
        self.assertIn("tags: ['core-v*']", core)
        self.assertFalse(fnmatch.fnmatch("core-v1.2.3", "v*"))
        self.assertFalse(fnmatch.fnmatch("v1.2.3", "core-v*"))
        self.assertIn("--latest=false", core)
        self.assertIn("--component core", core)
        self.assertIn("smoke-core.sh", core)
        self.assertIn("SHA256SUMS", cli)
        self.assertIn("SHA256SUMS", core)
        ci = (workflows / "ci.yml").read_text()
        for host in ("ubuntu-24.04", "windows-2025", "macos-15"):
            self.assertIn(host, ci)
        for command in ("dotnet build -c Release", "dotnet test -c Release --no-build", "smoke-core.sh", "dotnet csharpier check tests/PackageConsumer"):
            self.assertIn(command, ci)
        standalone = (workflows / "build-standalone.yml").read_text()
        self.assertEqual(re.findall(r"rid: (\S+)", standalone), ["linux-x64", "linux-arm64", "osx-x64", "osx-arm64", "win-x64", "win-arm64"])
        self.assertIn("src/Stroem.Cli", standalone)
        self.assertIn("release.py smoke", standalone)
        self.assertIn("upload-artifact", standalone)
        for path in workflows.glob("*.yml"):
            content = path.read_text()
            self.assertNotIn("Monta", content)
            self.assertNotIn("monta", content)
            self.assertNotIn("secrets.", content)
            self.assertNotIn("nuget push", content)
            self.assertIn("contents: read", content)
            if path.name in ("ci.yml", "build-standalone.yml"):
                self.assertNotIn("contents: write", content)
                self.assertNotIn("gh release", content)
        core_project = ET.parse(ROOT / "src/Stroem.Core/Stroem.Core.csproj").getroot()
        self.assertEqual(core_project.findall(".//ProjectReference"), [])
        self.assertEqual(core_project.findall(".//PackageReference"), [])
        profile = ET.parse(ROOT / "src/Stroem.Cli/Properties/PublishProfiles/Standalone.pubxml").getroot()
        self.assertEqual(profile.findtext(".//SelfContained"), "true")
        self.assertEqual(profile.findtext(".//PublishTrimmed"), "false")
        subprocess.run(["bash", "-n", str(ROOT / "scripts/smoke-core.sh")], check=True)

    def test_TC04_verified_docs_and_no_credential_tutorial(self):
        readme = (ROOT / "README.md").read_text()
        research = (ROOT / "stromligning-api-research-2.md").read_text()
        for text in (readme, research):
            self.assertIn("CC BY-NC 4.0", text)
            self.assertIn("MIT", text)
            self.assertIn("401", text)
            self.assertIn("unsupported", text)
            for obsolete in ("STROMLIGNING_API_KEY", "Authorization: Bearer", "bruger/opret", "bruger/api-noegler"):
                self.assertNotIn(obsolete, text)
        for path in ("/api/companies?region=DK1&lean=true", "/api/companies?region=DK1&lean=false", "/api/suppliers/find?postalCode=2100", "/api/suppliers/areas", "/api/prices/now?priceArea=DK1"):
            self.assertIn(path, research)
        for evidence in ("2026-12-18T09:26:42.450785Z", "2026-12-18T12:36:47.378248Z", "1 / 0 / 198", "15 / 14 / 493", "inclusive", "[start,end)"):
            self.assertIn(evidence, research)
        for example in ("companies search", "grid find --postal-code", "profile select", "prices range --from", "--database", "CopenhagenDays.Tomorrow()"):
            self.assertIn(example, readme)


if __name__ == "__main__":
    unittest.main()
