# Build a Windows release locally. This script does not publish or contact GitHub.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $dist = Join-Path $root 'dist'
    $staging = Join-Path $root 'build\portable'
    New-Item -ItemType Directory -Force -Path $dist, $staging | Out-Null

    $exe = Join-Path $dist 'StillFrame.exe'
    & .\build.ps1 -Test
    & .\build.ps1 -OutFile $exe

    $meta = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    $v = '{0}.{1}.{2}' -f $meta.FileMajorPart, $meta.FileMinorPart, $meta.FileBuildPart
    $archive = Join-Path $dist "StillFrame-v$v-win-x64.zip"
    $readme = Join-Path $staging 'Quickstart.txt'
    [IO.File]::WriteAllText($readme, [IO.File]::ReadAllText((Join-Path $root 'docs\Quickstart.txt')), [Text.UTF8Encoding]::new($true))
    $files = @($exe,(Join-Path $root 'LICENSE'),$readme)
    Compress-Archive -LiteralPath $files -DestinationPath $archive -CompressionLevel Optimal -Force

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        if ($zip.Entries.Count -ne $files.Count) { throw 'Unexpected files in portable package.' }
        foreach ($file in $files) {
            $entry = $zip.GetEntry([IO.Path]::GetFileName($file))
            if ($null -eq $entry) { throw "Missing release file: $file" }
            $data = $entry.Open()
            try {
                if ((Get-FileHash -InputStream $data -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash) {
                    throw "Archive mismatch: $file"
                }
            } finally { $data.Dispose() }
        }
    } finally { $zip.Dispose() }
    $lines = foreach ($path in @($exe,$archive)) {
        $sum = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        '{0}  {1}' -f $sum, [IO.Path]::GetFileName($path)
    }
    $checksums = ($lines -join [char]10) + [char]10
    [IO.File]::WriteAllText((Join-Path $dist 'SHA256SUMS.txt'), $checksums, [Text.Encoding]::ASCII)
    $lines
} finally { Pop-Location }
