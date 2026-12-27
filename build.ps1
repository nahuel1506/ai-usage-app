#Requires -Version 5.1
<#
.SYNOPSIS
    Script único de compilación para QuotaLab.

.DESCRIPTION
    Dos modos simples:
      .\build.ps1                             Build de prueba local (actualiza "Abrir QuotaLab.exe" en la raíz y corre smoke test de arranque).
      .\build.ps1 release [versión]           Compila el portable de Windows y lo publica como Release en GitHub
                                              (si omitís la versión, incrementa automáticamente la última publicada, ej. 1.0.1 -> 1.0.2).
      .\build.ps1 release -Local              Genera el portable en la raíz sin publicarlo en GitHub (para probar el .exe portable).
#>
param(
    [Parameter(Position = 0)]
    [ValidateSet('dev', 'release')]
    [string]$Mode = 'dev',

    [Parameter(Position = 1)]
    [ValidatePattern('^(\d+\.\d+\.\d+)?$')]
    [string]$Version = '',

    [ValidateSet('win-x64')]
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
    node --test "poc/*.test.mjs"
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas unitarias de Node.js.' }

    Write-Host '2/5 Ejecutando pruebas unitarias de benchmarks (Python)...' -ForegroundColor Cyan
    $python = Get-Command python -ErrorAction SilentlyContinue
    if (-not $python -or $python.Source -like '*\Microsoft\WindowsApps\python.exe') {
        $launcher = Get-Command py -ErrorAction SilentlyContinue
        if ($launcher) { $python = $launcher }
    }
    if ($python) {
        & $python -B -m unittest discover -s poc -p "test_*.py"
        if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas unitarias de Python.' }
    } else {
        Write-Host 'Python no encontrado en PATH; se omitieron las pruebas Python.' -ForegroundColor Yellow
    }
}

function Set-QuotaLabExecutable([string]$Source, [string]$Destination) {
    if (Test-Path -LiteralPath $Destination) {
        # ReplaceFile necesita un puntero nulo para omitir el archivo de respaldo.
        [IO.File]::Replace($Source, $Destination, [NullString]::Value)
    } else {
        [IO.File]::Move($Source, $Destination)
    }
}

