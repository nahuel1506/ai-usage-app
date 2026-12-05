#Requires -Version 5.1
<#
.SYNOPSIS
    Ejecuta pruebas unitarias (Node.js y Python), compila la app WPF (.NET 10) y actualiza "Abrir AI Usage Intelligence.exe".
#>
param(
    [switch]$Portable,
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '1.0.0',
    [switch]$PublishRelease
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $root

try {
    Write-Host '1/4 Ejecutando pruebas unitarias (Node.js)...' -ForegroundColor Cyan
    node --test poc/poc.test.mjs poc/antigravity.test.mjs poc/pricing.test.mjs poc/architecture.test.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas unitarias de Node.js.' }

    Write-Host '2/4 Ejecutando pruebas unitarias de benchmarks (Python)...' -ForegroundColor Cyan
    $python = Get-Command python -ErrorAction SilentlyContinue
    if ($python) {
        python -B -m unittest poc/test_benchmarks.py
        if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas unitarias de Python.' }
    } else {
        Write-Host 'Python no encontrado en PATH; se omitieron las pruebas de adaptadores Python.' -ForegroundColor Yellow
    }

    if ($Portable) {
        & (Join-Path $root 'build-portable.ps1') -Version $Version -PublishRelease:$PublishRelease
        return
    }

    Write-Host '3/4 Compilando y publicando app de escritorio (.NET 10)...' -ForegroundColor Cyan
    dotnet publish desktop\AiUsageIntelligence.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:DebugType=none "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación de .NET.' }

    Write-Host '4/4 Actualizando Abrir AI Usage Intelligence.exe...' -ForegroundColor Cyan
    $published = Join-Path $root 'desktop\bin\Release\net10.0-windows\win-x64\publish\AI Usage Intelligence.exe'
    $target = Join-Path $root 'Abrir AI Usage Intelligence.exe'
    Copy-Item $published $target -Force
    Write-Host "Listo: $target actualizado correctamente." -ForegroundColor Green
}
finally {
    Pop-Location
}
