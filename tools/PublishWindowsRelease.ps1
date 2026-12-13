[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$BundledContent
)
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$output = [IO.Path]::GetFullPath($OutputDirectory)
$arguments = @('publish', 'src/Tern.Desktop/Tern.Desktop.csproj', '-c', 'Release', '-r', 'win-x64',
    '--self-contained', 'true', '-p:RestoreLockedMode=true', '-p:UseSharedCompilation=false',
    '--output', $output, '-m:1')
if ($BundledContent) {
    $arguments += "-p:TernBundledContent=$([IO.Path]::GetFullPath($BundledContent))"
}
# The Avalonia compiler writes absolute XAML filenames into its portable symbols.
# Compile at a drive root so those names contain only repository-relative components.
$mappedDrive = $null
foreach ($letter in [char[]](90..68)) {
    $candidate = "${letter}:"
    if ([IO.Directory]::Exists("$candidate\")) { continue }
    subst.exe $candidate $repository
    if ($LASTEXITCODE -eq 0) { $mappedDrive = $candidate; break }
}
if (!$mappedDrive) { throw 'A free build drive is required to keep personal paths out of XAML symbols.' }
try {
    Push-Location "$mappedDrive\"
    try {
        # Isolate regular local build intermediates from the distributable XAML symbols.
        $arguments += '-p:TernDistributionBuild=true'
        & dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw 'Self-contained Windows publish failed.' }
    } finally { Pop-Location }
} finally {
    subst.exe $mappedDrive /D
    if ($LASTEXITCODE -ne 0) { throw "Unable to release temporary build drive $mappedDrive." }
}
