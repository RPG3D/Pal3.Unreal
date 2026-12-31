# Windows PowerShell 5.1 compatible; invoked by CopyGameDataToMobile.bat ios (or directly).
# Copies original PAL3/PAL3A/PAL4 data into PalUnreal's iOS Documents container.
# The app then moves it into the shared folder granted in Files when you tap
# Import App Data in the launcher's Data Folder panel. Requires pymobiledevice3
# and Apple Mobile Device Support (iTunes/Apple Devices) on Windows.
[CmdletBinding()]
param(
    [ValidateSet('all', 'pal3', 'pal3a', 'pal4')][string]$Game = 'all',
    [string]$Udid = $env:PYMOBILEDEVICE3_UDID,
    [string]$Pal3Path = $env:PAL3_DATA_PATH,
    [string]$Pal3APath = $env:PAL3A_DATA_PATH,
    [string]$Pal4Path = $env:PAL4_DATA_PATH,
    [string]$Pal4MoviesPath = $env:PAL4_MOVIES_PATH,
    [string]$PythonPath,
    [switch]$IfAvailable,
    [switch]$AllDevices,
    [switch]$DryRun,
    [switch]$Help
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# UTF-8 keeps non-ASCII Steam paths intact in the plan handed to Python.
try { [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false) } catch {}
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)

if ($Help) {
    Write-Host @'
CopyGameDataToMobile.bat ios [all|pal3|pal3a|pal4] [options]
  -Udid UDID               iPad UDID (default: the only/first device)
  -Pal3Path PATH           Original PAL3 install directory
  -Pal3APath PATH          Original PAL3A install directory
  -Pal4Path PATH           PAL4 install directory or its gamedata directory
  -Pal4MoviesPath PATH     Pre-converted PAL4 MP4 directory
                           (default: Saved\Movies\PAL4-movies when present)
  -PythonPath PATH         Python interpreter that can import pymobiledevice3
  -IfAvailable             Exit 2 if iOS tools or devices are unavailable
  -AllDevices              Sync every connected device unless -Udid is set
  -DryRun                  Show files whose size differs; no device writes

iOS has no computer-writable shared folder. This copies into the app's Documents:
  PAL3, PAL3A, PAL4/gamedata, PAL4/movies
Then open Data Folder in the PalUnreal launcher, choose the shared folder under
Files > On My iPad and tap Import App Data to move the copies into it.
Existing files with the same size are skipped. The iPad must be paired, awake
and unlocked. The game is never launched.

Prerequisite: Python with pymobiledevice3 (`py -3 -m pip install pymobiledevice3`),
and Apple Mobile Device Support (iTunes or Apple Devices) so usbmuxd can see the
iPad. If pymobiledevice3 cannot see the device, use iTunes/Apple Devices File
Sharing and drag the same folders into PalUnreal's Documents instead.
'@
    exit 0
}

function Find-Python {
    $candidates = @()
    if ($PythonPath) {
        $candidates += [pscustomobject]@{ Exe = (Get-Item -LiteralPath $PythonPath).FullName; Prefix = @() }
    }
    $pymd = Get-Command pymobiledevice3 -ErrorAction SilentlyContinue
    if (-not $pymd) { $pymd = Get-Command pymobiledevice3.exe -ErrorAction SilentlyContinue }
    if ($pymd) {
        $sibling = Join-Path (Split-Path -Parent $pymd.Source) 'python.exe'
        if (Test-Path -LiteralPath $sibling -PathType Leaf) {
            $candidates += [pscustomobject]@{ Exe = $sibling; Prefix = @() }
        }
    }
    if ($env:USERPROFILE) {
        $pipxVenvs = @(
            (Join-Path $env:USERPROFILE 'pipx\venvs\pymobiledevice3\Scripts\python.exe'),
            (Join-Path $env:USERPROFILE '.local\pipx\venvs\pymobiledevice3\Scripts\python.exe')
        )
        foreach ($venv in $pipxVenvs) {
            if (Test-Path -LiteralPath $venv -PathType Leaf) {
                $candidates += [pscustomobject]@{ Exe = $venv; Prefix = @() }
            }
        }
    }
    if ($env:LOCALAPPDATA) {
        $venv = Join-Path $env:LOCALAPPDATA 'pipx\venvs\pymobiledevice3\Scripts\python.exe'
        if (Test-Path -LiteralPath $venv -PathType Leaf) {
            $candidates += [pscustomobject]@{ Exe = $venv; Prefix = @() }
        }
    }
    $candidates += [pscustomobject]@{ Exe = 'py'; Prefix = @('-3') }
    $candidates += [pscustomobject]@{ Exe = 'python'; Prefix = @() }
    $candidates += [pscustomobject]@{ Exe = 'python3'; Prefix = @() }

    foreach ($candidate in $candidates) {
        $command = Get-Command $candidate.Exe -ErrorAction SilentlyContinue
        if (-not $command) { continue }
        # Avoid the Microsoft Store python.exe stub, which opens the Store instead.
        if ($command.Source -like '*\WindowsApps\python*.exe') { continue }
        & $candidate.Exe @($candidate.Prefix) -c "import pymobiledevice3" *> $null
        if ($LASTEXITCODE -eq 0) { return $candidate }
    }
    throw 'No Python with pymobiledevice3 found. Run "py -3 -m pip install pymobiledevice3" or pass -PythonPath.'
}

