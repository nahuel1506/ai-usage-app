#Requires -Version 5.1
<#
.SYNOPSIS
    Script único de compilación para QuotaLab.

.DESCRIPTION
    Dos modos simples:
      .\build.ps1                    Build de prueba local (actualiza "Abrir QuotaLab.exe" en la raíz).
      .\build.ps1 release [versión]  Compila el portable de Windows y lo publica como Release en GitHub
                                     (si omitís la versión, incrementa automáticamente la última publicada, ej. 1.0.1 -> 1.0.2).
      .\build.ps1 release -Local     Genera el portable en la raíz sin publicarlo en GitHub (para probar el .exe portable).
#>
param(
    [Parameter(Position = 0)]
    [ValidateSet('dev', 'release')]
    [string]$Mode = 'dev',

    [Parameter(Position = 1)]
    [ValidatePattern('^(\d+\.\d+\.\d+)?$')]
    [string]$Version = '',

    [switch]$Local
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

function Invoke-Tests {
    Write-Host '1/4 Ejecutando pruebas unitarias (Node.js)...' -ForegroundColor Cyan
    node --test poc/poc.test.mjs poc/antigravity.test.mjs poc/claude.test.mjs poc/pricing.test.mjs poc/architecture.test.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas unitarias de Node.js.' }

    Write-Host '2/4 Ejecutando pruebas unitarias de benchmarks (Python)...' -ForegroundColor Cyan
    if (Get-Command python -ErrorAction SilentlyContinue) {
        python -B -m unittest poc/test_benchmarks.py
        if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas unitarias de Python.' }
    } else {
        Write-Host 'Python no encontrado en PATH; se omitieron las pruebas Python.' -ForegroundColor Yellow
    }
}

function Resolve-NextReleaseVersion {
    $latest = $null
    if (Get-Command gh -ErrorAction SilentlyContinue) {
        try {
            $tag = (gh release view --json tagName --jq '.tagName' 2>$null)
            if ($tag -match '^v?(\d+)\.(\d+)\.(\d+)$') {
                $latest = [version]"$($Matches[1]).$($Matches[2]).$($Matches[3])"
            }
        } catch { }
    }
    if ($null -eq $latest) {
        $tags = @(git -C $root tag -l 'v*' | Sort-Object -Descending)
        foreach ($t in $tags) {
            if ($t -match '^v?(\d+)\.(\d+)\.(\d+)$') {
                $latest = [version]"$($Matches[1]).$($Matches[2]).$($Matches[3])"
                break
            }
        }
    }
    if ($null -eq $latest) { return '1.0.0' }
    return "$($latest.Major).$($latest.Minor).$($latest.Build + 1)"
}

function Build-Dev {
    $devVersion = if ($Version) { $Version } else { '1.0.0' }
    Invoke-Tests

    Write-Host '3/4 Compilando build de prueba (.NET 10)...' -ForegroundColor Cyan
    dotnet publish desktop\QuotaLab.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:DebugType=none "-p:Version=$devVersion"
    if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación de .NET.' }

    Write-Host '4/4 Actualizando Abrir QuotaLab.exe...' -ForegroundColor Cyan
    $published = Join-Path $root 'desktop\bin\Release\net10.0-windows\win-x64\publish\QuotaLab.exe'
    $target = Join-Path $root 'Abrir QuotaLab.exe'
    Copy-Item -LiteralPath $published -Destination $target -Force
    $legacyDevExe = Join-Path $root 'Abrir AI Usage Intelligence.exe'
    if (Test-Path -LiteralPath $legacyDevExe) {
        Remove-Item -LiteralPath $legacyDevExe -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Listo (prueba): $target" -ForegroundColor Green
}

function Build-Release {
    if (-not $Local) {
        if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
            throw 'Se requiere GitHub CLI (gh) autenticado para publicar un Release.'
        }
        $dirty = @(git -C $root status --porcelain)
        if ($dirty.Count -gt 0) {
            throw 'Hay cambios sin commitear. Commiteá y pusheá a GitHub antes de publicar un Release (o usá -Local para probar).'
        }
        $ahead = (git -C $root rev-list --count '@{u}..HEAD' 2>$null)
        if ($LASTEXITCODE -eq 0 -and [int]$ahead -gt 0) {
            throw "Tenés $ahead commit(s) sin subir. Corré 'git push' antes de publicar el Release."
        }
    }

    $releaseVersion = if ($Version) { $Version } else { Resolve-NextReleaseVersion }
    $tag = "v$releaseVersion"
    Write-Host "Preparando Release $tag..." -ForegroundColor Cyan

    Invoke-Tests

    $objRoot = [IO.Path]::GetFullPath((Join-Path $root 'desktop\obj'))
    $stage = [IO.Path]::GetFullPath((Join-Path $objRoot ('portable-' + [guid]::NewGuid().ToString('N'))))
    if (![IO.Path]::GetDirectoryName($stage).Equals($objRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Ruta temporal fuera del directorio de compilación.'
    }

    $archiveName = 'node-v24.23.0-win-x64.zip'
    $nodeSha256 = '7f8cb5585b380e593928948c25f94dedea987f5f5a8d51fbbf3b2a1511cc8772'
    $distributionName = 'QuotaLab-win-x64.exe'
    $maxPackageBytes = 512MB # Synced with AppUpdates.MaxPackageBytes (well under GitHub Releases' 2 GiB asset limit)

    try {
        Write-Host '3/4 Empaquetando colectores y Node.js portable...' -ForegroundColor Cyan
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

        $pocRoot = Join-Path $root 'poc'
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
            Copy-Item -LiteralPath (Join-Path $root "config\$name") -Destination $configDir
        }

        $bundle = Join-Path $stage 'portable.zip'
        [IO.Compression.ZipFile]::CreateFromDirectory($payload, $bundle, [IO.Compression.CompressionLevel]::Optimal, $false)

        Write-Host "4/4 Compilando portable $tag..." -ForegroundColor Cyan
        $published = Join-Path $stage 'publish'
        $project = Join-Path $root 'desktop\QuotaLab.csproj'
        dotnet publish $project -c Release -r win-x64 --self-contained -o $published "-p:Version=$releaseVersion" "-p:PortablePayload=$bundle" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
        if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación del ejecutable portable.' }

        $builtExe = Join-Path $published 'QuotaLab.exe'
        $stagedAsset = Join-Path $stage $distributionName
        [IO.File]::Move($builtExe, $stagedAsset)

        $sizeBytes = (Get-Item -LiteralPath $stagedAsset).Length
        $sizeMb = [math]::Round($sizeBytes / 1MB, 2)
        if ($sizeBytes -le 0 -or $sizeBytes -gt $maxPackageBytes) {
            throw "El ejecutable portable ($sizeMb MiB) supera el límite de 512 MiB del actualizador."
        }
        $sha256 = (Get-FileHash -LiteralPath $stagedAsset -Algorithm SHA256).Hash

        # Clean any legacy desktop\bin\Portable folder so big binaries never pile up inside the repo.
        $legacyPortable = Join-Path $root 'desktop\bin\Portable'
        if (Test-Path -LiteralPath $legacyPortable) {
            Remove-Item -LiteralPath $legacyPortable -Recurse -Force
        }

        $rootLocalPortable = Join-Path $root $distributionName
        if ($Local) {
            if (Test-Path -LiteralPath $rootLocalPortable) {
                [IO.File]::Replace($stagedAsset, $rootLocalPortable, [NullString]::Value)
            } else {
                [IO.File]::Move($stagedAsset, $rootLocalPortable)
            }
            Write-Host "Listo (portable local): $rootLocalPortable ($sizeMb MiB · SHA-256 $sha256)" -ForegroundColor Green
            return
        }

        Write-Host "Publicando Release $tag en GitHub ($sizeMb MiB · límite Releases 2048 MiB)..." -ForegroundColor Cyan
        gh release create $tag $stagedAsset --title "QuotaLab $tag" --generate-notes --latest
        if ($LASTEXITCODE -ne 0) { throw "Falló la publicación del Release $tag en GitHub." }

        # Remove any old local portable left in repo root so the repo stays clean.
        if (Test-Path -LiteralPath $rootLocalPortable) {
            Remove-Item -LiteralPath $rootLocalPortable -Force -ErrorAction SilentlyContinue
        }

        # Sync the installed external portable if present and not currently running.
        foreach ($installedCopy in @(
            (Join-Path $env:LOCALAPPDATA "Programs\QuotaLab\$distributionName"),
            (Join-Path $env:LOCALAPPDATA "Programs\AI Usage Intelligence\AI-Usage-Intelligence-win-x64.exe")
        )) {
            if (Test-Path -LiteralPath $installedCopy) {
                try {
                    Copy-Item -LiteralPath $stagedAsset -Destination $installedCopy -Force
                    Write-Host "Copia local actualizada: $installedCopy" -ForegroundColor DarkGray
                } catch {
                    Write-Host "Nota: la app instalada está abierta; podés actualizarla desde el botón 'Actualizar app'." -ForegroundColor Yellow
                }
            }
        }

        Write-Host "Release $tag publicado correctamente ($sizeMb MiB · SHA-256 $sha256)." -ForegroundColor Green
    } finally {
        if (Test-Path -LiteralPath $stage) {
            Remove-Item -LiteralPath $stage -Recurse -Force
        }
    }
}

Push-Location $root
try {
    if ($Mode -eq 'release') {
        Build-Release
    } else {
        Build-Dev
    }
} finally {
    Pop-Location
}
