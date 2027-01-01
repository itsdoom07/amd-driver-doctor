# Shared by build.ps1 and test.ps1.

function Invoke-Compiler {
    param(
        [Parameter(Mandatory)] [string]$Output,
        [Parameter(Mandatory)] [string]$Target,
        [Parameter(Mandatory)] [string]$Main,
        [Parameter(Mandatory)] [string[]]$Folders,
        [string]$Icon
    )

    $root = Split-Path $PSScriptRoot -Parent
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
    if (-not (Test-Path $compiler)) { throw "The .NET Framework compiler is missing: $compiler" }

    $sources = foreach ($folder in $Folders) {
        Get-ChildItem (Join-Path $root $folder) -Filter *.cs -Recurse | Sort-Object FullName | ForEach-Object { $_.FullName }
    }
    $references = @(
        'System.dll', 'System.Core.dll', 'System.Management.dll', 'System.Runtime.Serialization.dll',
        'System.Xml.dll', 'System.Xaml.dll', 'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll'
    ) | ForEach-Object { Join-Path $framework $_ }

    New-Item -ItemType Directory -Force (Split-Path $Output -Parent) | Out-Null
    $lines = @('/nologo', "/target:$Target", '/platform:x64', '/optimize+', '/warn:4', '/warnaserror+', '/utf8output',
        "/main:$Main", "/out:`"$Output`"")
    $lines += $references | ForEach-Object { "/reference:`"$_`"" }
    $lines += Get-ChildItem (Join-Path $root 'src') -Filter *.xaml -Recurse | ForEach-Object { "/resource:`"$($_.FullName)`",$($_.Name)" }
    $manifest = Join-Path $root 'src\app.manifest'
    if (Test-Path $manifest) { $lines += "/win32manifest:`"$manifest`"" }
    if ($Icon) { $lines += "/win32icon:`"$Icon`"", "/resource:`"$Icon`",app.ico" }
    $lines += $sources | ForEach-Object { "`"$_`"" }

    # A response file avoids the command line length limit.
    $response = [IO.Path]::ChangeExtension($Output, '.rsp')
    [IO.File]::WriteAllLines($response, [string[]]$lines, (New-Object Text.UTF8Encoding $true))
    & $compiler /noconfig "@$response"
    if ($LASTEXITCODE -ne 0) { throw "The build failed with code $LASTEXITCODE." }
}
