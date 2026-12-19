"""Exercise the documentation refresh script with synthetic capture output."""

import json
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'tools/UpdateDocumentationScreenshots.ps1'
PAGES = ('gui-tasks.md', 'search-improvements.md', 'workflows-1.0.5.md')
HELP_IMAGES = ('help-replay', 'starter-templates', 'metadata-tags', 'save-before-image',
               'insert-link-web', 'complete-print-preview', 'ask-and-learn-offline')


@unittest.skipUnless(shutil.which('pwsh'), 'PowerShell 7 is required')
class DocumentationScreenshotsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        (self.root / 'tools').mkdir()
        (self.root / 'docs').mkdir()
        shutil.copyfile(SCRIPT, self.root / 'tools' / SCRIPT.name)
        self.original = '# Guide\n\n![Tern v1.0.5 Paper image form](images/insert-image-paper.png)\n\nKeep café and `v1.0.5` unchanged.\n'
        for page in PAGES:
            (self.root / 'docs' / page).write_text(self.original, encoding='utf-8')
        mappings = re.findall(r"^        '([^']+\.png)' = '([^']+\.png)'", SCRIPT.read_text(), re.M)
        self.sources = [source for source, _ in mappings]
        self.targets = []
        for _, target in mappings:
            path = self.root / 'docs/images' / target.replace('\\', '/')
            self.assertEqual(path.parent, self.root / 'docs/images')
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b'previous image')
            self.targets.append(path)
        for name in HELP_IMAGES:
            path = self.root / 'src/Tern.Desktop/Assets/Help/v105' / f'{name}.png'
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b'previous image')
            self.targets.append(path)
        (self.root / 'sources.json').write_text(json.dumps(['v1.0.5/starter-templates.png', *self.sources]), encoding='utf-8')
        self.fake = self.root / 'capture.ps1'
        self.fake.write_text('''
$ErrorActionPreference = 'Stop'
$screenshots = Join-Path $env:TERN_TEST_OUTPUT 'screenshots'
@{ Temp = $env:TEMP; Tmp = $env:TMP; Arguments = $args; Scratch = (Split-Path $env:TERN_TEST_OUTPUT) } |
    ConvertTo-Json | Set-Content (Join-Path $PSScriptRoot 'capture-environment.json')
foreach ($source in (Get-Content (Join-Path $PSScriptRoot 'sources.json') -Raw | ConvertFrom-Json)) {
    $path = Join-Path $screenshots $source
    New-Item -ItemType Directory -Path (Split-Path $path) -Force | Out-Null
    [IO.File]::WriteAllBytes($path, [byte[]](1, 2, 3))
}
@{ Version = '1.0.6+8b8ed29520c2669ef1dad60dc43a0e95b77a3a87'; CapturedAtUtc = [DateTime]::UtcNow; Evidence = 'Synthetic test' } |
    ConvertTo-Json | Set-Content (Join-Path $screenshots 'latest-gui/capture-metadata.json')
if (Test-Path (Join-Path $PSScriptRoot 'lock-page')) {
    $global:lockedPage = [IO.File]::Open((Join-Path $PSScriptRoot 'docs/gui-tasks.md'),
        [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
}
if (Test-Path (Join-Path $PSScriptRoot 'map-page')) {
    $global:mappedStream = [IO.File]::Open((Join-Path $PSScriptRoot 'docs/gui-tasks.md'),
        [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    $global:mappedFile = [IO.MemoryMappedFiles.MemoryMappedFile]::CreateFromFile($global:mappedStream,
        [System.Management.Automation.Language.NullString]::Value, [int64]0,
        [IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read, [IO.HandleInheritability]::None, $true)
    $global:mappedView = $global:mappedFile.CreateViewAccessor(0, 0, [IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read)
}
if (Test-Path (Join-Path $PSScriptRoot 'map-image')) {
    $global:imageStream = [IO.File]::Open((Join-Path $PSScriptRoot 'docs/images/insert-image-midnight.png'),
        [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    $global:imageMap = [IO.MemoryMappedFiles.MemoryMappedFile]::CreateFromFile($global:imageStream,
        [System.Management.Automation.Language.NullString]::Value, [int64]0,
        [IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read, [IO.HandleInheritability]::None, $true)
    $global:imageView = $global:imageMap.CreateViewAccessor(0, 0, [IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read)
}
$global:LASTEXITCODE = 0
''', encoding='utf-8')

    def run_refresh(self, name='results'):
        return subprocess.run([
            shutil.which('pwsh'), '-NoProfile', '-File',
            str(self.root / 'tools' / SCRIPT.name),
            '-DotNetExecutable', str(self.fake),
            '-ResultsDirectory', str(self.root / name),
        ], capture_output=True, text=True, encoding='utf-8', timeout=60)

    def test_refreshes_captions_and_preserves_prose(self):
        result = self.run_refresh()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        evidence = json.loads((self.root / 'results/documentation-screenshots.json').read_text(encoding='utf-8-sig'))
        self.assertEqual(len(self.sources), len(evidence['Images']))
        self.assertEqual(len(HELP_IMAGES), len(evidence['EmbeddedImages']))
        for target in self.targets:
            self.assertEqual(bytes((1, 2, 3)), target.read_bytes())
        expected = self.original.replace('![Tern v1.0.5 ', f"![Tern v{evidence['CaptionVersion']} ")
        for page in PAGES:
            self.assertEqual(expected, (self.root / 'docs' / page).read_text(encoding='utf-8'))
        # A second refresh accepts captions already at the captured product version.
        result = self.run_refresh('second-results')
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        for page in PAGES:
            self.assertEqual(expected, (self.root / 'docs' / page).read_text(encoding='utf-8'))

    def test_only_test_host_uses_public_temp_directory(self):
        result = self.run_refresh()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        capture = json.loads((self.root / 'capture-environment.json').read_text(encoding='utf-8-sig'))
        scratch = Path(capture['Scratch'])
        args = capture['Arguments']
        overrides = [args[i + 1] for i, arg in enumerate(args) if arg == '--environment']
        for key in ('TEMP', 'TMP'):
            self.assertNotEqual(capture[key.title()], str(scratch / 'temp'))
            self.assertIn(f"{key}={scratch / 'temp'}", overrides)
        self.assertFalse(scratch.exists())

    def test_supplied_screenshot_keeps_its_bytes_and_caption(self):
        image = self.root / 'docs/images/starter-templates.png'
        image.write_bytes(b'original screenshot')
        page = self.root / 'docs' / PAGES[0]
        caption = '![Meeting Notes preview](images/starter-templates.png)\n'
        page.write_text(self.original + caption, encoding='utf-8')
        result = self.run_refresh()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertTrue(page.read_text(encoding='utf-8').endswith(caption))
        self.assertEqual(b'original screenshot', image.read_bytes())

    def test_missing_capture_does_not_relabel_pages(self):
        (self.root / 'sources.json').write_text(json.dumps(['v1.0.5/starter-templates.png', *self.sources[:-1]]), encoding='utf-8')
        result = self.run_refresh()
        self.assertNotEqual(0, result.returncode)
        for page in PAGES:
            self.assertEqual(self.original, (self.root / 'docs' / page).read_text(encoding='utf-8'))
        for target in self.targets:
            self.assertEqual(b'previous image', target.read_bytes())
        self.assertFalse((self.root / 'results/documentation-screenshots.json').exists())

    def test_locked_page_does_not_partially_update_images_or_other_pages(self):
        (self.root / 'lock-page').touch()
        result = self.run_refresh()
        self.assertNotEqual(0, result.returncode)
        for page in PAGES:
            self.assertEqual(self.original, (self.root / 'docs' / page).read_text(encoding='utf-8'))
        for target in self.targets:
            self.assertEqual(b'previous image', target.read_bytes())

    def test_write_failure_rolls_back_earlier_images(self):
        (self.root / 'map-image').touch()
        result = self.run_refresh()
        self.assertNotEqual(0, result.returncode)
        for page in PAGES:
            self.assertEqual(self.original, (self.root / 'docs' / page).read_text(encoding='utf-8'))
        for target in self.targets:
            self.assertEqual(b'previous image', target.read_bytes())
        self.assertFalse((self.root / 'results/documentation-screenshots.json').exists())

    def test_shared_read_only_mapping_allows_same_length_caption_update(self):
        (self.root / 'map-page').touch()
        result = self.run_refresh()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        evidence = json.loads((self.root / 'results/documentation-screenshots.json').read_text(encoding='utf-8-sig'))
        expected = self.original.replace('![Tern v1.0.5 ', f"![Tern v{evidence['CaptionVersion']} ")
        for page in PAGES:
            self.assertEqual(expected, (self.root / 'docs' / page).read_text(encoding='utf-8'))

    def test_existing_informational_version_caption_is_refreshed(self):
        old = self.original.replace('![Tern v1.0.5 ', '![Tern v1.0.5+oldcommit ')
        for page in PAGES:
            (self.root / 'docs' / page).write_text(old, encoding='utf-8')
        result = self.run_refresh()
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        expected = self.original.replace('![Tern v1.0.5 ', '![Tern v1.0.6 ')
        for page in PAGES:
            self.assertEqual(expected, (self.root / 'docs' / page).read_text(encoding='utf-8'))

    def test_malformed_caption_still_fails_validation(self):
        (self.root / 'docs' / PAGES[0]).write_text('![Unversioned screenshot](images/insert-image-paper.png)\n', encoding='utf-8')
        result = self.run_refresh()
        self.assertNotEqual(0, result.returncode)
        self.assertIn('Update screenshot version captions', result.stderr)
        self.assertEqual(self.original, (self.root / 'docs' / PAGES[1]).read_text(encoding='utf-8'))


if __name__ == '__main__':
    unittest.main()