function Invoke-SmokeTest([string]$ExePath) {
    Write-Host "5/5 Verificando arranque WPF (--smoke-test · $Runtime)..." -ForegroundColor Cyan
    $proc = Start-Process -FilePath $ExePath -ArgumentList '--smoke-test' -PassThru -Wait -WindowStyle Hidden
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
    Invoke-Tests

    Write-Host "3/5 Compilando build de prueba (.NET 10 · $Runtime)..." -ForegroundColor Cyan
    dotnet publish desktop\QuotaLab.csproj -c Release -r $Runtime --no-self-contained -p:PublishSingleFile=true -p:DebugType=none "-p:Version=$devVersion"
    if ($LASTEXITCODE -ne 0) { throw "Falló la compilación de .NET para $Runtime." }

    Write-Host "4/5 Preparando Abrir QuotaLab.exe..." -ForegroundColor Cyan
    $published = Join-Path $root "desktop\bin\Release\net10.0-windows\$Runtime\publish\QuotaLab.exe"
    $target = Join-Path $root 'Abrir QuotaLab.exe'
    $staged = Join-Path $root ("QuotaLab-{0}.exe" -f [guid]::NewGuid())
    try {
        Copy-Item -LiteralPath $published -Destination $staged
        Invoke-SmokeTest -ExePath $staged
        Set-QuotaLabExecutable -Source $staged -Destination $target
    } finally {
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged }
    }

    $legacyDevExe = Join-Path $root 'Abrir AI Usage Intelligence.exe'
    if (Test-Path -LiteralPath $legacyDevExe) {
        Remove-Item -LiteralPath $legacyDevExe -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Listo (prueba · $Runtime): $target" -ForegroundColor Green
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
    Write-Host "Preparando Release $tag ($Runtime)..." -ForegroundColor Cyan

    Invoke-Tests

    $objRoot = [IO.Path]::GetFullPath((Join-Path $root 'desktop\obj'))
    $stage = [IO.Path]::GetFullPath((Join-Path $objRoot ('portable-' + [guid]::NewGuid().ToString('N'))))
    if (![IO.Path]::GetDirectoryName($stage).Equals($objRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Ruta temporal fuera del directorio de compilación.'
    }

    $nodeVersion = 'v24.23.0'
    $nodeName = "node-$nodeVersion-$Runtime"
    $nodeSha256 = '7f8cb5585b380e593928948c25f94dedea987f5f5a8d51fbbf3b2a1511cc8772'
    $assetName = 'QuotaLab-win-x64.exe'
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

        $payload = Join-Path $stage 'payload'
        $nodeDir = Join-Path $payload 'runtime'
        New-Item -ItemType Directory -Path $nodeDir -Force | Out-Null

        Write-Host "3/5 Empaquetando colectores y Node.js $nodeVersion portable ($Runtime)..." -ForegroundColor Cyan
        $sourceZip = Join-Path $stage "$nodeName.zip"
        Invoke-WebRequest -Uri "https://nodejs.org/dist/$nodeVersion/$nodeName.zip" -UseBasicParsing -OutFile $sourceZip -TimeoutSec 180
        if ((Get-FileHash -LiteralPath $sourceZip -Algorithm SHA256).Hash -ine $nodeSha256) {
            throw "El archivo de Node.js ($Runtime) no coincide con el SHA-256 oficial."
        }

        $nodeArchive = [IO.Compression.ZipFile]::OpenRead($sourceZip)
        try {
            foreach ($name in @('node.exe', 'LICENSE')) {
                $entry = $nodeArchive.GetEntry("$nodeName/$name")
                if ($null -eq $entry) { throw "Falta $name en el archivo de Node.js ($Runtime)." }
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

        $bundle = Join-Path $stage 'portable.zip'
        [IO.Compression.ZipFile]::CreateFromDirectory($payload, $bundle, [IO.Compression.CompressionLevel]::Optimal, $false)

        Write-Host "4/5 Compilando portable $tag ($Runtime)..." -ForegroundColor Cyan
        $published = Join-Path $stage 'publish'
        $project = Join-Path $root 'desktop\QuotaLab.csproj'
        dotnet publish $project -c Release -r $Runtime --self-contained -o $published "-p:Version=$releaseVersion" "-p:PortablePayload=$bundle" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
        if ($LASTEXITCODE -ne 0) { throw "Falló la publicación del ejecutable portable ($Runtime)." }

        $builtExe = Join-Path $published 'QuotaLab.exe'
        $stagedAsset = Join-Path $stage $assetName
        [IO.File]::Move($builtExe, $stagedAsset)

        $sizeBytes = (Get-Item -LiteralPath $stagedAsset).Length
        $sizeMb = [math]::Round($sizeBytes / 1MB, 2)
        if ($sizeBytes -le 0 -or $sizeBytes -gt $maxPackageBytes) {
            throw "El ejecutable portable ($Runtime · $sizeMb MiB) supera el límite de 512 MiB del actualizador."
        }
        Invoke-SmokeTest -ExePath $stagedAsset
        $sha256 = (Get-FileHash -LiteralPath $stagedAsset -Algorithm SHA256).Hash

        $rootLocalPortable = Join-Path $root $assetName
        if ($Local) {
            Set-QuotaLabExecutable -Source $stagedAsset -Destination $rootLocalPortable
            Write-Host "Listo (portable local · $Runtime): $rootLocalPortable ($sizeMb MiB · SHA-256 $sha256)" -ForegroundColor Green
            return
        }

        Write-Host "Publicando Release $tag en GitHub ($assetName)..." -ForegroundColor Cyan
        gh release create $tag $stagedAsset --title "QuotaLab $tag" --generate-notes --latest
        if ($LASTEXITCODE -ne 0) { throw "Falló la publicación del Release $tag en GitHub." }

        if (Test-Path -LiteralPath $rootLocalPortable) {
            Remove-Item -LiteralPath $rootLocalPortable -Force -ErrorAction SilentlyContinue
        }
        $installedTargets = @(
            (Join-Path $env:LOCALAPPDATA "Programs\QuotaLab\$assetName")
            (Join-Path $env:LOCALAPPDATA 'Programs\AI Usage Intelligence\AI-Usage-Intelligence-win-x64.exe')
        )
        foreach ($installedCopy in $installedTargets) {
            if (Test-Path -LiteralPath $installedCopy) {
                try {
                    Copy-Item -LiteralPath $stagedAsset -Destination $installedCopy -Force
                    Write-Host "Copia local actualizada: $installedCopy" -ForegroundColor DarkGray
                } catch {
                    Write-Host "Nota: la app instalada está abierta. Podés actualizarla desde el botón 'Actualizar app'." -ForegroundColor Yellow
                }
            }
        }
        Write-Host "Release $tag publicado ($Runtime · $sizeMb MiB · SHA-256 $sha256)." -ForegroundColor Green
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
