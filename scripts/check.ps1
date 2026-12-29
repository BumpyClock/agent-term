# -Desktop adds the checks that open windows and send real mouse and keyboard input. Do not touch the machine while they run.
param([switch]$Desktop)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$failed = [Collections.Generic.List[string]]::new()
$skipped = [Collections.Generic.List[string]]::new()

function Invoke-Check([string]$Name, [scriptblock]$Command) {
    Write-Host "==> $Name"
    try {
        $global:LASTEXITCODE = 0
        & $Command | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "exit code $LASTEXITCODE" }
    } catch {
        Write-Host "FAILED ${Name}: $_"
        $failed.Add("${Name}: $_")
    }
}

function Invoke-Project([string]$Project, [string]$Name = $Project, [string[]]$Arguments = @()) {
    Invoke-Check $Name { & dotnet run --project "tests/AgentTerm.$Project/AgentTerm.$Project.csproj" -c Release -- @Arguments }
}

Push-Location $root
try {
    & (Join-Path $PSScriptRoot 'build-native.ps1')
    Invoke-Check 'App build' { & dotnet build 'src/AgentTerm.App/AgentTerm.App.csproj' -c Release -p:Platform=x64 }

    foreach ($project in 'PerformanceCapture.Smoke', 'Terminal.Smoke', 'ConPty.Smoke', 'Renderer.Smoke', 'Agents.Smoke', 'Copilot.Smoke') {
        Invoke-Project $project
    }

    if ($Desktop) {
        Invoke-Project 'Icons.Smoke'
        Invoke-Project 'AgentUi.Smoke'
        Invoke-Project 'Renderer.Perf'
        # The Microsoft Store placeholder for Python exists but exits with an error.
        $python = try { & python -c 'import sys; print(sys.executable)' 2>$null } catch { $null }
        if ($python -and $LASTEXITCODE -eq 0) {
            $held = 'artifacts/held-update-' + [Guid]::NewGuid().ToString('N') + '.json'
            Invoke-Project 'Renderer.Perf' 'Renderer.Perf held update' @($python, 'scripts/terminal-perf-workload.py', $held, '--pattern', 'held', '--windowed')
        } else { $skipped.Add('Renderer.Perf held update: needs Python 3 on PATH.') }
        Invoke-Check 'App startup' { & (Join-Path $PSScriptRoot 'check-startup.ps1') }
    } else {
        Invoke-Project 'Renderer.Perf' 'Glyph cache churn' @('--only', 'glyph-cache-churn')
        $skipped.Add('Desktop checks (Icons.Smoke, AgentUi.Smoke, raster transitions, held update, App startup): add -Desktop to run them.')
    }
} finally { Pop-Location }

Write-Host ''
foreach ($entry in $skipped) { Write-Host "SKIPPED $entry" }
if ($failed.Count -gt 0) {
    foreach ($entry in $failed) { Write-Host "FAILED $entry" }
    throw "$($failed.Count) of the check steps failed."
}
Write-Host 'Every check step that ran passed.'
