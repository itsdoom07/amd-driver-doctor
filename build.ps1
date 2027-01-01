# Builds AMDDriverDoctor.exe with the C# compiler that is part of Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tools\compiler.ps1')

$output = Join-Path $PSScriptRoot 'build\AMDDriverDoctor.exe'
$icon = Join-Path $PSScriptRoot 'src\app.ico'
Invoke-Compiler -Output $output -Target 'winexe' -Main 'AmdDriverDoctor.Program' -Folders 'src' -Icon $icon
$hash = (Get-FileHash $output -Algorithm SHA256).Hash
Write-Host "Built $output"
Write-Host "SHA-256 $hash"
