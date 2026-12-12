param(
    [string]$ActPath = "$PSScriptRoot\.local\act\Advanced Combat Tracker.exe",
    [switch]$Test,
    [int]$EnginePort = 0,
    [switch]$AudioTest,
    [switch]$Package
)
$ErrorActionPreference = "Stop"
Set-Location -LiteralPath $PSScriptRoot
if (!(Test-Path -LiteralPath $ActPath -PathType Leaf)) {
    throw "Specify -ActPath '...\Advanced Combat Tracker.exe'."
}
$act = (Resolve-Path -LiteralPath $ActPath).Path
$compiler = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (!(Test-Path $compiler)) { $compiler = "$env:windir\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
$options = @('/nologo', '/codepage:65001', '/optimize+', '/platform:anycpu', '/warnaserror+',
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll', "/r:$act")
$sources = (Get-ChildItem -LiteralPath src -Filter '*.cs').FullName
New-Item -ItemType Directory -Force -Path bin | Out-Null
& $compiler @options /target:library /out:bin\ActVoicevox.dll /resource:LICENSE /resource:THIRD-PARTY-NOTICES.txt @sources
if ($LASTEXITCODE) { throw "Plugin build failed" }
Get-Item bin\ActVoicevox.dll | Select-Object FullName,Length
if ($Test -or $EnginePort -or $AudioTest) {
    New-Item -ItemType Directory -Force -Path .local\tests | Out-Null
    Copy-Item -LiteralPath $act -Destination '.local\tests\Advanced Combat Tracker.exe'
    Copy-Item -LiteralPath bin\ActVoicevox.dll -Destination .local\tests
    & $compiler @options /target:exe /out:.local\tests\Tests.exe /r:bin\ActVoicevox.dll tests\Tests.cs
    if ($LASTEXITCODE) { throw "Test build failed" }
    & .\.local\tests\Tests.exe $EnginePort $AudioTest.IsPresent
    if ($LASTEXITCODE) { throw "Tests failed" }
}
if ($Package) {
    # Distribute notices alongside the assembly. Never include the ACT reference or local test files.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $dll = (Resolve-Path -LiteralPath bin\ActVoicevox.dll).Path
    $version = [Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString(3)
    $zip = Join-Path $PSScriptRoot "bin\ActVoicevox-v$version.zip"
    $temp = "$zip.$([Guid]::NewGuid()).tmp"
    try {
        $archive = [IO.Compression.ZipFile]::Open($temp, 'Create')
        try {
            foreach ($name in 'ActVoicevox.dll','LICENSE','THIRD-PARTY-NOTICES.txt','README.md','CHANGELOG.md','docs/settings.png') {
                $file = if ($name -eq 'ActVoicevox.dll') { $dll } else { Join-Path $PSScriptRoot $name }
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, $name) | Out-Null
            }
        } finally {
            $archive.Dispose()
        }
        Move-Item -LiteralPath $temp -Destination $zip -Force
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
    Get-Item -LiteralPath $zip | Select-Object FullName,Length
}
