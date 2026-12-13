[CmdletBinding()]
param(
    [string]$DotNetExecutable = 'dotnet',
    [string]$ResultsDirectory = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('..\..\tern-build-output\docs-capture-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssfff'))))
)
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Push-Location $repository
try {
    if (Test-Path -LiteralPath $ResultsDirectory) { throw 'Choose a fresh capture results directory.' }
    $started = [DateTime]::UtcNow
    $filter = 'FullyQualifiedName~GuiWorkspaceFeaturesTests.Capture_latest_application_gui_samples|FullyQualifiedName~GuiDocumentationCaptureTests|FullyQualifiedName~DocumentSearchWorkflowTests.Search_ui_captures|FullyQualifiedName~Release105Tests'
    $publicRoot = [Environment]::GetEnvironmentVariable('PUBLIC', 'Process')
    if (-not $publicRoot -or -not [IO.Directory]::Exists($publicRoot)) {
        throw 'A public synthetic-data directory is required to avoid recording a private profile path in documentation screenshots.'
    }
    $scratch = Join-Path $publicRoot ('TernDocumentationCapture-' + [Guid]::NewGuid().ToString('N'))
    if (Test-Path -LiteralPath $scratch) { throw 'The synthetic capture directory already exists.' }
    [void][IO.Directory]::CreateDirectory($scratch)
    $oldOutput = [Environment]::GetEnvironmentVariable('TERN_TEST_OUTPUT', 'Process')
    $oldTemp = [Environment]::GetEnvironmentVariable('TEMP', 'Process')
    $oldTmp = [Environment]::GetEnvironmentVariable('TMP', 'Process')
    $captures = Join-Path $ResultsDirectory 'captures'
    $scratchCaptures = Join-Path $scratch 'captures'
    $copied = $false
    try {
        $env:TERN_TEST_OUTPUT = $scratchCaptures
        $env:TEMP = Join-Path $scratch 'temp'
        $env:TMP = $env:TEMP
        [void][IO.Directory]::CreateDirectory($env:TEMP)
        & $DotNetExecutable test 'tests\Tern.Desktop.Tests\Tern.Desktop.Tests.csproj' -c Release --no-restore --filter $filter --logger trx --results-directory $ResultsDirectory
        $testExitCode = $LASTEXITCODE
        if (Test-Path -LiteralPath $scratchCaptures) {
            [void][IO.Directory]::CreateDirectory($ResultsDirectory)
            Copy-Item -LiteralPath $scratchCaptures -Destination $captures -Recurse
        }
        $copied = $true
    }
    finally {
        [Environment]::SetEnvironmentVariable('TERN_TEST_OUTPUT', $oldOutput, 'Process')
        [Environment]::SetEnvironmentVariable('TEMP', $oldTemp, 'Process')
        [Environment]::SetEnvironmentVariable('TMP', $oldTmp, 'Process')
        if ($copied) { [IO.Directory]::Delete($scratch, $true) }
        else { Write-Warning "Synthetic capture evidence remains at $scratch." }
    }
    if ($testExitCode -ne 0) { throw 'Current-build documentation capture checks failed.' }
    $metadata = Get-Content -LiteralPath (Join-Path $captures 'screenshots\latest-gui\capture-metadata.json') -Raw | ConvertFrom-Json
    $version = $metadata.Version
    if (-not $version) { throw 'Capture assembly version metadata is missing.' }
    $captionVersion = ($version -split '\+', 2)[0]
    $pages = [ordered]@{}
    foreach ($page in @('docs\gui-tasks.md', 'docs\search-improvements.md', 'docs\workflows-1.0.5.md')) {
        $original = [IO.File]::ReadAllBytes((Join-Path $repository $page))
        $text = [Text.Encoding]::UTF8.GetString($original)
        if ($text.StartsWith([string][char]0xFEFF, [StringComparison]::Ordinal)) { $text = $text.Substring(1) }
        $text = [regex]::Replace($text, '(!\[Tern v)[^\s\]]+( )', [System.Text.RegularExpressions.MatchEvaluator]{
            param($match)
            $match.Groups[1].Value + $captionVersion + $match.Groups[2].Value
        })
        foreach ($caption in [regex]::Matches($text, '!\[([^\]]*)\]\(')) {
            if (-not $caption.Groups[1].Value.StartsWith("Tern v$captionVersion ")) {
                throw "Update screenshot version captions in $page for assembly version $captionVersion."
            }
        }
        $pages[$page] = [pscustomobject]@{ Original = $original; Updated = [Text.UTF8Encoding]::new($false).GetBytes($text) }
    }
    $images = [ordered]@{
        'latest-gui\01-paper-workspace.png' = 'gui\split-paper.png'
        'latest-gui\01b-midnight-workspace.png' = 'gui\split-midnight.png'
        'latest-gui\05-compact-midnight.png' = 'gui\compact-midnight.png'
        'gui-pack\insert-image-Paper.png' = 'gui\insert-image-paper.png'
        'gui-pack\insert-image-Midnight.png' = 'gui\insert-image-midnight.png'
        'gui-pack\merge-review-Paper.png' = 'gui\merge-review-paper.png'
        'gui-pack\recovery-details-Midnight.png' = 'gui\recovery-details-midnight.png'
        'gui-pack\export-warnings-Paper.png' = 'gui\export-warnings-paper.png'
        'gui-pack\export-warnings-Midnight.png' = 'gui\export-warnings-midnight.png'
        'gui-pack\tutor-setup-Paper.png' = 'gui\tutor-setup-paper.png'
        'gui-pack\tutor-setup-Midnight.png' = 'gui\tutor-setup-midnight.png'
        'search-upgrade\Midnight-Split.png' = 'search\midnight-split.png'
        'search-upgrade\Paper-Reading.png' = 'search\paper-reading.png'
        'v1.0.5\help-replay.png' = 'gui\v105\help-replay.png'
        'v1.0.5\starter-templates.png' = 'gui\v105\starter-templates.png'
        'v1.0.5\metadata-tags.png' = 'gui\v105\metadata-tags.png'
        'v1.0.5\save-before-image.png' = 'gui\v105\save-before-image.png'
        'v1.0.5\insert-link-web.png' = 'gui\v105\insert-link-web.png'
        'v1.0.5\complete-print-preview.png' = 'gui\v105\complete-print-preview.png'
        'v1.0.5\ask-and-learn-offline.png' = 'gui\v105\ask-and-learn-offline.png'
    }
    $updates = [Collections.Generic.List[object]]::new()
    $evidence = foreach ($image in $images.GetEnumerator()) {
        $source = Join-Path (Join-Path $captures 'screenshots') $image.Key
        $target = Join-Path 'docs\images' $image.Value
        $file = Get-Item -LiteralPath $source
        if ($file.Length -eq 0 -or $file.LastWriteTimeUtc -lt $started) { throw "Missing or stale screenshot: $source" }
        $data = [IO.File]::ReadAllBytes($source)
        $updates.Add([pscustomobject]@{ Path = (Join-Path $repository $target); Updated = $data; Expected = $null })
        [pscustomobject]@{ Path = $target; Version = $version; Bytes = $file.Length; Sha256 = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant() }
    }
    $embeddedEvidence = foreach ($name in @('help-replay', 'starter-templates', 'metadata-tags', 'save-before-image',
        'insert-link-web', 'complete-print-preview', 'ask-and-learn-offline')) {
        $source = Join-Path (Join-Path $captures 'screenshots\v1.0.5') ($name + '.png')
        $target = Join-Path 'src\Tern.Desktop\Assets\Help\v105' ($name + '.png')
        $file = Get-Item -LiteralPath $source
        if ($file.Length -eq 0 -or $file.LastWriteTimeUtc -lt $started) { throw "Missing or stale screenshot: $source" }
        $data = [IO.File]::ReadAllBytes($source)
        $updates.Add([pscustomobject]@{ Path = (Join-Path $repository $target); Updated = $data; Expected = $null })
        [pscustomobject]@{ Path = $target; Version = $version; Bytes = $file.Length; Sha256 = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant() }
    }
    foreach ($page in $pages.GetEnumerator()) {
        $updates.Add([pscustomobject]@{ Path = (Join-Path $repository $page.Key); Updated = $page.Value.Updated; Expected = $page.Value.Original })
    }

    $opened = [Collections.Generic.List[object]]::new()
    try {
        # Acquire all destinations before changing any of them, so a locked page
        # or image cannot leave captions and screenshots from different builds.
        foreach ($update in $updates) {
            $stream = [IO.File]::Open($update.Path, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Read)
            try {
                $original = [byte[]]::new([int]$stream.Length)
                $stream.ReadExactly($original, 0, $original.Length)
                if ($null -ne $update.Expected -and
                    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($original)) -ne
                    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($update.Expected))) {
                    throw "Documentation changed during capture: $($update.Path)"
                }
                $opened.Add([pscustomobject]@{ Path = $update.Path; Stream = $stream; Original = $original; Updated = $update.Updated; Touched = $false })
            }
            catch { $stream.Dispose(); throw }
        }
        foreach ($item in $opened) {
            $item.Stream.Position = 0
            if ($item.Updated.Length -lt $item.Original.Length) {
                $item.Stream.SetLength($item.Updated.Length)
                $item.Touched = $true
            }
            $item.Touched = $true
            $item.Stream.Write($item.Updated, 0, $item.Updated.Length)
            $item.Stream.Flush($true)
        }
        [pscustomobject]@{ Version = $version; CaptionVersion = $captionVersion; CapturedAtUtc = $metadata.CapturedAtUtc; Evidence = $metadata.Evidence; Images = @($evidence); EmbeddedImages = @($embeddedEvidence) } |
            ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $ResultsDirectory 'documentation-screenshots.json') -Encoding utf8
    }
    catch {
        $failure = $_
        $rollbackFailures = [Collections.Generic.List[string]]::new()
        for ($i = $opened.Count - 1; $i -ge 0; $i--) {
            $item = $opened[$i]
            if (-not $item.Touched) { continue }
            try {
                if ($item.Stream.Length -gt $item.Original.Length) { $item.Stream.SetLength($item.Original.Length) }
                $item.Stream.Position = 0
                $item.Stream.Write($item.Original, 0, $item.Original.Length)
                $item.Stream.Flush($true)
            }
            catch {
                $backup = Join-Path $ResultsDirectory ("screenshot-rollback-" + [Guid]::NewGuid().ToString('N') + '.bak')
                [IO.File]::WriteAllBytes($backup, $item.Original)
                $rollbackFailures.Add("$($item.Path): $($_.Exception.Message); original saved at $backup")
            }
        }
        if ($rollbackFailures.Count -gt 0) {
            throw "Screenshot update failed: $failure. Rollback also failed: $($rollbackFailures -join '; ')"
        }
        throw $failure
    }
    finally {
        foreach ($item in $opened) { $item.Stream.Dispose() }
    }
    Write-Output "Updated $($images.Count) documentation and $($embeddedEvidence.Count) embedded guide screenshots from Tern v$version. Evidence: $ResultsDirectory"
}
finally { Pop-Location }
