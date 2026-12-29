#Requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidateSet('Debug', 'Release')][string]$Configuration,
    [ValidateSet('x64', 'ARM64')][string]$Platform = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$app = 'AgentTerm.App'
$install = Join-Path $env:LOCALAPPDATA 'Programs\Agent Term'
$exe = Join-Path $install "$app.exe"
$programs = [Environment]::GetFolderPath('Programs')
$shell = New-Object -ComObject WScript.Shell
$names = @{ Debug = 'Agent Term (Dev)'; Release = 'Agent Term' }
$name = $names[$Configuration]
$stage = "$install.$([Guid]::NewGuid().ToString('N'))"
$backup = "$stage.previous"

try {
    & dotnet publish (Join-Path $root "src\$app") -c $Configuration "-p:Platform=$Platform" -o $stage
    if ($LASTEXITCODE) { throw 'Publish failed. The installed app was not changed.' }
    $product = (Get-Item -LiteralPath (Join-Path $stage "$app.exe")).VersionInfo.ProductName
    if ($product -ne $name) { throw "Expected $name, but published $product." }

    foreach ($candidate in $names.Values) {
        $link = Join-Path $programs "$candidate.lnk"
        if ((Test-Path -LiteralPath $link) -and $shell.CreateShortcut($link).TargetPath -ne $exe) {
            throw "The shortcut $link points to another installation."
        }
    }
    if (Test-Path -LiteralPath $install) {
        if ((Get-Item -LiteralPath $install).LinkType -or (Get-Item -LiteralPath $exe).VersionInfo.OriginalFilename -ne "$app.dll") {
            throw "Refusing to replace an unrecognized installation at $install."
        }
        if (Get-Process -Name $app -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) {
            throw 'Close Agent Term and rerun this command. The installed app was not changed.'
        }
        [IO.Directory]::Move($install, $backup)
    }
    try {
        [IO.Directory]::Move($stage, $install)
    } catch {
        if (Test-Path -LiteralPath $backup) { [IO.Directory]::Move($backup, $install) }
        throw
    }
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}

$shortcut = $shell.CreateShortcut((Join-Path $programs "$name.lnk"))
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $HOME
$shortcut.IconLocation = "$exe,0"
$shortcut.Save()
foreach ($other in $names.Values -ne $name) {
    $old = Join-Path $programs "$other.lnk"
    if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old }
}
if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }
Write-Host "Installed $name at $exe"
