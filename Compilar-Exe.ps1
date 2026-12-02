<#
.SYNOPSIS
    Compila Auditor-Disco.exe nativo en C# puro (sin PowerShell embebido).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$raiz = $PSScriptRoot
$fuentes = @(Get-ChildItem (Join-Path $raiz 'src\*.cs') | ForEach-Object { $_.FullName })
$salidaExe = Join-Path $raiz 'Auditor-Disco.exe'

if (-not $fuentes.Count) { throw "No se encuentran archivos .cs en $raiz\src" }

$csc = Get-ChildItem "$env:WINDIR\Microsoft.NET\Framework64\v4.0*\csc.exe", "$env:WINDIR\Microsoft.NET\Framework\v4.0*\csc.exe" -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName

if (-not $csc) { throw 'No se encontró csc.exe (.NET Framework 4.x).' }

Write-Host "Compilando $salidaExe (C# nativo)..." -ForegroundColor Cyan
& $csc /nologo /optimize+ /target:exe /platform:anycpu /utf8output /r:System.Management.dll /r:System.ServiceProcess.dll /out:$salidaExe @fuentes
if ($LASTEXITCODE -ne 0) { throw "Error de compilación (código $LASTEXITCODE)." }

$info = Get-Item -LiteralPath $salidaExe
Write-Host ("Listo: {0} ({1:N0} KB)" -f $info.FullName, ($info.Length / 1KB)) -ForegroundColor Green
