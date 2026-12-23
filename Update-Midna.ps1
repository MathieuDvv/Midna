[CmdletBinding(DefaultParameterSetName = 'Update')]
param(
    [Parameter(ParameterSetName = 'Update')][switch]$LauncherOnly,
    [Parameter(ParameterSetName = 'Build', Mandatory)][string]$BuildPackage,
    [Parameter(ParameterSetName = 'Install', Mandatory)][string]$InstallPackage,
    [Parameter(ParameterSetName = 'Install', Mandatory)][string]$InstallDirectory
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$install = if ($InstallPackage) { [IO.Path]::GetFullPath($InstallDirectory) } else { Join-Path $root 'dist' }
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
$attempted = [Collections.Generic.List[object]]::new()
$quitSent = $false
$started = $false

function Copy-CaptureRenderer($destination) {
    $cmake = Get-Command cmake.exe -ErrorAction SilentlyContinue
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $version = if (Test-Path -LiteralPath $vswhere) {
        & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationVersion
    }
    if (!$cmake -or !$version) {
        Write-Warning 'CMake and the Visual C++ build tools are needed for GPU capture rendering. Standard capture playback is still available.'
        return
    }
    $source = Join-Path $root 'Settings\CaptureNative'
    $build = Join-Path $obj 'CaptureNative'
    $major = ([version]$version).Major
    $generator = if ($major -ge 18) { 'Visual Studio 18 2026' } else { 'Visual Studio 17 2022' }
    & $cmake.Source -S $source -B $build -G $generator -A x64
    if ($LASTEXITCODE) { throw 'Capture renderer configuration failed.' }
    & $cmake.Source --build $build --config Release --parallel
    if ($LASTEXITCODE) { throw 'Capture renderer build failed.' }
    Copy-Item -LiteralPath (Join-Path $build 'Release\MidnaCapture.dll') -Destination $destination -Force
    Copy-Item -LiteralPath (Join-Path $source 'Fsr\LICENSE.txt') -Destination (Join-Path $destination 'AMD-FSR-LICENSE.txt') -Force
    Copy-Item -LiteralPath (Join-Path $source 'NVIDIA-LICENSE.txt') -Destination $destination -Force
}

function Clear-Stage {
    if (Test-Path -LiteralPath $stage) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ($resolved -ne (Join-Path (Resolve-Path -LiteralPath $obj).Path 'MidnaUpdate')) {
            throw "Unexpected staging path: $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

try {
    Clear-Stage
    New-Item -ItemType Directory -Path $payload, $backup -Force | Out-Null

    if ($InstallPackage) {
        Write-Output 'MIDNA_PROGRESS:Unpacking Midna'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($InstallPackage, $payload)
        if (!(Test-Path -LiteralPath (Join-Path $payload 'Midna.exe') -PathType Leaf) -or
            !(Test-Path -LiteralPath (Join-Path $payload 'Settings\Midna.Settings.exe') -PathType Leaf)) {
            throw 'The Midna package is missing its application files.'
        }
    } else {
        if (-not $LauncherOnly) {
            # Installers leave out the keyboard typing model until its license notice ships with them.
            $model = if ($BuildPackage) { @('-p:KeyboardModel=false') } else { @() }
            dotnet publish (Join-Path $root 'Midna.csproj') -c Release -r win-x64 --self-contained -o $payload @model
            if ($LASTEXITCODE) { throw 'Midna build failed.' }
        }
        $settingsBuild = (Join-Path $stage 'SettingsBuild').Replace('\', '/') + '/'
        $settingsOutput = Join-Path $payload 'Settings'
        dotnet publish (Join-Path $root 'Settings\Midna.Settings.csproj') -c Release --self-contained `
            "-p:OutDir=$settingsBuild" -o $settingsOutput
        if ($LASTEXITCODE -or !(Test-Path -LiteralPath (Join-Path $settingsOutput 'Midna.Settings.exe') -PathType Leaf)) {
            throw 'Midna Settings build failed.'
        }
        Copy-CaptureRenderer $settingsOutput
        if ($BuildPackage) {
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::CreateFromDirectory($payload, $BuildPackage)
            Clear-Stage
            return
        }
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
    if ($InstallPackage) {
        $session = (Get-Process -Id $PID).SessionId
        $otherShells = @(Get-Process -Name Midna, WinOS -ErrorAction SilentlyContinue | Where-Object {
            $_.SessionId -eq $session -and $_.Path -and !$_.Path.StartsWith($installPrefix, [StringComparison]::OrdinalIgnoreCase)
        })
        if ($otherShells.Count) { throw 'Midna is running from a different folder. Quit it from the Midna menu, then try again.' }
        Write-Output 'MIDNA_PROGRESS:Installing Midna and Settings'
    }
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

    foreach ($file in $saved) {
        New-Item -ItemType Directory -Path (Split-Path -Parent $file.Target) -Force | Out-Null
        $attempted.Add($file)
        Copy-Item -LiteralPath $file.Source -Destination $file.Target -Force
    }
    if ($InstallPackage) { Write-Output 'MIDNA_PROGRESS:Starting Midna' }
    $process = Start-Process -FilePath $installedExe -WorkingDirectory $install -WindowStyle Hidden -PassThru
    if ($process.WaitForExit(2000)) { throw "Updated Midna exited on startup (code $($process.ExitCode))." }
    $started = $true
    if ($InstallPackage) {
        try {
            $shortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'Midna.lnk'
            $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
            $shortcut.TargetPath = $installedExe
            $shortcut.WorkingDirectory = $install
            $shortcut.Save()
        }
        catch { Write-Output 'MIDNA_WARNING:Windows could not create the Start menu shortcut.' }
    }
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
    if ($InstallPackage) { Write-Output "MIDNA_ERROR:$($_.Exception.Message)" }
    foreach ($file in $attempted) {
        try {
            if ($file.Existed) {
                if (!(Test-Path -LiteralPath $file.Target -PathType Leaf) -or
                    (Get-FileHash -LiteralPath $file.Previous).Hash -ne (Get-FileHash -LiteralPath $file.Target).Hash) {
                    Copy-Item -LiteralPath $file.Previous -Destination $file.Target -Force
                }
            } elseif (Test-Path -LiteralPath $file.Target) {
                Remove-Item -LiteralPath $file.Target
            }
        }
        catch { Write-Warning "Could not restore $($file.Target): $($_.Exception.Message)" }
    }
    throw
}
finally {
    $lock.Dispose()
    if ($quitSent -and -not $started -and (Test-Path -LiteralPath $installedExe)) {
        Start-Process -FilePath $installedExe -WorkingDirectory $install -WindowStyle Hidden
    }
}
