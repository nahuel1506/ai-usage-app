#Requires -Version 5.1
<#
.SYNOPSIS
    Script único de compilación para QuotaLab.

.DESCRIPTION
    Dos modos simples:
      .\build.ps1                             Build de prueba local (actualiza "Abrir QuotaLab.exe" en la raíz y corre smoke test de arranque).
      .\build.ps1 -Runtime win-arm64          Build de prueba local para Windows ARM64.
      .\build.ps1 release [versión]           Compila el portable de Windows y lo publica como Release en GitHub
                                              (si omitís la versión, incrementa automáticamente la última publicada, ej. 1.0.1 -> 1.0.2).
      .\build.ps1 release -Runtime all        Compila y publica ambos portables (win-x64 y win-arm64).
      .\build.ps1 release -Local              Genera el portable en la raíz sin publicarlo en GitHub (para probar el .exe portable).
#>
param(
    [Parameter(Position = 0)]
    [ValidateSet('dev', 'release')]
    [string]$Mode = 'dev',

    [Parameter(Position = 1)]
    [ValidatePattern('^(\d+\.\d+\.\d+)?$')]
    [string]$Version = '',

    [ValidateSet('win-x64', 'win-arm64', 'all')]
    [string]$Runtime = 'win-x64',

    [switch]$Local
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

function Invoke-Tests {
    dotnet run --project tests\QuotaLab.UiChecks\QuotaLab.UiChecks.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas de integración de escritorio.' }
    Write-Host '1/5 Ejecutando pruebas unitarias (Node.js)...' -ForegroundColor Cyan
    node --test poc/activity-windows.test.mjs poc/analysis-scopes.test.mjs poc/model-history.test.mjs poc/measurements.test.mjs poc/poc.test.mjs poc/antigravity.test.mjs poc/claude.test.mjs poc/pricing.test.mjs poc/architecture.test.mjs poc/skill-usage.test.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas unitarias de Node.js.' }

    Write-Host '2/5 Ejecutando pruebas unitarias de benchmarks (Python)...' -ForegroundColor Cyan
    $python = Get-Command python -ErrorAction SilentlyContinue
    if (-not $python -or $python.Source -like '*\Microsoft\WindowsApps\python.exe') {
        $launcher = Get-Command py -ErrorAction SilentlyContinue
        if ($launcher) { $python = $launcher }
    }
    if ($python) {
        & $python -B -m unittest poc/test_benchmarks.py poc/test_optimization.py poc/test_hard51.py poc/test_lab_snapshot.py poc/test_laboratory.py poc/test_lab_preview.py `
            poc/test_lab_evidence.py poc/test_lab_protocol.py poc/test_lab_method.py poc/test_lab_session.py
        if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas unitarias de Python.' }
    } else {
        Write-Host 'Python no encontrado en PATH; se omitieron las pruebas Python.' -ForegroundColor Yellow
    }
}

function Can-RunLocally([string]$Rid) {
    $hostArch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    if ($Rid -eq 'win-x64') {
        return ($hostArch -eq [System.Runtime.InteropServices.Architecture]::X64 -or $hostArch -eq [System.Runtime.InteropServices.Architecture]::Arm64)
    }
    if ($Rid -eq 'win-arm64') {
        return ($hostArch -eq [System.Runtime.InteropServices.Architecture]::Arm64)
    }
    return $false
}

function Invoke-SmokeTest([string]$ExePath, [string]$Rid) {
    if (-not (Can-RunLocally $Rid)) {
        Write-Host "Smoke test omitido para $Rid (arquitectura de host distinta)." -ForegroundColor Yellow
        return
    }
    Write-Host "5/5 Verificando arranque WPF (--smoke-test · $Rid)..." -ForegroundColor Cyan
    $proc = Start-Process -FilePath $ExePath -ArgumentList '--smoke-test' -PassThru -Wait -NoNewWindow
    if ($proc.ExitCode -ne 0) {
        throw "Falló el smoke test de arranque de $ExePath (código $($proc.ExitCode)). Revisá %LOCALAPPDATA%\QuotaLab\crash.log."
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
    $devVersion = $Version
    if (-not $devVersion -and (Get-Command git -ErrorAction SilentlyContinue)) {
        try {
            $baseTag = git -C $root describe --tags --abbrev=0 --match 'v[0-9]*' 2>$null
            if ($baseTag -match '^v(\d+\.\d+\.\d+)$') { $devVersion = $Matches[1] }
        } catch { Write-Verbose 'No se encontró una etiqueta de versión local.' }
    }
    if (-not $devVersion) { $devVersion = '1.0.0' }
    $rids = if ($Runtime -eq 'all') { @('win-x64', 'win-arm64') } else { @($Runtime) }
    Invoke-Tests

    foreach ($rid in $rids) {
        Write-Host "3/5 Compilando build de prueba (.NET 10 · $rid)..." -ForegroundColor Cyan
        dotnet publish desktop\QuotaLab.csproj -c Release -r $rid --no-self-contained -p:PublishSingleFile=true -p:DebugType=none "-p:Version=$devVersion"
        if ($LASTEXITCODE -ne 0) { throw "Falló la compilación de .NET para $rid." }

        $exeLabel = if ($rid -eq 'win-x64') { 'Abrir QuotaLab.exe' } else { "Abrir QuotaLab ($rid).exe" }
        Write-Host "4/5 Actualizando $exeLabel..." -ForegroundColor Cyan
        $published = Join-Path $root "desktop\bin\Release\net10.0-windows\$rid\publish\QuotaLab.exe"
        $target = Join-Path $root $exeLabel
        # Windows can keep the previous executable mapped while QuotaLab is in the tray.
        $staged = Join-Path $root ("QuotaLab-{0}.exe" -f [guid]::NewGuid())
        try {
            Copy-Item -LiteralPath $published -Destination $staged
            if (Test-Path -LiteralPath $target) {
                [IO.File]::Replace($staged, $target, "$staged.bak")
                Remove-Item -LiteralPath "$staged.bak" -ErrorAction SilentlyContinue
            } else {
                Move-Item -LiteralPath $staged -Destination $target
            }
        } finally {
            if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
        }
        if ($rid -eq 'win-x64') {
            $legacyDevExe = Join-Path $root 'Abrir AI Usage Intelligence.exe'
            if (Test-Path -LiteralPath $legacyDevExe) {
                Remove-Item -LiteralPath $legacyDevExe -Force -ErrorAction SilentlyContinue
            }
        }
        Invoke-SmokeTest -ExePath $target -Rid $rid
        Write-Host "Listo (prueba · $rid): $target" -ForegroundColor Green
    }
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
    $rids = if ($Runtime -eq 'all') { @('win-x64', 'win-arm64') } else { @($Runtime) }
    Write-Host "Preparando Release $tag ($($rids -join ', '))..." -ForegroundColor Cyan

    Invoke-Tests

    $objRoot = [IO.Path]::GetFullPath((Join-Path $root 'desktop\obj'))
    $stage = [IO.Path]::GetFullPath((Join-Path $objRoot ('portable-' + [guid]::NewGuid().ToString('N'))))
    if (![IO.Path]::GetDirectoryName($stage).Equals($objRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Ruta temporal fuera del directorio de compilación.'
    }

    $nodeVersion = 'v24.23.0'
    $nodeTargets = @{
        'win-x64' = @{
            Archive = "node-$nodeVersion-win-x64.zip"
            RootDir = "node-$nodeVersion-win-x64"
            Sha256  = '7f8cb5585b380e593928948c25f94dedea987f5f5a8d51fbbf3b2a1511cc8772'
            Asset   = 'QuotaLab-win-x64.exe'
        }
        'win-arm64' = @{
            Archive = "node-$nodeVersion-win-arm64.zip"
            RootDir = "node-$nodeVersion-win-arm64"
            Sha256  = 'aae1d7736df4a9ba8d29aa4e15690b067f3444d19c1988ffddc9edfa7e9fc348'
            Asset   = 'QuotaLab-win-arm64.exe'
        }
    }
    $maxPackageBytes = 512MB # Synced with AppUpdates.MaxPackageBytes (well under GitHub Releases' 2 GiB asset limit)

    try {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $pocRoot = Join-Path $root 'poc'
        $collectorSources = @(Get-ChildItem -LiteralPath $pocRoot -File | Where-Object {
            $_.Extension -in '.mjs', '.py' -and $_.Name -notlike '*.test.mjs' -and $_.Name -notlike 'test_*.py'
        })
        foreach ($subdirectory in @('analytics', 'benchmarks', 'providers', 'shared')) {
            $collectorSources += Get-ChildItem -LiteralPath (Join-Path $pocRoot $subdirectory) -Recurse -File |
                Where-Object { $_.Extension -in '.mjs', '.py' }
        }

        $builtAssets = @()
        foreach ($rid in $rids) {
            $targetInfo = $nodeTargets[$rid]
            $ridStage = Join-Path $stage $rid
            $payload = Join-Path $ridStage 'payload'
            $nodeDir = Join-Path $payload 'runtime'
            New-Item -ItemType Directory -Path $nodeDir -Force | Out-Null

            Write-Host "3/5 Empaquetando colectores y Node.js $nodeVersion portable ($rid)..." -ForegroundColor Cyan
            $sourceZip = Join-Path $ridStage $targetInfo.Archive
            Invoke-WebRequest -Uri "https://nodejs.org/dist/$nodeVersion/$($targetInfo.Archive)" -UseBasicParsing -OutFile $sourceZip -TimeoutSec 180
            if ((Get-FileHash -LiteralPath $sourceZip -Algorithm SHA256).Hash -ine $targetInfo.Sha256) {
                throw "El archivo de Node.js ($rid) no coincide con el SHA-256 oficial."
            }

            $nodeArchive = [IO.Compression.ZipFile]::OpenRead($sourceZip)
            try {
                foreach ($name in @('node.exe', 'LICENSE')) {
                    $entry = $nodeArchive.GetEntry("$($targetInfo.RootDir)/$name")
                    if ($null -eq $entry) { throw "Falta $name en el archivo de Node.js ($rid)." }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $nodeDir $name))
                }
            } finally {
                $nodeArchive.Dispose()
            }

            foreach ($source in $collectorSources) {
                $relative = $source.FullName.Substring($pocRoot.Length + 1)
                $target = Join-Path (Join-Path $payload 'poc') $relative
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
                Copy-Item -LiteralPath $source.FullName -Destination $target
            }

            $configDir = Join-Path $payload 'config'
            New-Item -ItemType Directory -Path $configDir | Out-Null
            foreach ($cfgFile in Get-ChildItem -LiteralPath (Join-Path $root 'config') -Filter '*.json' -File) {
                Copy-Item -LiteralPath $cfgFile.FullName -Destination $configDir
            }

            $bundle = Join-Path $ridStage 'portable.zip'
            [IO.Compression.ZipFile]::CreateFromDirectory($payload, $bundle, [IO.Compression.CompressionLevel]::Optimal, $false)

            Write-Host "4/5 Compilando portable $tag ($rid)..." -ForegroundColor Cyan
            $published = Join-Path $ridStage 'publish'
            $project = Join-Path $root 'desktop\QuotaLab.csproj'
            dotnet publish $project -c Release -r $rid --self-contained -o $published "-p:Version=$releaseVersion" "-p:PortablePayload=$bundle" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
            if ($LASTEXITCODE -ne 0) { throw "Falló la publicación del ejecutable portable ($rid)." }

            $builtExe = Join-Path $published 'QuotaLab.exe'
            $stagedAsset = Join-Path $stage $targetInfo.Asset
            [IO.File]::Move($builtExe, $stagedAsset)

            $sizeBytes = (Get-Item -LiteralPath $stagedAsset).Length
            $sizeMb = [math]::Round($sizeBytes / 1MB, 2)
            if ($sizeBytes -le 0 -or $sizeBytes -gt $maxPackageBytes) {
                throw "El ejecutable portable ($rid · $sizeMb MiB) supera el límite de 512 MiB del actualizador."
            }
            Invoke-SmokeTest -ExePath $stagedAsset -Rid $rid
            $sha256 = (Get-FileHash -LiteralPath $stagedAsset -Algorithm SHA256).Hash
            $builtAssets += [pscustomobject]@{
                Rid    = $rid
                Asset  = $targetInfo.Asset
                Path   = $stagedAsset
                SizeMb = $sizeMb
                Sha256 = $sha256
            }
        }

        # Clean any legacy desktop\bin\Portable folder so big binaries never pile up inside the repo.
        $legacyPortable = Join-Path $root 'desktop\bin\Portable'
        if (Test-Path -LiteralPath $legacyPortable) {
            Remove-Item -LiteralPath $legacyPortable -Recurse -Force
        }

        if ($Local) {
            foreach ($item in $builtAssets) {
                $rootLocalPortable = Join-Path $root $item.Asset
                if (Test-Path -LiteralPath $rootLocalPortable) {
                    [IO.File]::Replace($item.Path, $rootLocalPortable, [NullString]::Value)
                } else {
                    [IO.File]::Move($item.Path, $rootLocalPortable)
                }
                Write-Host "Listo (portable local · $($item.Rid)): $rootLocalPortable ($($item.SizeMb) MiB · SHA-256 $($item.Sha256))" -ForegroundColor Green
            }
            return
        }

        $assetPaths = @($builtAssets | ForEach-Object { $_.Path })
        Write-Host "Publicando Release $tag en GitHub ($($builtAssets.Count) artefacto(s))..." -ForegroundColor Cyan
        gh release create $tag @assetPaths --title "QuotaLab $tag" --generate-notes --latest
        if ($LASTEXITCODE -ne 0) { throw "Falló la publicación del Release $tag en GitHub." }

        foreach ($item in $builtAssets) {
            $rootLocalPortable = Join-Path $root $item.Asset
            if (Test-Path -LiteralPath $rootLocalPortable) {
                Remove-Item -LiteralPath $rootLocalPortable -Force -ErrorAction SilentlyContinue
            }
            $installedTargets = @((Join-Path $env:LOCALAPPDATA "Programs\QuotaLab\$($item.Asset)"))
            if ($item.Rid -eq 'win-x64') {
                $installedTargets += (Join-Path $env:LOCALAPPDATA "Programs\AI Usage Intelligence\AI-Usage-Intelligence-win-x64.exe")
            }
            foreach ($installedCopy in $installedTargets) {
                if (Test-Path -LiteralPath $installedCopy) {
                    try {
                        Copy-Item -LiteralPath $item.Path -Destination $installedCopy -Force
                        Write-Host "Copia local actualizada: $installedCopy" -ForegroundColor DarkGray
                    } catch {
                        Write-Host "Nota: la app instalada está abierta; podés actualizarla desde el botón 'Actualizar app'." -ForegroundColor Yellow
                    }
                }
            }
            Write-Host "Release $tag publicado ($($item.Rid) · $($item.SizeMb) MiB · SHA-256 $($item.Sha256))." -ForegroundColor Green
        }
    } finally {
        if (Test-Path -LiteralPath $stage) {
            Remove-Item -LiteralPath $stage -Recurse -Force
        }
    }
}

Push-Location $root
$originalPath = $env:PATH
try {
    $nodeDir = Join-Path $env:LOCALAPPDATA 'QuotaLab-Runtimes\node'
    if (Test-Path (Join-Path $nodeDir 'node.exe')) {
        $env:PATH = "$nodeDir;$originalPath"
    }
    if ($Mode -eq 'release') {
        Build-Release
    } else {
        Build-Dev
    }
} finally {
    $env:PATH = $originalPath
    Pop-Location
}
