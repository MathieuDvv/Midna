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
        dotnet publish (Join-Path $root 'Midna.csproj') -c Release -r win-x64 --no-self-contained -o $payload
        if ($LASTEXITCODE) { throw 'Midna build failed.' }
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
        $_.Name -notin @('settings.json', 'widgets.json', 'taskbar-state', 'window-layout.json')
    })
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payload.Length + 1)
        $target = Join-Path $install $relative
        $previous = Join-Path $backup $relative
        $existed = Test-Path -LiteralPath $target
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
    # Earlier versions bundled the GlazeWM installer here. Midna arranges windows itself now.
    $bundle = Join-Path $install 'GlazeWM'
    if (Test-Path -LiteralPath (Join-Path $bundle 'version.txt') -PathType Leaf) {
        Remove-Item -LiteralPath $bundle -Recurse -Force -ErrorAction Continue
    }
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
