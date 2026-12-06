# Builds the Vigie release: tests, self-contained publish of the three programs, installer, SHA256SUMS.txt.
# Usage: powershell -ExecutionPolicy Bypass -File build/build-release.ps1
[CmdletBinding()]
param([switch]$SkipTests)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$props = [xml](Get-Content (Join-Path $root 'Directory.Build.props'))
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if (-not $version) { throw 'Version introuvable dans Directory.Build.props' }
Write-Host "Vigie $version"

& (Join-Path $root 'build\fetch-deps.ps1')

if (-not $SkipTests) {
    dotnet test (Join-Path $root 'Vigie.slnx') -c Release -v q --nologo --filter 'Category!=Machine'
    if ($LASTEXITCODE) { throw 'Tests en échec' }
}

$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish'
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
foreach ($project in 'Vigie.App', 'Vigie.Elevated', 'Vigie.Service') {
    Write-Host "Publication de $project"
    dotnet publish (Join-Path $root "src\$project") -c Release -r win-x64 --self-contained true -o $publish `
        -p:DebugType=none -p:DebugSymbols=false -v q --nologo
    if ($LASTEXITCODE) { throw "Publication de $project en échec" }
}

# PresentMon (MIT) is bundled; DiskSpd is not (its binary licence forbids it): the app downloads it on demand.
$tools = Join-Path $publish 'tools'
New-Item -ItemType Directory -Force -Path $tools | Out-Null
Copy-Item (Join-Path $root 'third_party\PresentMon.exe') (Join-Path $tools 'PresentMon.exe')

$iscc = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) introuvable' }

& $iscc /Q "/DAppVersion=$version" "/DPublishDir=$publish" (Join-Path $root 'installer\Vigie.iss')
if ($LASTEXITCODE) { throw 'Compilation de l''installateur en échec' }

$setupName = "Vigie-Setup-$version.exe"
$setup = Join-Path $artifacts $setupName
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
# sha256sum format, read by the in-app updater.
[IO.File]::WriteAllText((Join-Path $artifacts 'SHA256SUMS.txt'), "$hash  $setupName`n", [Text.Encoding]::ASCII)
Write-Host ("OK {0} ({1:N1} Mo) SHA-256 {2}" -f $setupName, ((Get-Item $setup).Length / 1MB), $hash)
