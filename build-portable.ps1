#Requires -Version 5.1
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$objRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'desktop\obj'))
$stage = [IO.Path]::GetFullPath((Join-Path $objRoot ('portable-' + [guid]::NewGuid().ToString('N'))))
if (![IO.Path]::GetDirectoryName($stage).Equals($objRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Ruta temporal fuera del directorio de compilación.'
}
$archiveName = 'node-v24.23.0-win-x64.zip'
$nodeSha256 = '7f8cb5585b380e593928948c25f94dedea987f5f5a8d51fbbf3b2a1511cc8772'
$distributionName = 'AI-Usage-Intelligence-win-x64.exe'

try {
    Write-Host '3/4 Preparando los colectores y Node.js portable...' -ForegroundColor Cyan
    $payload = Join-Path $stage 'payload'
    $nodeDir = Join-Path $payload 'runtime'
    New-Item -ItemType Directory -Path $nodeDir -Force | Out-Null
    $sourceZip = Join-Path $stage $archiveName
    Invoke-WebRequest -Uri "https://nodejs.org/dist/v24.23.0/$archiveName" -UseBasicParsing -OutFile $sourceZip -TimeoutSec 180
    if ((Get-FileHash -LiteralPath $sourceZip -Algorithm SHA256).Hash -ine $nodeSha256) {
        throw 'El archivo de Node.js no coincide con el SHA-256 oficial.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $nodeArchive = [IO.Compression.ZipFile]::OpenRead($sourceZip)
    try {
        foreach ($name in @('node.exe', 'LICENSE')) {
            $entry = $nodeArchive.GetEntry("node-v24.23.0-win-x64/$name")
            if ($null -eq $entry) { throw "Falta $name en el archivo de Node.js." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $nodeDir $name))
        }
    } finally {
        $nodeArchive.Dispose()
    }

    $pocRoot = Join-Path $PSScriptRoot 'poc'
    $collectorSources = @(Get-ChildItem -LiteralPath $pocRoot -File | Where-Object {
        $_.Extension -in '.mjs', '.py' -and $_.Name -notlike '*.test.mjs' -and $_.Name -notlike 'test_*.py'
    })
    foreach ($subdirectory in @('analytics', 'benchmarks', 'providers', 'shared')) {
        $collectorSources += Get-ChildItem -LiteralPath (Join-Path $pocRoot $subdirectory) -Recurse -File |
            Where-Object { $_.Extension -in '.mjs', '.py' }
    }
    foreach ($source in $collectorSources) {
        $relative = $source.FullName.Substring($pocRoot.Length + 1)
        $target = Join-Path (Join-Path $payload 'poc') $relative
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Copy-Item -LiteralPath $source.FullName -Destination $target
    }
    $configDir = Join-Path $payload 'config'
    New-Item -ItemType Directory -Path $configDir | Out-Null
    foreach ($name in @('app-config.json', 'benchmarks.json')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "config\$name") -Destination $configDir
    }
    $bundle = Join-Path $stage 'portable.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $bundle, [IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host '4/4 Compilando el ejecutable portable de Windows...' -ForegroundColor Cyan
    $published = Join-Path $stage 'publish'
    $project = Join-Path $PSScriptRoot 'desktop\AiUsageIntelligence.csproj'
    dotnet publish $project -c Release -r win-x64 --self-contained -o $published "-p:Version=$Version" "-p:PortablePayload=$bundle" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación del ejecutable portable.' }

    $destination = Join-Path $PSScriptRoot 'desktop\bin\Portable'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    $output = Join-Path $destination $distributionName
    $executable = Join-Path $published 'AI Usage Intelligence.exe'
    if (Test-Path -LiteralPath $output) {
        [IO.File]::Replace($executable, $output, [NullString]::Value)
    } else {
        [IO.File]::Move($executable, $output)
    }
    Write-Host "Listo: $output" -ForegroundColor Green
} finally {
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
