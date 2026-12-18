"""Package integrity fixtures contain dummy binaries and are never executed."""

import importlib.util
import json
import tempfile
import unittest
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path
from unittest.mock import patch

import publish_main_release as release

SPEC = importlib.util.spec_from_file_location(
    "tern_package_fixture",
    Path(__file__).resolve().parents[2] / "tools/package_release.py",
)
package = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(package)


class RuntimeInventoryTests(unittest.TestCase):
    def test_desktop_runtime_pin_and_upstream_notices_match_inventory(self):
        root = Path(__file__).resolve().parents[2]
        inventory = json.loads((root / "licenses/dependency-inventory.json").read_text())
        runtime = inventory["runtime"]
        desktop = ET.parse(root / "src/Tern.Desktop/Tern.Desktop.csproj")
        self.assertEqual(desktop.find(".//FrameworkReference[@Update='Microsoft.NETCore.App']").get("RuntimeFrameworkVersion"), runtime["version"])
        self.assertEqual(runtime["id"], "Microsoft.NETCore.App.Runtime.win-x64")
        self.assertEqual(len(runtime["notices"]), 2)
        for notice in runtime["notices"]:
            path = root / notice["path"]
            self.assertEqual(path.parent.name, runtime["version"])
            self.assertEqual(package.sha256(path), notice["sha256"])


class PackageTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.source = self.root / "source"
        self.source.mkdir()
        self.publish = self.root / "publish"
        self.publish.mkdir()
        for name in package.REQUIRED:
            (self.publish / name).write_bytes(b"dummy fixture; never executed")
        (self.publish / "Tern.deps.json").write_text('{"libraries":{"Tern/1.0.0":{"type":"project"}}}')
        (self.publish / "Tern.runtimeconfig.json").write_text(
            json.dumps(
                {
                    "runtimeOptions": {
                        "includedFrameworks": [
                            {"name": "Microsoft.NETCore.App", "version": "10.0.13"}
                        ]
                    }
                }
            )
        )
        for name in (
            "LICENSE",
            "THIRD-PARTY-NOTICES.md",
            "documentation.md",
            "CONTRIBUTING.md",
            "SECURITY.md",
            "REPOSITORY_STANDARDS.md",
            "CHANGELOG.md",
        ):
            (self.source / name).write_text("Fixture document\n")
        (self.source / "docs").mkdir()
        (self.source / "docs/guide.md").write_text("# Guide\n")
        captures = self.source / "docs/review/oct29/after"
        captures.mkdir(parents=True)
        (captures / "machine-specific.json").write_text('{"capture":"generated"}')
        (self.source / "docs/review/oct29/maintained.md").write_text(
            "# Maintained review\n"
        )
        (self.source / "licenses").mkdir()
        (self.source / "licenses/upstream.md").write_text(
            "[Upstream local source](missing-upstream-source.md)\n"
        )
        (self.source / "licenses/dependency.txt").write_text(
            "Fixture upstream notice\n"
        )
        (self.source / "licenses/dependency-inventory.json").write_text(
            json.dumps(
                {
                    "applicationVersion": "1.0.0",
                    "runtime": {
                        "id": "Microsoft.NETCore.App.Runtime.win-x64",
                        "version": "10.0.13",
                        "notices": [],
                    },
                    "packages": [],
                }
            )
        )
        (self.source / "src/Tern.Desktop/obj").mkdir(parents=True)
        (self.source / "src/Tern.Desktop/obj/project.assets.json").write_text(
            '{"libraries":{}}'
        )
        (self.source / "docs/images").mkdir()
        (self.source / "docs/images/fixture.png").write_bytes(b"fixture image bytes")
        (self.source / "tools").mkdir()
        (self.source / "tools/BuildRelease.ps1").write_text("# Source command\n")
        (self.source / "README.md").write_text(
            "[Guide](docs/guide.md) [Build](tools/BuildRelease.ps1#source) "
            "[Browser page](https://gcfernando.github.io/tern-markdown-editor/documentation/)\n"
        )
        (self.source / "Directory.Build.props").write_text(
            "<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>"
        )
        sdk_patch = patch.object(package.subprocess, "check_output", return_value="10.0.403\n")
        self.sdk_version = sdk_patch.start()
        self.addCleanup(sdk_patch.stop)
        root_patch = patch.object(package, "ROOT", self.source)
        root_patch.start()
        self.addCleanup(root_patch.stop)

    def build(self):
        return package.package(self.publish, self.root / "release", "a" * 40)

    def test_published_dependencies_require_notices_even_if_absent_from_restore_assets(self):
        for kind in ("package", "runtimepack"):
            with self.subTest(kind=kind):
                (self.publish / "Tern.deps.json").write_text(json.dumps({"libraries": {"unlisted/7.1": {"type": kind}}}))
                with self.assertRaisesRegex(package.PackageError, "missing from the licensing inventory"):
                    self.build()
                self.assertFalse((self.root / "release-payload").exists())

    def test_private_and_test_files_are_refused_before_staging(self):
        for name in (".env", "AI-Connections.json", "release.PFX", "results.trx", "Tern.App.Tests.dll"):
            with self.subTest(name=name):
                injected = self.publish / name
                injected.write_text("fixture", encoding="utf-8")
                with self.assertRaisesRegex(package.PackageError, "private or development"):
                    self.build()
                self.assertFalse((self.root / "release-payload").exists())
                injected.unlink()

    def test_private_key_material_is_refused_under_an_unrelated_filename(self):
        (self.publish / "unexpected.txt").write_bytes(
            b"-----BEGIN PRIVATE KEY-----\nZml4dHVyZQ==\n-----END PRIVATE KEY-----\n"
        )
        with self.assertRaisesRegex(package.PackageError, "private key material"):
            self.build()
        self.assertFalse((self.root / "release-payload").exists())

    def test_signed_route_requires_verified_signatures_and_produces_no_archive_on_failure(self):
        with patch.object(package, "verified_signatures", side_effect=package.PackageError("No trusted signature")):
            with self.assertRaisesRegex(package.PackageError, "No trusted signature"):
                package.package(self.publish, self.root / "release", "a" * 40, require_signed=True)
        self.assertFalse((self.root / "release/Tern-win-x64.zip").exists())

    def test_signed_manifest_covers_exact_binary_hashes(self):
        evidence = [{"file": name, "sha256": package.sha256(self.publish / name),
                     "publisher": "Synthetic test publisher", "thumbprint": "a" * 40}
                    for name in ("Tern.exe", "Tern.dll")]
        with patch.object(package, "verified_signatures", return_value=evidence):
            archive = package.package(self.publish, self.root / "release", "a" * 40, require_signed=True)
        manifest = package.verify_archive(archive)
        self.assertEqual(manifest["signing"], "Verified Authenticode signatures")
        self.assertEqual(manifest["signatures"], evidence)
        with patch.object(package, "verified_signatures", side_effect=package.PackageError("No trusted signature")):
            with self.assertRaisesRegex(package.PackageError, "No trusted signature"):
                package.verify_archive(archive, require_signed=True)

    def test_require_signed_verification_rejects_an_unsigned_preview(self):
        with self.assertRaisesRegex(package.PackageError, "Authenticode signatures are required"):
            package.verify_archive(self.build(), require_signed=True)

    def test_complete_package_hashes_licenses_runtime_and_portable_guides(self):
        archive = self.build()
        manifest = package.verify_archive(archive)
        self.assertEqual(manifest["version"], "1.0.0")
        self.assertEqual(manifest["sdk"], "10.0.403")
        self.sdk_version.assert_called_once_with(["dotnet", "--version"], cwd=self.source, text=True)
        self.assertTrue(manifest["selfContained"])
        self.assertEqual(manifest["sourceCommit"], "a" * 40)
        self.assertEqual(
            manifest["acceptance"]["manualTestClasses"],
            [
                "Tern.Desktop.Tests.NativeRecycleRestoreTests",
                "Tern.Desktop.Tests.RenderingCorpusModeTests",
                "Tern.Desktop.Tests.Question35SampleTests",
                "Tern.PreviewView.Tests.CorpusValidationTests",
            ],
        )
        self.assertEqual(
            manifest["acceptance"]["manualTestMethods"],
            [
                "Tern.PreviewView.Tests.CorpusLocalAssetTests.Every_corpus_image_records_actual_native_load_or_explicit_policy_block",
            ],
        )
        excluded = manifest["acceptance"]["manualTestClasses"] + manifest["acceptance"]["manualTestMethods"]
        self.assertEqual(
            manifest["acceptance"]["testFilter"],
            "&".join(f"FullyQualifiedName!~{name}" for name in excluded),
        )
        with zipfile.ZipFile(archive) as bundle:
            text = bundle.read("README.md").decode()
            self.assertIn("(docs/guide.md)", text)
            self.assertIn("/blob/" + "a" * 40 + "/tools/BuildRelease.ps1#source", text)
            self.assertIn(
                "https://gcfernando.github.io/tern-markdown-editor/documentation/", text
            )
            self.assertIn("licenses/dependency.txt", bundle.namelist())
            self.assertEqual(bundle.read("docs/images/fixture.png"), b"fixture image bytes")
            self.assertIn("docs/review/oct29/maintained.md", bundle.namelist())
            self.assertFalse(any("/after/" in name for name in bundle.namelist()))
            self.assertEqual(
                bundle.read("licenses/upstream.md"),
                (self.source / "licenses/upstream.md").read_bytes(),
            )
        self.assertEqual(
            (archive.parent / "SHA256SUMS.txt").read_text().strip(),
            f"{package.sha256(archive)}  {archive.name}",
        )

    def test_runtime_dependent_output_is_refused(self):
        (self.publish / "Tern.runtimeconfig.json").write_text(
            '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App"}}}'
        )
        with self.assertRaises(package.PackageError):
            self.build()

    def test_missing_native_dependency_is_refused(self):
        (self.publish / "coreclr.dll").unlink()
        with self.assertRaises(package.PackageError):
            self.build()

    def test_mismatched_runtime_license_inventory_is_refused(self):
        inventory = self.source / "licenses/dependency-inventory.json"
        content = json.loads(inventory.read_text())
        content["runtime"]["version"] = "10.0.99"
        inventory.write_text(json.dumps(content))
        with self.assertRaises(package.PackageError):
            self.build()

    def test_missing_license_is_refused(self):
        (self.source / "THIRD-PARTY-NOTICES.md").unlink()
        with self.assertRaises(package.PackageError):
            self.build()

    def test_existing_output_is_preserved(self):
        output = self.root / "release"
        output.mkdir()
        keep = output / "original.txt"
        keep.write_text("keep")
        with self.assertRaises(package.PackageError):
            self.build()
        self.assertEqual(keep.read_text(), "keep")

    def test_broken_documentation_link_is_refused(self):
        (self.source / "README.md").write_text("[Missing](missing.md)\n")
        with self.assertRaises(package.PackageError):
            self.build()

    def test_changed_file_bytes_are_rejected(self):
        archive = self.build()
        with zipfile.ZipFile(archive) as bundle:
            content = {info.filename: bundle.read(info) for info in bundle.infolist()}
        content["Tern.exe"] += b"changed"
        with zipfile.ZipFile(archive, "w") as bundle:
            for name, data in content.items():
                bundle.writestr(name, data)
        with self.assertRaises(package.PackageError):
            package.verify_archive(archive)

    def test_extra_unsafe_or_unrecorded_member_is_rejected(self):
        archive = self.build()
        with zipfile.ZipFile(archive, "a") as bundle:
            bundle.writestr("../escape", b"extra")
        with self.assertRaises(package.PackageError):
            package.verify_archive(archive)

    def test_publisher_rejects_other_commit_or_version(self):
        archive = self.build()
        for application_version, commit in (("2.0.0", "a" * 40), ("1.0.0", "b" * 40)):
            with self.subTest(version=application_version, commit=commit):
                with self.assertRaises(release.ReleaseError):
                    release.validate_package(archive, application_version, commit)


class PublicationBoundaryTests(unittest.TestCase):
    def test_invalid_zip_is_rejected_before_any_github_call(self):
        class NoAPI:
            def request(self, *_args, **_kwargs):
                raise AssertionError("Invalid ZIP reached GitHub")

        with tempfile.TemporaryDirectory() as temporary:
            archive = Path(temporary) / "Tern-win-x64.zip"
            archive.write_bytes(b"not a ZIP")
            environment = {
                "GITHUB_ACTIONS": "true",
                "GITHUB_EVENT_NAME": "push",
                "GITHUB_REF": "refs/heads/main",
                "GITHUB_REPOSITORY": "example/tern",
                "GITHUB_SHA": "a" * 40,
                "GITHUB_RUN_ID": "1",
            }
            with self.assertRaises(release.ReleaseError):
                release.publish(NoAPI(), environment, "Tern", "1.0.0", [archive])


if __name__ == "__main__":
    unittest.main()
