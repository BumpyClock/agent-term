param([ValidateSet('x64', 'ARM64')][string]$Platform = 'x64')

$ErrorActionPreference = 'Stop'
if ([Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString() -ne $Platform) {
    throw "Run this build in $Platform PowerShell so the version probe can load the DLL."
}
$rid = "win-$($Platform.ToLowerInvariant())"
$root = Split-Path $PSScriptRoot -Parent
$deps = Join-Path $root '.deps'
$manifest = Get-Content (Join-Path $root 'native-dependencies.json') -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Force $deps | Out-Null

# Archives and extractions are named by version and stamped with the archive hash, so a pin change can never
# reuse an older download or source tree.
function Get-VerifiedArchive($url, $hash, $path) {
    if ((Test-Path $path) -and (Get-FileHash $path -Algorithm SHA256).Hash -ne $hash) { Remove-Item $path -Force }
    if (-not (Test-Path $path)) {
        $partial = "$path.partial"
        Invoke-WebRequest $url -OutFile $partial
        $actual = (Get-FileHash $partial -Algorithm SHA256).Hash
        if ($actual -ne $hash) {
            Remove-Item $partial -Force
            throw "SHA256 mismatch for $url. Expected $hash, got $actual."
        }
        Move-Item $partial $path -Force
    }
}

function Confirm-Signature($archive, $signatureUrl, $publicKey) {
    $minisign = Get-Command minisign -ErrorAction SilentlyContinue
    if (-not $minisign) {
        Write-Warning 'minisign is not installed; relying on the pinned SHA256 only. Install it with: winget install jedisct1.minisign'
        return
    }
    $signature = "$archive.minisig"
    if (-not (Test-Path $signature)) { Invoke-WebRequest $signatureUrl -OutFile $signature }
    & $minisign.Source -Vm $archive -x $signature -P $publicKey | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Remove-Item $signature -Force
        throw "Signature verification failed for $archive."
    }
}

function Expand-Stamped($archive, $hash, $directory) {
    $stamp = Join-Path $directory '.agentterm-archive-sha256'
    if ((Test-Path $stamp) -and (Get-Content $stamp -Raw).Trim() -eq $hash) { return }
    if (Test-Path $directory) { Remove-Item $directory -Recurse -Force }
    $staging = Join-Path $deps ('extract-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $staging | Out-Null
    try {
        & tar -xf $archive -C $staging
        if ($LASTEXITCODE -ne 0) { throw "Failed to extract $archive." }
        $expanded = Join-Path $staging (Split-Path $directory -Leaf)
        if (-not (Test-Path $expanded)) { throw "Archive $archive did not contain $(Split-Path $directory -Leaf)." }
        Move-Item $expanded $directory
        Set-Content $stamp $hash -NoNewline
    } finally { Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue }
}

$ghostty = $manifest.ghostty
$sourceArchive = Join-Path $deps "libghostty-vt-$($ghostty.version).tar.gz"
$zigPackage = $manifest.zig.$rid
$zigArchive = Join-Path $deps (Split-Path $zigPackage.url -Leaf)
Get-VerifiedArchive $ghostty.url $ghostty.sha256 $sourceArchive
if ($ghostty.signature) { Confirm-Signature $sourceArchive $ghostty.signature $ghostty.minisignPublicKey }
Get-VerifiedArchive $zigPackage.url $zigPackage.sha256 $zigArchive

$source = Join-Path $deps "libghostty-vt-$($ghostty.version)"
$zigDir = Join-Path $deps ([IO.Path]::GetFileNameWithoutExtension($zigArchive))
Expand-Stamped $sourceArchive $ghostty.sha256 $source
Expand-Stamped $zigArchive $zigPackage.sha256 $zigDir

$prefix = if ($env:AGENTTERM_NATIVE_PREFIX) { $env:AGENTTERM_NATIVE_PREFIX } else { Join-Path $root "artifacts/native/$rid" }
$builder = Join-Path $deps 'agentterm-native'
New-Item -ItemType Directory -Force $builder | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'native/build.zig') -Destination (Join-Path $builder 'build.zig') -Force
# Only the verified extraction is a dependency. Keep build configuration in the repository;
# do not patch the pinned upstream build or request its unused static-library install step.
@"
.{
    .name = .agentterm_native,
    .fingerprint = 0x31d305adb0e18785,
    .version = "0.0.0",
    .minimum_zig_version = "$($manifest.zig.version)",
    .paths = .{"build.zig", "build.zig.zon"},
    .dependencies = .{ .ghostty = .{ .path = "../libghostty-vt-$($ghostty.version)" }, },
}
"@ | Set-Content -LiteralPath (Join-Path $builder 'build.zig.zon')
Remove-Item -LiteralPath (Join-Path $prefix 'native-build.json') -Force -ErrorAction SilentlyContinue
Push-Location $builder
try {
    & (Join-Path $zigDir 'zig.exe') build -Doptimize=ReleaseFast "-Dtarget=$($zigPackage.target)" --prefix $prefix --cache-dir (Join-Path $source '.zig-cache') --summary all
    if ($LASTEXITCODE -ne 0) { throw "Native build failed with exit code $LASTEXITCODE." }
} finally { Pop-Location }
$dll = Join-Path $prefix 'bin/ghostty-vt.dll'
if (-not (Test-Path $dll)) { throw 'Native build did not produce ghostty-vt.dll.' }
# Probe out of process so neither this shell nor MSBuild retains a DLL lock.
$reportedVersion = & (Get-Process -Id $PID).Path -NoProfile -File (Join-Path $PSScriptRoot 'probe-native-version.ps1') -Library $dll
if ($LASTEXITCODE -ne 0 -or "$reportedVersion".Trim() -ne $ghostty.version) {
    throw "Built native library reports '$reportedVersion'; expected '$($ghostty.version)'. No provenance written."
}
[ordered]@{
    ghostty = $ghostty.version
    sourceSha256 = $ghostty.sha256
    zig = $manifest.zig.version
    dllSha256 = (Get-FileHash $dll -Algorithm SHA256).Hash.ToLowerInvariant()
} | ConvertTo-Json | Set-Content (Join-Path $prefix 'native-build.json')
