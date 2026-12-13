param([Parameter(Mandatory)][string]$PublishDirectory)
$ErrorActionPreference = 'Stop'
$results = foreach ($dll in Get-ChildItem -LiteralPath $PublishDirectory -Filter 'Tern*.dll') {
    $stream = $dll.OpenRead()
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    $symbols = $null
    $pdbStream = $null
    try {
        $entries = $pe.ReadDebugDirectory()
        $cv = @($entries | Where-Object Type -eq CodeView)
        if ($cv.Count -ne 1) { throw "Missing or ambiguous CodeView record in $($dll.Name)" }
        $symbolPath = $pe.ReadCodeViewDebugDirectoryData($cv[0]).Path
        $embedded = @($entries | Where-Object Type -eq EmbeddedPortablePdb)
        if ($embedded.Count -eq 1) {
            $symbols = $pe.ReadEmbeddedPortablePdbDebugDirectoryData($embedded[0])
        } else {
            $pdbStream = [IO.File]::OpenRead([IO.Path]::ChangeExtension($dll.FullName, '.pdb'))
            $symbols = [System.Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($pdbStream)
        }
        $reader = $symbols.GetMetadataReader()
        $names = @($symbolPath) + @(
            foreach ($handle in $reader.Documents) {
                $reader.GetString($reader.GetDocument($handle).Name)
            }
        )
        $unmapped = @($names | Where-Object { $_ -match '^[A-Za-z]:|^\\\\|^/(?!_/)' })
        # Avalonia records repository-root XAML paths on the temporary build drive.
        $unmapped = @($unmapped | Where-Object { $_ -notmatch '^[A-Za-z]:[\\/]src[\\/]Tern[.]Desktop[\\/](?:[\w.-]+[\\/])*[\w.-]+[.]axaml$' -or $_ -match '[\\/][.][.][\\/]' })
        [pscustomobject]@{ Assembly=$dll.Name; Documents=$reader.Documents.Count; Embedded=($embedded.Count -eq 1); Unmapped=$unmapped.Count }
    } finally {
        if ($symbols) { $symbols.Dispose() }
        if ($pdbStream) { $pdbStream.Dispose() }
        $pe.Dispose()
        $stream.Dispose()
    }
}
$results | ConvertTo-Json
if (!$results -or @($results | Where-Object { $_.Unmapped -or !$_.Documents }).Count) { exit 1 }
