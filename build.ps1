param([switch]$Test,[switch]$Render,[switch]$Probe,[int]$Seconds=5,[string]$OutFile)
$ErrorActionPreference = "Stop"
Set-Location -LiteralPath $PSScriptRoot
$fx = Join-Path $env:windir "Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fx "csc.exe"
if (!(Test-Path $csc)) { throw ".NET Framework 4.8 (64-bit) is required." }
New-Item -ItemType Directory -Force -Path build | Out-Null
function Invoke-Compiler([string[]] $Options) {
    & $csc /nologo /noconfig /utf8output /codepage:65001 /langversion:5 /warn:4 /warnaserror+ /optimize+ /platform:x64 @Options
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed." }
}
Invoke-Compiler @('/t:exe','/out:build\IconBuilder.exe','/r:System.dll','/r:System.Drawing.dll','tools\IconBuilder.cs')
& .\build\IconBuilder.exe
if ($LASTEXITCODE -ne 0) { throw "Icon generation failed." }
$refs = @('System','System.Core','System.Drawing','System.Xml','System.Windows.Forms','System.Xaml','System.Web.Extensions') | ForEach-Object { "/r:$fx\$_.dll" }
$refs += @('WindowsBase','PresentationCore','PresentationFramework','UIAutomationTypes','UIAutomationProvider') | ForEach-Object { "/r:$fx\WPF\$_.dll" }
$options = $refs + @('/win32manifest:src\app.manifest','/win32icon:build\StillFrame.ico','/resource:build\StillFrame.ico,icon.ico','/resource:assets\lake.png,lake.png','/resource:src\Settings.xaml,Settings.xaml','/resource:LICENSE,LICENSE')
$options += @(Get-ChildItem -Path src -File -Filter '*.cs' | ForEach-Object { $_.FullName })
if (!$OutFile) { $OutFile = "$([char]0x9759)$([char]0x5c4f).exe" }
if ($Test -or $Render -or $Probe) {
    $harness = "build\Checks.exe"
    $tests = @(Get-ChildItem -Path tests -File -Filter '*.cs' | ForEach-Object { $_.FullName })
    Invoke-Compiler (@('/t:exe','/main:StillFrame.Checks',"/out:$harness") + $options + $tests)
    if ($Test) {
        & $harness test
        if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
    }
    if ($Render) {
        & $harness render
        if ($LASTEXITCODE -ne 0) { throw "Rendering failed." }
    }
    if ($Probe) {
        & $harness probe $Seconds
        if ($LASTEXITCODE -ne 0) { throw "Probe failed." }
    }
} else {
    Invoke-Compiler (@('/t:winexe','/main:StillFrame.Program',"/out:$OutFile") + $options)
    Get-Item -LiteralPath $OutFile | Select-Object FullName,Length,LastWriteTime | Format-List
}
