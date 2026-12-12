[CmdletBinding()]
param([switch]$LauncherOnly)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$install = Join-Path $root 'dist'
$obj = Join-Path $root 'obj'
$stage = Join-Path $obj 'MidnaUpdate'
$payload = Join-Path $stage 'payload'
$backup = Join-Path $stage 'backup'
$installedExe = Join-Path $install 'Midna.exe'
if ($LauncherOnly -and -not (Test-Path -LiteralPath $installedExe)) {
    throw 'Install Midna before updating its WinUI host.'
}

New-Item -ItemType Directory -Path $obj -Force | Out-Null
$lock = [IO.File]::Open((Join-Path $obj 'MidnaUpdate.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
$saved = @()
$quitSent = $false
$copyStarted = $false
$started = $false

function Get-PinnedAsset($uri, $destination, $sha256) {
    if ((Test-Path -LiteralPath $destination) -and (Get-FileHash -LiteralPath $destination).Hash -eq $sha256) {
        return
    }
    $download = "$destination.download"
    Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $download
    if ((Get-FileHash -LiteralPath $download).Hash -ne $sha256) {
        Remove-Item -LiteralPath $download
        throw "GlazeWM checksum verification failed for $uri"
    }
    Move-Item -LiteralPath $download -Destination $destination -Force
}

function Copy-GlazeBundle {
    $version = '3.10.1'
    $commit = '56a8bdee81e9d1a11d6ad840b83b183bb1b3195f'
    $cache = Join-Path $obj "GlazeWM-$version"
    New-Item -ItemType Directory -Path $cache -Force | Out-Null
    $msiName = "standalone-glazewm-v$version-x64.msi"
    $msi = Join-Path $cache $msiName
    $source = Join-Path $cache "glazewm-source-$commit.tar.gz"
    Get-PinnedAsset "https://github.com/glzr-io/glazewm/releases/download/v$version/$msiName" $msi 'AD4122DD4420690E502E7DF3CE8D1E4772BF1246CC815DB0DD2AAAC0E4DC583F'
    Get-PinnedAsset "https://codeload.github.com/glzr-io/glazewm/tar.gz/$commit" $source 'B6EBE9B1B19994BC936E6863FA8D60B8B99AFD69CEAFE45ECB6E20F0D761ABDB'

    $manager = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'glzr.io\GlazeWM\glazewm.exe'
    if (-not (Test-Path -LiteralPath $manager -PathType Leaf)) {
        # Windows requires the signed UIAccess executable to run from a protected installation path.
        $log = Join-Path $cache 'install.log'
        $installation = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\msiexec.exe') `
            -ArgumentList "/i `"$msi`" /passive /norestart /l*v `"$log`"" -Verb RunAs -WindowStyle Hidden -Wait -PassThru
        if ($installation.ExitCode -notin @(0, 3010) -or !(Test-Path -LiteralPath $manager -PathType Leaf)) {
            throw "GlazeWM installation failed ($($installation.ExitCode)). See $log."
        }
    }

    $bundle = Join-Path $payload "GlazeWM\$version"
    New-Item -ItemType Directory -Path $bundle -Force | Out-Null
    Copy-Item -LiteralPath $msi -Destination (Join-Path $bundle $msiName)
    Copy-Item -LiteralPath $source -Destination (Join-Path $bundle 'glazewm-source.tar.gz')
    $license = & tar.exe -xOf $source "glazewm-$commit/LICENSE.md"
    if ($LASTEXITCODE -ne 0 -or !$license) { throw 'GlazeWM license extraction failed.' }
    $license | Set-Content -LiteralPath (Join-Path $bundle 'LICENSE') -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $payload 'GlazeWM\version.txt') -Value $version -Encoding ASCII
}

try {
    if (Test-Path -LiteralPath $stage) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ($resolved -ne (Join-Path (Resolve-Path -LiteralPath $obj).Path 'MidnaUpdate')) {
            throw "Unexpected staging path: $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    New-Item -ItemType Directory -Path $payload, $backup -Force | Out-Null

    if (-not $LauncherOnly) {
        dotnet publish (Join-Path $root 'Midna.csproj') -c Release --no-self-contained -o $payload
        if ($LASTEXITCODE) { throw 'Midna build failed.' }
        Copy-GlazeBundle
    }
    $settingsOutput = (Join-Path $payload 'Settings').Replace('\', '/') + '/'
    dotnet build (Join-Path $root 'Settings\Midna.Settings.csproj') -c Release "-p:OutDir=$settingsOutput"
    if ($LASTEXITCODE) { throw 'Midna Settings build failed.' }
    if (-not (Test-Path -LiteralPath (Join-Path $payload 'Settings\Midna.Settings.exe'))) {
        throw 'The WinUI build output is missing.'
    }

    # Capture only files produced by the build. User settings and custom widget definitions
    # stay alongside the installed app and never take part in this copy.
    $files = @(Get-ChildItem -LiteralPath $payload -File -Recurse | Where-Object {
        $_.Name -notin @('settings.json', 'widgets.json', 'taskbar-state')
    })
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payload.Length + 1)
        $target = Join-Path $install $relative
        $previous = Join-Path $backup $relative
        $existed = Test-Path -LiteralPath $target
        if ($existed -and $relative.StartsWith('GlazeWM\', [StringComparison]::OrdinalIgnoreCase) -and
            (Get-FileHash -LiteralPath $target).Hash -eq (Get-FileHash -LiteralPath $file.FullName).Hash) {
            continue
        }
        if ($existed) {
            New-Item -ItemType Directory -Path (Split-Path -Parent $previous) -Force | Out-Null
            Copy-Item -LiteralPath $target -Destination $previous
        }
        $saved += [pscustomobject]@{ Source = $file.FullName; Target = $target; Previous = $previous; Existed = $existed }
    }

    $installPrefix = $install + [IO.Path]::DirectorySeparatorChar
    $shells = @(Get-Process -Name Midna, WinOS -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and $_.Path.StartsWith($installPrefix, [StringComparison]::OrdinalIgnoreCase)
    })
    if ($shells.Count -gt 0) {
        $quitSent = $true
        $quitExecutable = if ($LauncherOnly) { $installedExe } else { Join-Path $payload 'Midna.exe' }
        $quit = Start-Process -FilePath $quitExecutable -ArgumentList '--quit' -WindowStyle Hidden -Wait -PassThru
        if ($quit.ExitCode -ne 0) { throw 'Midna could not be asked to quit.' }
        foreach ($shell in $shells) {
            if (-not $shell.WaitForExit(12000)) { throw "Midna is still running (process $($shell.Id))." }
        }
    }
    $settingsExe = Join-Path $install 'Settings\Midna.Settings.exe'
    $settingsHosts = @(Get-Process -Name Midna.Settings -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $settingsExe })
    foreach ($hostProcess in $settingsHosts) {
        $null = $hostProcess.CloseMainWindow()
        if (-not $hostProcess.WaitForExit(8000)) { throw "Midna Settings is still running (process $($hostProcess.Id))." }
    }

    $copyStarted = $true
    foreach ($file in $saved) {
        New-Item -ItemType Directory -Path (Split-Path -Parent $file.Target) -Force | Out-Null
        Copy-Item -LiteralPath $file.Source -Destination $file.Target -Force
    }
    $process = Start-Process -FilePath $installedExe -WorkingDirectory $install -WindowStyle Hidden -PassThru
    if ($process.WaitForExit(2000)) { throw "Updated Midna exited on startup (code $($process.ExitCode))." }
    $started = $true
    # The installed files are running. Drop this update's staging copy so it does not
    # show up alongside the real files in search results.
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ($resolved -eq (Join-Path (Resolve-Path -LiteralPath $obj).Path 'MidnaUpdate')) {
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Continue
    }
    Write-Output "Updated $installedExe"
}
catch {
    if ($copyStarted) {
        foreach ($file in $saved) {
            if ($file.Existed) {
                Copy-Item -LiteralPath $file.Previous -Destination $file.Target -Force
            } elseif (Test-Path -LiteralPath $file.Target) {
                Remove-Item -LiteralPath $file.Target
            }
        }
    }
    throw
}
finally {
    $lock.Dispose()
    if ($quitSent -and -not $started -and (Test-Path -LiteralPath $installedExe)) {
        Start-Process -FilePath $installedExe -WorkingDirectory $install -WindowStyle Hidden
    }
}
