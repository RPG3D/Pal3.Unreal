# Windows entry point; PowerShell 5.1 compatible.
# With no platform argument, copies to every connected Android/iOS device.
param(
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments
)

$ErrorActionPreference = 'Stop'

function Show-Help {
    Write-Host @'
CopyGameDataToMobile.bat [android|ios|both] [all|pal3|pal3a|pal4] [options]

  (no platform)  Copy to every connected device: Android and iOS.
  android        Copy to /sdcard/Download/PAL3, PAL3A, PAL4/gamedata
                 (incremental size-based sync, uses adb).
  ios            Copy to the app's Documents/PAL3, PAL3A, PAL4/gamedata
                 (incremental size-based sync, requires Python +
                 pymobiledevice3 and uses HouseArrest/AFC). Then open
                 Data Folder in SharpDemo, choose the shared folder under
                 Files > On My iPad and tap Import App Data.
  both           All connected devices; platforms without usable tools or devices are skipped.

Examples:
  CopyGameDataToMobile.bat
  CopyGameDataToMobile.bat all
  CopyGameDataToMobile.bat -DryRun
  CopyGameDataToMobile.bat android all
  CopyGameDataToMobile.bat ios pal4

Use "... android --help" or "... ios --help" for platform-specific options.
-Serial/-AdbPath go to Android and -Udid/-PythonPath go to iOS automatically.
'@
}

$helpOptions = @('-h', '--help', '/?', '-Help')
if ($Arguments -and $Arguments[0] -in $helpOptions) {
    Show-Help
    exit 0
}

$target = 'both'
$rest = @()
if ($Arguments -and $Arguments.Count -gt 0) {
    $rest = @($Arguments)
    $first = $Arguments[0].ToLowerInvariant()
    if ($first -in @('android', 'ios', 'both')) {
        $target = $first
        $rest = @($Arguments | Select-Object -Skip 1)
    }
    elseif ($first -in @('all', 'pal3', 'pal3a', 'pal4') -or $first.StartsWith('-')) {
        $target = 'both'
    }
    else {
        Write-Host "Unknown target '$($Arguments[0])'. Use android, ios, both, or omit it." -ForegroundColor Red
        Show-Help
        exit 1
    }
}

# Normalize platform-specific help before passing options to the child script.
if ($rest.Count -gt 0 -and $rest[0] -in $helpOptions) {
    if ($target -eq 'both') {
        Show-Help
        exit 0
    }
    $rest = @('-Help')
}

# Array splatting inside this process would pass "-Name value" as positional
# arguments. Launch child PowerShell processes so they parse them normally.
$powershell = (Get-Process -Id $PID).Path
function Invoke-CopyScript([string]$Script, [string[]]$ChildArgs, [bool]$IfAvailable) {
    $invokeArgs = @($ChildArgs)
    if ($IfAvailable) { $invokeArgs += @('-IfAvailable', '-AllDevices') }
    & $powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File $Script @invokeArgs | Out-Host
    return $LASTEXITCODE
}

function Split-BothArguments([string[]]$Tokens) {
    $common = @()
    $android = @()
    $ios = @()
    for ($index = 0; $index -lt $Tokens.Count; $index++) {
        $token = $Tokens[$index]
        if ($token -in @('-Serial', '--serial', '-AdbPath')) {
            $android += $token
            if ($index + 1 -lt $Tokens.Count) { $android += $Tokens[++$index] }
        }
        elseif ($token -in @('-Udid', '--udid', '-PythonPath')) {
            $ios += $token
            if ($index + 1 -lt $Tokens.Count) { $ios += $Tokens[++$index] }
        }
        else {
            $common += $token
        }
    }
    return @{ Common = $common; Android = $android; Ios = $ios }
}

$androidScript = Join-Path $PSScriptRoot 'CopyGameDataToAndroid.ps1'
$iosScript = Join-Path $PSScriptRoot 'CopyGameDataToIOS.ps1'

if ($target -eq 'both') {
    $split = Split-BothArguments $rest
    $androidArgs = @($split.Common) + @($split.Android)
    $iosArgs = @($split.Common) + @($split.Ios)
    $statuses = @(
        (Invoke-CopyScript $androidScript $androidArgs $true),
        (Invoke-CopyScript $iosScript $iosArgs $true)
    )
    if ($statuses | Where-Object { $_ -notin @(0, 2) }) { exit 1 }
    if ($statuses -contains 0) { exit 0 }
    Write-Host 'No connected Android or iOS device.'
    exit 1
}
if ($target -eq 'android') {
    exit (Invoke-CopyScript $androidScript $rest $false)
}
exit (Invoke-CopyScript $iosScript $rest $false)
