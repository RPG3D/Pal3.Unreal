# Windows PowerShell 5.1 compatible; invoked by CopyGameDataToMobile.bat android (or directly).
[CmdletBinding()]
param(
    [ValidateSet('all', 'pal3', 'pal3a', 'pal4')][string]$Game = 'all',
    [string]$Serial = $env:ANDROID_SERIAL,
    [string]$Pal3Path = $env:PAL3_DATA_PATH,
    [string]$Pal3APath = $env:PAL3A_DATA_PATH,
    [string]$Pal4Path = $env:PAL4_DATA_PATH,
    [string]$Pal4MoviesPath = $env:PAL4_MOVIES_PATH,
    [string]$AdbPath,
    [switch]$IfAvailable,
    [switch]$AllDevices,
    [switch]$DryRun,
    [switch]$Help
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$OutputEncoding = [Console]::OutputEncoding

if ($Help) {
    Write-Host @'
CopyGameDataToMobile.bat android [all|pal3|pal3a|pal4] [options]
  -Serial SERIAL       Required when more than one adb device is connected.
  -DryRun              List missing/different-size files without writing.
  -Pal3Path PATH       Override the original PAL3 install directory.
  -Pal3APath PATH      Override the original PAL3A install directory.
  -Pal4Path PATH       Override the PAL4 install directory or gamedata itself.
  -Pal4MoviesPath PATH Pre-converted PAL4 MP4 directory
                       (default: Saved\Movies\PAL4-movies when present).
  -AdbPath PATH        Override adb.exe (otherwise PATH/Android SDK).
  -IfAvailable         Exit 2 if adb or Android devices are unavailable.
  -AllDevices          Sync every connected device unless -Serial is set.

Scans X:\Program Files (x86)\Steam\steamapps\common on each mounted drive.
PAL3_DATA_PATH/PAL3A_DATA_PATH/PAL4_DATA_PATH are also accepted as overrides.
Destinations: /sdcard/Download/PAL3, PAL3A, PAL4/gamedata.
PAL3/PAL3A: basedata, scene, music, movie, snd only; PAL4: all gamedata.
Same relative path + same size = skipped, even if contents/timestamps differ.
No hashing, mirroring/deletions, application installation or permission grants.

Examples:
  CopyGameDataToMobile.bat android all -DryRun
  CopyGameDataToMobile.bat android pal4
  CopyGameDataToMobile.bat android all -Serial DEVICE_SERIAL
'@
    exit 0
}

function Invoke-Adb([string[]]$Arguments) {
    # adb writes successful transfer progress to stderr. In Windows PowerShell
    # that is an ErrorRecord; merge and stringify it, then use the exit code.
    $ErrorActionPreference = 'Continue'
    $result = @(& $script:adb @script:deviceArgs @Arguments 2>&1)
    if ($LASTEXITCODE -ne 0) { throw "adb failed ($LASTEXITCODE): $($Arguments -join ' ')`n$($result -join "`n")" }
    return @($result | ForEach-Object { $_.ToString() })
}

function ShellQuote([string]$Value) { return "'" + $Value.Replace("'", "'\''") + "'" }

function Read-RemoteSizes([string]$Directory) {
    $quoted = ShellQuote $Directory
    $lines = @(Invoke-Adb -Arguments @('shell', "if [ -d $quoted ]; then find $quoted -type f -exec stat -c '%s %n' {} +; fi"))
    # Android paths are case-sensitive. Never skip a differently cased filename.
    $sizes = New-Object 'System.Collections.Generic.Dictionary[string,long]' ([StringComparer]::Ordinal)
    foreach ($line in $lines) {
        if ($line -notmatch '^(\d+) (.+)$') { throw "Cannot parse remote file size: $line" }
        $sizes[$Matches[2]] = [long]$Matches[1]
    }
    return ,$sizes
}

function Copy-ToDevice([string]$TargetSerial, [object[]]$Plans, $Tar) {
    $script:deviceArgs = @('-s', $TargetSerial)
    Write-Host "Device: $TargetSerial"
    [long]$totalCopied = 0; [long]$totalSkipped = 0; [long]$totalBytes = 0
    foreach ($plan in $plans) {
        Write-Host "`n[$($plan.Id)] $($plan.Source) -> $($plan.Destination)"
        $remote = Read-RemoteSizes $plan.Destination
        $pending = @()
        foreach ($file in $plan.Files) {
            $relative = $file.FullName.Substring($plan.Source.Length + 1).Replace('\', '/')
            if ($relative -match '[\r\n]') { throw "Unsupported newline in filename: $relative" }
            $target = $plan.Destination + '/' + $relative
            if ($remote.ContainsKey($target) -and $remote[$target] -eq $file.Length) { $totalSkipped++ }
            else { $pending += [pscustomobject]@{ File = $file; Target = $target; Relative = $relative; Directory = $target.Substring(0, $target.LastIndexOf('/')) } }
        }
        [long]$bytes = 0
        foreach ($entry in $pending) { $bytes += $entry.File.Length }
        Write-Host ("Files: {0}; skip: {1}; copy: {2} ({3:N1} MiB)" -f $plan.Files.Count, ($plan.Files.Count - $pending.Count), $pending.Count, ($bytes / 1MB))
        $index = 0
        if ($DryRun) {
            foreach ($entry in ($pending | Select-Object -First 10)) { Write-Host "  $($entry.Relative) ($($entry.File.Length) bytes)" }
            if ($pending.Count -gt 10) { Write-Host "  ... $($pending.Count - 10) more; use -Verbose to list all." }
        }
        foreach ($entry in $pending) { Write-Verbose "$($entry.Relative) ($($entry.File.Length) bytes)" }
        # Batch by folder: PAL4 has thousands of small voice files. One adb
        # process per file costs far more time than transferring their bytes.
        foreach ($group in ($pending | Group-Object Directory)) {
            if ($DryRun) { continue }
            $directory = $group.Name
            $temporary = $directory + '/.paldata-upload'
            Invoke-Adb -Arguments @('shell', ('mkdir -p ' + (ShellQuote $temporary))) | Out-Host
            if ($tar -and $group.Count -ge 128) {
                # One archive avoids thousands of adb per-file round trips.
                # Only the size-selected files are packed, without compression.
                $archive = Join-Path ([IO.Path]::GetTempPath()) ('paldata-' + [Guid]::NewGuid().ToString('N') + '.tar')
                $list = $archive + '.list'
                $remoteArchive = $temporary + '/' + [IO.Path]::GetFileName($archive)
                try {
                    $names = @($group.Group | ForEach-Object { $_.File.Name })
                    [IO.File]::WriteAllText($list, (($names -join [char]0) + [char]0), (New-Object Text.UTF8Encoding($false)))
                    & $tar.Source -cf $archive -C $group.Group[0].File.DirectoryName --null -T $list
                    if ($LASTEXITCODE -ne 0) { throw 'Creating transfer archive failed.' }
                    Write-Host "Packing/pushing $($group.Count) changed files in $directory"
                    Invoke-Adb -Arguments @('push', $archive, $remoteArchive) | Out-Host
                    Invoke-Adb -Arguments @('shell', ('tar -xf ' + (ShellQuote $remoteArchive) + ' -C ' + (ShellQuote $temporary) + ' && rm -f ' + (ShellQuote $remoteArchive))) | Out-Host
                }
                finally {
                    # Exact, locally generated temporary files; never recurse.
                    Remove-Item -LiteralPath $archive, $list -Force -ErrorAction SilentlyContinue
                }
            }
            for ($offset = 0; $offset -lt $group.Count; $offset += 32) {
                $last = [Math]::Min($offset + 31, $group.Count - 1)
                $batch = @($group.Group[$offset..$last])
                $sources = @($batch | ForEach-Object { $_.File.FullName })
                Write-Host "[$($index + 1)-$($index + $batch.Count)/$($pending.Count)] $directory"
                if (-not ($tar -and $group.Count -ge 128)) {
                    Invoke-Adb -Arguments (@('push') + $sources + @($temporary + '/')) | Out-Host
                }
                # Publish only after the whole push succeeds. An interrupted
                # upload cannot masquerade as a complete final-name file.
                $moves = @($batch | ForEach-Object {
                    ShellQuote ($temporary + '/' + $_.File.Name)
                })
                Invoke-Adb -Arguments @('shell', ('mv -f ' + ($moves -join ' ') + ' ' + (ShellQuote ($directory + '/')))) | Out-Host
                $index += $batch.Count
            }
            # Remove only our now-empty staging folder; no recursive deletion.
            Invoke-Adb -Arguments @('shell', ('rmdir ' + (ShellQuote $temporary))) | Out-Host
        }
        if (-not $DryRun -and $pending.Count -gt 0) {
            $verified = Read-RemoteSizes $plan.Destination
            foreach ($entry in $pending) {
                if (-not $verified.ContainsKey($entry.Target) -or $verified[$entry.Target] -ne $entry.File.Length) {
                    throw "Remote size verification failed: $($entry.Target)"
                }
            }
        }
        $totalCopied += $pending.Count; $totalBytes += $bytes
    }
    $mode = if ($DryRun) { 'DRY RUN (no writes)' } else { 'DONE' }
    Write-Host ("`n{0}: {1} skipped; {2} copied/planned; {3:N1} MiB transferred/planned." -f $mode, $totalSkipped, $totalCopied, ($totalBytes / 1MB))
}

try {
    try {
        if ($AdbPath) { $script:adb = (Get-Item -LiteralPath $AdbPath).FullName }
        elseif (Get-Command adb.exe -ErrorAction SilentlyContinue) { $script:adb = (Get-Command adb.exe).Source }
        else {
            $sdkRoots = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk")
            $script:adb = $sdkRoots | Where-Object { $_ } | ForEach-Object { Join-Path $_ 'platform-tools\adb.exe' } |
                Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
            if (-not $script:adb) { throw 'adb.exe not found. Install Android platform-tools or pass -AdbPath.' }
        }
    }
    catch {
        if ($IfAvailable -and -not $AdbPath) {
            Write-Host 'Android: no adb/device, skipped.'
            exit 2
        }
        throw
    }
    $script:deviceArgs = @()
    $deviceList = @(Invoke-Adb -Arguments @('devices'))
    $devices = @($deviceList | ForEach-Object { if ($_ -match '^(\S+)\s+device(?:\s|$)') { $Matches[1] } })
    if ($devices.Count -eq 0 -and $IfAvailable) {
        Write-Host 'Android: no connected device, skipped.'
        exit 2
    }
    if ($Serial) {
        if ($devices -cnotcontains $Serial) { throw "Device $Serial is not online/authorized. Check adb devices." }
        $targetSerials = @($Serial)
    }
    elseif ($AllDevices -and $devices.Count -gt 0) {
        $targetSerials = $devices
    }
    else {
        if ($devices.Count -ne 1) { throw 'Connect exactly one authorized device, or pass -Serial. Check adb devices.' }
        $targetSerials = @($devices[0])
    }
    $tar = Get-Command tar.exe -ErrorAction SilentlyContinue

    $libraries = @(Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Root -match '^[A-Za-z]:\\$' } |
        ForEach-Object { Join-Path $_.Root 'Program Files (x86)\Steam\steamapps\common' } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Container })
    $definitions = @(
        @{ Id = 'pal3'; Folder = 'PAL3'; Override = $Pal3Path; Marker = 'basedata\basedata.cpk' },
        @{ Id = 'pal3a'; Folder = 'PAL3A'; Override = $Pal3APath; Marker = 'basedata\basedata.cpk' },
        @{ Id = 'pal4'; Folder = 'Chinese Paladin 4'; Override = $Pal4Path; Marker = 'gamedata\script.cpk' }
    )
    $plans = @()
    # Validate all selected sources before writing anything to the device.
    foreach ($definition in $definitions) {
        if ($Game -ne 'all' -and $Game -ne $definition.Id) { continue }
        $candidates = if ($definition.Override) { @($definition.Override) }
            else { @($libraries | ForEach-Object { Join-Path $_ $definition.Folder }) }
        $source = $null
        foreach ($candidate in $candidates) {
            if ($definition.Id -eq 'pal4' -and (Test-Path -LiteralPath (Join-Path $candidate 'script.cpk') -PathType Leaf)) {
                $source = (Get-Item -LiteralPath $candidate).FullName; break
            }
            if (Test-Path -LiteralPath (Join-Path $candidate $definition.Marker) -PathType Leaf) {
                $source = (Get-Item -LiteralPath $candidate).FullName
                if ($definition.Id -eq 'pal4') { $source = Join-Path $source 'gamedata' }
                break
            }
        }
        if (-not $source) { throw "Cannot find $($definition.Id) data. Use -$($definition.Id)Path to select its source." }
        $source = $source.TrimEnd([char[]]'\/')
        if ($definition.Id -eq 'pal4') {
            if (-not (Test-Path -LiteralPath (Join-Path $source 'scenedata.cpk') -PathType Leaf)) { throw 'PAL4 scenedata.cpk is missing.' }
            $files = @(Get-ChildItem -LiteralPath $source -Recurse -File)
            $destination = '/sdcard/Download/PAL4/gamedata'
        }
        else {
            $files = @(foreach ($folder in @('basedata', 'scene', 'music', 'movie', 'snd')) {
                $path = Join-Path $source $folder
                if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw "Missing data folder: $path" }
                Get-ChildItem -LiteralPath $path -Recurse -File
            })
            $destination = '/sdcard/Download/' + $definition.Id.ToUpperInvariant()
        }
        $plans += @{ Id = $definition.Id; Source = $source; Destination = $destination; Files = $files }
    }

    if ($Game -eq 'all' -or $Game -eq 'pal4') {
        $movies = if ($Pal4MoviesPath) { $Pal4MoviesPath } else {
            Join-Path (Split-Path -Parent $PSScriptRoot) 'Saved\Movies\PAL4-movies'
        }
        if ($Pal4MoviesPath -and -not (Test-Path -LiteralPath $movies -PathType Container)) {
            throw "PAL4 movie directory not found: $movies"
        }
        if (Test-Path -LiteralPath $movies -PathType Container) {
            $movieFiles = @(Get-ChildItem -LiteralPath $movies -Filter '*.mp4' -File)
            if ($movieFiles.Count -gt 0) {
                $plans += @{
                    Id = 'pal4'; Source = (Get-Item -LiteralPath $movies).FullName
                    Destination = '/sdcard/Download/PAL4/movies'; Files = $movieFiles
                }
            }
        }
    }

    $failed = $false
    foreach ($targetSerial in $targetSerials) {
        try {
            Copy-ToDevice $targetSerial $plans $tar
        }
        catch {
            Write-Host "[ERROR] Android device ${targetSerial}: $($_.Exception.Message)" -ForegroundColor Red
            $failed = $true
        }
    }
    if ($failed) { exit 1 }
    exit 0
}
catch {
    Write-Host "[ERROR] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