function Add-ItemPlan([string]$Id, [string]$Destination, [System.IO.FileSystemInfo[]]$Items) {
    if (-not $Items -or $Items.Count -eq 0) { throw "No files selected for $Id." }
    [pscustomobject]@{ Id = $Id; Destination = $Destination; Items = $Items }
}

try {
    try {
        $python = Find-Python
    }
    catch {
        if (-not $IfAvailable -or $PythonPath) { throw }
        Write-Host "iOS: $($_.Exception.Message) Skipped."
        exit 2
    }
    $pythonArgs = @($python.Prefix) + @(
        (Join-Path $PSScriptRoot 'CopyGameDataToIOS.py'),
        '--bundle', 'com.github.rpg3d.dotnetpal.PalUnreal'
    )
    if ($Udid) { $pythonArgs += @('--udid', $Udid) }
    if ($AllDevices) { $pythonArgs += '--all-devices' }
    if ($IfAvailable) {
        $pythonArgs += '--if-available'
        & $python.Exe @pythonArgs --probe
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    $projectRoot = Split-Path -Parent $PSScriptRoot

    $libraries = @(Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Root -match '^[A-Za-z]:\\$' } |
        ForEach-Object {
            @(
                (Join-Path $_.Root 'Program Files (x86)\Steam\steamapps\common'),
                (Join-Path $_.Root 'SteamLibrary\steamapps\common')
            )
        } | Where-Object { Test-Path -LiteralPath $_ -PathType Container })

    $definitions = @(
        @{ Id = 'pal3'; Folder = 'PAL3'; Override = $Pal3Path; Marker = 'basedata\basedata.cpk' },
        @{ Id = 'pal3a'; Folder = 'PAL3A'; Override = $Pal3APath; Marker = 'basedata\basedata.cpk' },
        @{ Id = 'pal4'; Folder = 'Chinese Paladin 4'; Override = $Pal4Path; Marker = 'gamedata\script.cpk' }
    )

    $plans = @()
    foreach ($definition in $definitions) {
        if ($Game -ne 'all' -and $Game -ne $definition.Id) { continue }
        $candidates = if ($definition.Override) { @($definition.Override) } else {
            @($libraries | ForEach-Object { Join-Path $_ $definition.Folder })
        }
        $install = $null
        foreach ($candidate in $candidates) {
            if ($definition.Id -eq 'pal4' -and
                (Test-Path -LiteralPath (Join-Path $candidate 'script.cpk') -PathType Leaf)) {
                $install = (Get-Item -LiteralPath $candidate).FullName
                break
            }
            if (Test-Path -LiteralPath (Join-Path $candidate $definition.Marker) -PathType Leaf) {
                $install = (Get-Item -LiteralPath $candidate).FullName
                break
            }
        }
        if (-not $install) { throw "Cannot find $($definition.Id) data. Use -$($definition.Id)Path to select its source." }

        if ($definition.Id -eq 'pal4') {
            $gamedata = if (Test-Path -LiteralPath (Join-Path $install 'script.cpk') -PathType Leaf) {
                $install
            } else { Join-Path $install 'gamedata' }
            if (-not (Test-Path -LiteralPath (Join-Path $gamedata 'scenedata.cpk') -PathType Leaf)) {
                throw 'PAL4 scenedata.cpk is missing.'
            }
            $items = @(Get-ChildItem -LiteralPath $gamedata -Force | Where-Object { $_.Name -ne '.' -and $_.Name -ne '..' })
            $plans += (Add-ItemPlan $definition.Id 'PAL4/gamedata' $items)
        }
        else {
            $items = @(foreach ($folder in @('basedata', 'scene', 'music', 'movie', 'snd')) {
                $path = Join-Path $install $folder
                if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw "Missing data folder: $path" }
                Get-Item -LiteralPath $path
            })
            $plans += (Add-ItemPlan $definition.Id $definition.Id.ToUpperInvariant() $items)
        }
    }

    if ($Game -eq 'all' -or $Game -eq 'pal4') {
        $movies = if ($Pal4MoviesPath) { $Pal4MoviesPath } else { Join-Path $projectRoot 'Saved\Movies\PAL4-movies' }
        if ($Pal4MoviesPath -and -not (Test-Path -LiteralPath $movies -PathType Container)) {
            throw "PAL4 movie directory not found: $movies"
        }
        if (Test-Path -LiteralPath $movies -PathType Container) {
            $mp4 = @(Get-ChildItem -LiteralPath $movies -Filter '*.mp4' -File)
            if ($mp4.Count -gt 0) { $plans += (Add-ItemPlan 'pal4' 'PAL4/movies' $mp4) }
        }
    }

    foreach ($plan in $plans) {
        foreach ($item in $plan.Items) {
            $pythonArgs += @('--copy', $plan.Destination, $item.FullName)
        }
    }
    if ($DryRun) { $pythonArgs += '--dry-run' }

    & $python.Exe @pythonArgs
    $code = $LASTEXITCODE
    if ($code -eq 0) { exit 0 }
    if ($code -eq 2 -and $IfAvailable) { exit 2 }
    throw "iOS transfer failed ($code)."
}
catch {
    Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
