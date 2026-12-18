param(
    [switch]$Package,
    [string]$Version = "1.1.0"
)

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$fxDir = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fxDir "csc.exe"
if (-not (Test-Path $csc)) {
    throw "Could not find C# compiler at: $csc"
}

$outDir = Join-Path $root "bin\Release"
if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$outExe = Join-Path $outDir "WindowsHider.exe"
$wpfDir = Join-Path $fxDir "WPF"

$sources = Get-ChildItem -Path (Join-Path $root "src") -Recurse -Filter "*.cs" | ForEach-Object { $_.FullName }
if ($sources.Count -eq 0) {
    throw "No C# source files found under src/"
}

$iconPath = Join-Path $root "src\Resources\app.ico"
$manifestPath = Join-Path $root "src\app.manifest"
$xamlPath = Join-Path $root "src\Views\MainWindow.xaml"

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/utf8output",
    "/warn:4",
    "/main:WindowsHider.Program",
    "/out:$outExe",
    "/win32icon:$iconPath",
    "/win32manifest:$manifestPath",
    "/resource:$xamlPath,WindowsHider.MainWindow.xaml",
    "/r:$fxDir\System.dll",
    "/r:$fxDir\System.Core.dll",
    "/r:$fxDir\System.Drawing.dll",
    "/r:$fxDir\System.Runtime.Serialization.dll",
    "/r:$fxDir\System.Xml.dll",
    "/r:$fxDir\System.Xaml.dll",
    "/r:$wpfDir\WindowsBase.dll",
    "/r:$wpfDir\PresentationCore.dll",
    "/r:$wpfDir\PresentationFramework.dll"
) + $sources

Write-Host "Building WindowsHider.exe..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $outExe ($((Get-Item $outExe).Length) bytes)"

if ($Package) {
    $distDir = Join-Path $root "dist"
    if (-not (Test-Path $distDir)) {
        New-Item -ItemType Directory -Path $distDir -Force | Out-Null
    }

    $distExe = Join-Path $distDir "WindowsHider.exe"
    Copy-Item -Path $outExe -Destination $distExe -Force

    $cleanVersion = $Version.TrimStart('v')
    $zipPath = Join-Path $distDir ("WindowsHider-v" + $cleanVersion + "-win-x64.zip")
    if (Test-Path $zipPath) {
        Remove-Item -Path $zipPath -Force
    }
    $ProgressPreference = "SilentlyContinue"
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip,
            $distExe,
            "WindowsHider.exe",
            [System.IO.Compression.CompressionLevel]::Optimal
        ) | Out-Null

        $licensePath = Join-Path $root "LICENSE"
        if (Test-Path $licensePath) {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip,
                $licensePath,
                "LICENSE",
                [System.IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    }
    finally {
        $zip.Dispose()
    }
    Write-Host "Packaged release files:"
    Write-Host " - $distExe"
    Write-Host " - $zipPath"
}
