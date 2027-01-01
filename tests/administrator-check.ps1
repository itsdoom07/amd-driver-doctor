# Applies and undoes the PC-wide fixes for real, through the built exe.
# It changes Windows settings, so it only runs on GitHub's throwaway machines, which are administrators.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This check changes real Windows settings. It only runs on GitHub Actions.' }

$exe = Join-Path (Split-Path $PSScriptRoot -Parent) 'build\AMDDriverDoctor.exe'
$data = Join-Path $env:ProgramData 'AMDDriverDoctor'
$graphics = 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers'
$desktop = 'HKLM:\SOFTWARE\Microsoft\Windows\Dwm'
$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'

function Get-Setting($path, $name) { (Get-ItemProperty $path -Name $name -ErrorAction SilentlyContinue).$name }
function Assert-Equal($expected, $actual, $what) {
    if ("$expected" -ne "$actual") { throw "${what}: expected '$expected' but got '$actual'" }
    Write-Host "ok  $what"
}
function Get-Settings {
    [ordered]@{
        OverlayTestMode = Get-Setting $desktop 'OverlayTestMode'
        DisableOverlays = Get-Setting $graphics 'DisableOverlays'
        HwSchMode       = Get-Setting $graphics 'HwSchMode'
        TdrDelay        = Get-Setting $graphics 'TdrDelay'
        ExcludeDrivers  = Get-Setting $policy 'ExcludeWUDriversInQualityUpdate'
    }
}
function Invoke-Helper([string[]]$arguments) {
    $run = [guid]::NewGuid().ToString('N')
    $all = @('--helper', $arguments[0], $run) + $arguments[1..($arguments.Count - 1)]
    $process = Start-Process $exe -ArgumentList $all -PassThru -Wait
    $file = Join-Path $data "runs\$run.json"
    $report = if (Test-Path $file) { Get-Content $file -Raw | ConvertFrom-Json }
    [pscustomobject]@{ ExitCode = $process.ExitCode; Report = $report }
}

# A folder that belongs to a normal user is refused, and nothing changes.
New-Item -ItemType Directory -Force (Join-Path $data 'backups') | Out-Null
icacls $data /setowner $env:USERNAME /T | Out-Null
$refused = Invoke-Helper 'apply', 'overlay-off'
Assert-Equal 1 $refused.ExitCode 'a folder owned by a user is refused'
Assert-Equal '' (Get-Setting $desktop 'OverlayTestMode') 'nothing changed after that'

# A folder that administrators own, but everyone can write to, gets the right permissions back.
icacls $data /setowner '*S-1-5-32-544' /T | Out-Null
icacls $data /grant '*S-1-5-32-545:(OI)(CI)F' /T | Out-Null

Set-ItemProperty $graphics -Name TdrDelay -Value 60 -Type DWord
$before = Get-Settings

$bad = Invoke-Helper 'apply', 'not-a-fix'
Assert-Equal 2 $bad.ExitCode 'an unknown fix is refused'

$apply = Invoke-Helper 'apply', 'overlay-off,timeout-reset,scheduling-on,keep-driver'
Assert-Equal 0 $apply.ExitCode 'the helper finishes'
Assert-Equal $true $apply.Report.Finished 'the report is complete'
Assert-Equal 4 $apply.Report.Results.Count 'four results'
foreach ($result in $apply.Report.Results) { Assert-Equal 'Done' $result.StateName $result.FixId }
Assert-Equal 5 (Get-Setting $desktop 'OverlayTestMode') 'OverlayTestMode'
Assert-Equal 1 (Get-Setting $graphics 'DisableOverlays') 'DisableOverlays'
Assert-Equal 2 (Get-Setting $graphics 'HwSchMode') 'HwSchMode'
Assert-Equal '' (Get-Setting $graphics 'TdrDelay') 'TdrDelay is removed'
Assert-Equal 1 (Get-Setting $policy 'ExcludeWUDriversInQualityUpdate') 'driver updates are excluded'

foreach ($folder in $data, (Join-Path $data 'backups'), (Join-Path $data 'runs')) {
    $writers = (Get-Acl $folder).Access | Where-Object {
        $_.AccessControlType -eq 'Allow' -and ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::WriteData)
    } | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique
    Assert-Equal 'S-1-5-18 S-1-5-32-544' ($writers -join ' ') "only administrators can write to $(Split-Path $folder -Leaf)"
}

$backup = Get-ChildItem (Join-Path $data 'backups') -Filter *.json
Assert-Equal 1 @($backup).Count 'one backup'
$undo = Invoke-Helper 'undo', $backup.BaseName
Assert-Equal 0 $undo.ExitCode 'undo finishes'
Assert-Equal 0 $undo.Report.Undo.Errors.Count 'undo has no errors'
$after = Get-Settings
foreach ($name in $before.Keys) { Assert-Equal $before[$name] $after[$name] "$name is back to how it was" }

$again = Invoke-Helper 'undo', $backup.BaseName
if (-not $again.Report.Error) { throw 'A second undo should be refused.' }
Write-Host 'ok  a second undo is refused'
Write-Host 'The administrator step works.'
