[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$stage = Join-Path (Join-Path $root 'obj') "Setup-$([guid]::NewGuid().ToString('N'))"
$archive = Join-Path $stage 'MidnaPayload.zip'
$publish = Join-Path $stage 'publish'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Path $stage -Force | Out-Null

try {
    & (Join-Path $root 'Update-Midna.ps1') -BuildPackage $archive
    dotnet publish (Join-Path $root 'Setup\MidnaSetup.csproj') -c Release --self-contained -o $publish `
        "-p:PayloadArchive=$archive" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
    if ($LASTEXITCODE) { throw 'Midna Setup build failed.' }
    New-Item -ItemType Directory -Path $dist -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $publish 'MidnaSetup.exe') -Destination $dist -Force
    Write-Output "Built $(Join-Path $dist 'MidnaSetup.exe')"
}
finally {
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ($resolved -eq (Join-Path (Resolve-Path -LiteralPath (Join-Path $root 'obj')).Path (Split-Path -Leaf $stage))) {
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Continue
    }
}
