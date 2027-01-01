# Runs the "Repair Windows system files" fix for real, with Microsoft's DISM and SFC.
# It can take 20 minutes and may change system files, so it only runs on GitHub's throwaway machines.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This check repairs Windows for real. It only runs on GitHub Actions.' }

$exe = Join-Path (Split-Path $PSScriptRoot -Parent) 'build\AMDDriverDoctor.exe'
$run = [guid]::NewGuid().ToString('N')
$file = Join-Path $env:ProgramData "AMDDriverDoctor\runs\$run.json"

$process = Start-Process $exe -ArgumentList '--helper', 'apply', $run, 'repair-windows' -PassThru
$null = $process.Handle
$steps = New-Object Collections.Generic.List[string]
while (-not $process.WaitForExit(500)) {
    try { $step = (Get-Content $file -Raw -ErrorAction Stop | ConvertFrom-Json).Step } catch { continue }
    if ($step -and -not $steps.Contains($step)) { $steps.Add($step); Write-Host $step }
}

if ($process.ExitCode -ne 0) { throw "The helper stopped with code $($process.ExitCode)." }
$report = Get-Content $file -Raw | ConvertFrom-Json
if (-not $report.Finished -or $report.Error) { throw "The report isn't complete. $($report.Error)" }
$result = $report.Results[0]
Write-Host "$($result.StateName): $($result.Message)"
if (-not ($steps -match '^Checking system files: \d+%$')) { throw 'No progress was read from SFC.' }
# The machine's own health is not under test, but the answer has to be one the app understood.
if ($result.Message -like 'The repair tools finished.*') { throw "SFC's answer wasn't recognised." }
