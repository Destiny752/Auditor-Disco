<#
.SYNOPSIS
    Compila Auditor-Disco.exe embebiendo AuditorDisco.ps1 como recurso independiente.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$raiz = $PSScriptRoot
$scriptPs1 = Join-Path $raiz 'AuditorDisco.ps1'
$launcherCs = Join-Path $raiz 'build\Launcher.cs'
$salidaExe = Join-Path $raiz 'Auditor-Disco.exe'

if (-not (Test-Path -LiteralPath $scriptPs1)) { throw "No se encuentra $scriptPs1" }
if (-not (Test-Path -LiteralPath $launcherCs)) { throw "No se encuentra $launcherCs" }

$csc = Get-ChildItem "$env:WINDIR\Microsoft.NET\Framework64\v4.0*\csc.exe", "$env:WINDIR\Microsoft.NET\Framework\v4.0*\csc.exe" -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $csc) { throw 'No se encontró csc.exe (.NET Framework 4.x).' }

Write-Host "Compilando $salidaExe..." -ForegroundColor Cyan
& $csc /nologo /optimize+ /target:exe /platform:anycpu /out:$salidaExe /resource:"$scriptPs1,AuditorDisco.ps1" $launcherCs
if ($LASTEXITCODE -ne 0) { throw "Error de compilación (código $LASTEXITCODE)." }

$info = Get-Item -LiteralPath $salidaExe
Write-Host ("Listo: {0} ({1:N0} KB)" -f $info.FullName, ($info.Length / 1KB)) -ForegroundColor Green
