# Starts the real app window, sends mouse and keyboard input to it, and checks it. Do not touch the machine while this runs.
param(
    [ValidateRange(1, 20)][int]$Trials = 1,
    [string]$OutputDirectory = ('artifacts/startup-check-' + [Guid]::NewGuid().ToString('N')),
    [string]$Only,
    [switch]$List
)
$ErrorActionPreference = 'Stop'
$scenarios = [ordered]@{
    'left' = @('Left')
    'top' = @('Top')
    'libghostty' = @('Left', '--libghostty')
    'tab-title' = @('Left', '--tab-title')
    'program-activity' = @('Left', '--program-activity')
    'taskbar-preview' = @('Top', '--taskbar-preview')
}
$names = @($scenarios.Keys | Where-Object { -not $Only -or $_ -eq $Only })
if ($names.Count -eq 0) { throw "No startup check is named <$Only>. Use one of: $($scenarios.Keys -join ', ')." }
if ($List) { return $names }

$root = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath($OutputDirectory, $root)
New-Item -ItemType Directory -Force $output | Out-Null
if (Get-ChildItem -LiteralPath $output) { throw 'Use an empty output directory.' }
& dotnet build (Join-Path $root 'src/AgentTerm.App/AgentTerm.App.csproj') -c Release `
    -p:Platform=x64 -p:StartupSmoke=true --artifacts-path (Join-Path $output 'build')
if ($LASTEXITCODE -ne 0) { throw 'Startup smoke build failed.' }
$executable = Join-Path $output 'build/bin/AgentTerm.App/release_win-x64/AgentTerm.App.exe'
$failed = [Collections.Generic.List[string]]::new()
foreach ($trial in 1..$Trials) {
    foreach ($name in $names) {
        Write-Host "RUN  $name trial $trial"
        $report = Join-Path $output "$name-$trial.txt"
        $start = [Diagnostics.ProcessStartInfo]::new($executable)
        $start.UseShellExecute = $false
        $start.WorkingDirectory = $root
        $start.ArgumentList.Add($report)
        foreach ($argument in $scenarios[$name]) { $start.ArgumentList.Add($argument) }
        $process = [Diagnostics.Process]::Start($start)
        try {
            if (-not $process.WaitForExit(120000)) {
                $process.Kill($true)
                if (-not $process.WaitForExit(5000)) {
                    throw "$name trial $trial did not exit after termination. Stopping startup checks."
                }
                $failed.Add("$name trial $trial exceeded two minutes.")
            } elseif ($process.ExitCode -ne 0) {
                $failed.Add("$name trial $trial ended with exit code $($process.ExitCode). Inspect $report.")
            } elseif (!(Test-Path -LiteralPath $report -PathType Leaf) -or (Get-Item -LiteralPath $report).Length -eq 0) {
                $failed.Add("$name trial $trial exited without a report.")
            }
        } finally { $process.Dispose() }
        if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report }
    }
}
if ($failed.Count -gt 0) {
    foreach ($entry in $failed) { Write-Host "FAILED $entry" }
    throw "$($failed.Count) of $($names.Count * $Trials) startup checks failed."
}
