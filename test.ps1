# Builds and runs the tests with the C# compiler that is part of Windows.
# They don't touch your driver or Windows settings. One test uses a throwaway key under HKCU\Software.
#   .\test.ps1            runs everything
#   .\test.ps1 Engine     runs tests whose name contains "Engine"
param([string]$Filter = '')

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tools\compiler.ps1')

$output = Join-Path $PSScriptRoot 'build\tests.exe'
Invoke-Compiler -Output $output -Target 'exe' -Main 'AmdDriverDoctor.Tests.TestRunner' -Folders 'src', 'tests'
& $output $Filter
exit $LASTEXITCODE
