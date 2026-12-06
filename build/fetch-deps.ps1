# Downloads the third-party tools Vigie bundles, from their official GitHub releases,
# and refuses any file whose SHA-256 does not match the pinned value.
[CmdletBinding()]
param([string]$Destination)

$ErrorActionPreference = 'Stop'
if (-not $Destination) {
    # Windows PowerShell 5.1 leaves $PSScriptRoot empty inside param defaults.
    $Destination = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '..\third_party'
}
$deps = @(
    @{ Name = 'DiskSpd.zip'; Url = 'https://github.com/microsoft/diskspd/releases/download/v2.3/DiskSpd.ZIP';
       Sha256 = '18609981e8b04b4f645f1fd182ad0541615fe71722de36a9a933c54f747218a3'; Expand = 'diskspd' },
    @{ Name = 'PresentMon.exe'; Url = 'https://github.com/GameTechDev/PresentMon/releases/download/v2.6.1/PresentMon-2.6.1-x64.exe';
       Sha256 = '809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a' }
)

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
foreach ($d in $deps) {
    $target = Join-Path $Destination $d.Name
    if (-not (Test-Path $target) -or (Get-FileHash $target -Algorithm SHA256).Hash -ne $d.Sha256.ToUpperInvariant()) {
        Write-Host "Downloading $($d.Name)"
        Invoke-WebRequest -Uri $d.Url -OutFile $target -UseBasicParsing
    }
    $hash = (Get-FileHash $target -Algorithm SHA256).Hash
    if ($hash -ne $d.Sha256.ToUpperInvariant()) {
        Remove-Item $target -Force
        throw "SHA-256 mismatch for $($d.Name): got $hash"
    }
    if ($d.Expand) {
        $out = Join-Path $Destination $d.Expand
        if (-not (Test-Path $out)) { Expand-Archive -Path $target -DestinationPath $out -Force }
    }
    Write-Host "OK $($d.Name) $hash"
}
