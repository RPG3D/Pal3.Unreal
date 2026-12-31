[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EngineRoot,
    [ValidateSet('Win64','Mac','Android','IOS')][string]$Platform = 'Win64',
    [ValidateSet('Development','Shipping','Debug','DebugGame','Test')][string]$Configuration = 'Development',
    [ValidateSet('x64','arm64','IOSSimulator')][string]$Architecture,
    [ValidateSet('Game','Client','Server')][string]$TargetType = 'Game',
    [string]$ArchiveDirectory,
    [switch]$SkipCook
)
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
# A finished commandlet may still have a process handle in the build host.
if (Get-Process UnrealEditor* -ErrorAction SilentlyContinue | Where-Object { $_.HasExited -ne $true }) {
    throw 'Close the editor before packaging shared managed outputs.'
}
$engine = if (Test-Path -LiteralPath (Join-Path $EngineRoot 'Engine/Build')) { Join-Path $EngineRoot 'Engine' } else { $EngineRoot }
$windowsHost = [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)
$build = Join-Path $engine $(if ($windowsHost) { 'Build/BatchFiles/Build.bat' } else { 'Build/BatchFiles/Mac/Build.sh' })
$uat = Join-Path $engine $(if ($windowsHost) { 'Build/BatchFiles/RunUAT.bat' } else { 'Build/BatchFiles/RunUAT.sh' })
$hostPlatform = if ($windowsHost) { 'Win64' } else { 'Mac' }
$project = Join-Path $projectRoot 'PalUnreal.uproject'
$target = if ($TargetType -eq 'Game') { 'PalUnreal' } else { 'PalUnreal' + $TargetType }
if (!(Test-Path -LiteralPath (Join-Path $projectRoot "Source/$target.Target.cs"))) {
    throw "This project has no $TargetType native target ($target.Target.cs). Add that target before packaging it."
}
function CheckExit([string]$Step) { if ($LASTEXITCODE -ne 0) { throw "$Step failed ($LASTEXITCODE)." } }
$mobile = $Platform -in 'Android','IOS'
$managedArch = $Architecture
if (!$managedArch) {
    $armMac = $Platform -eq 'Mac' -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64'
    $managedArch = if ($mobile -or $armMac) { 'arm64' } else { 'x64' }
}
if (($Platform -eq 'Android' -and $managedArch -ne 'arm64') -or
    ($Platform -eq 'Win64' -and $managedArch -ne 'x64') -or
    ($Platform -eq 'IOS' -and $managedArch -eq 'x64') -or
    ($Platform -ne 'IOS' -and $managedArch -eq 'IOSSimulator')) {
    throw "Unsupported $Platform architecture $managedArch."
}

# Refresh the shared UHT/<target type> output for the actual destination.
# Build the native binary and receipt once, leaving deployment to BuildCookRun.
$archArgs = @()
if ($Architecture) { $archArgs += "-architecture=$Architecture" }
$glue = Join-Path $projectRoot "Intermediate/UnrealSharp/UHT/$TargetType"
$glueProject = Join-Path $glue 'PalUnreal/PalUnreal.csproj'
$lastTarget = Join-Path $glue 'LastBuildTarget.txt'
$glueKey = "$Platform-$managedArch-$Configuration"
$uhtArgs = @()
if (!(Test-Path -LiteralPath $glueProject) -or !(Test-Path -LiteralPath $lastTarget) -or
    (Get-Content -LiteralPath $lastTarget -First 1) -ne $glueKey) {
    $uhtArgs += '-ForceHeaderGeneration'
}
& $build $target $Platform $Configuration "-Project=$project" -WaitMutex -SkipDeploy @archArgs @uhtArgs
CheckExit "$Platform native target and glue"
if (!(Test-Path -LiteralPath $glueProject)) { throw "Missing $TargetType glue project: $glueProject" }
# UBT records UnrealSharp.Automation under ScriptModules.UBT, while UAT -NoCompile reads ScriptModules.
$uatScriptModules = Join-Path $projectRoot "Intermediate/ScriptModules"
$ubtAutomationRecord = Join-Path $projectRoot "Intermediate/ScriptModules.UBT/UnrealSharp.Automation.json"
$uatAutomationRecord = Join-Path $uatScriptModules "UnrealSharp.Automation.json"
# Refresh the record after plugin upgrades even when the old file still exists.
if (Test-Path -LiteralPath $ubtAutomationRecord) {
    [void][IO.Directory]::CreateDirectory($uatScriptModules)
    Copy-Item -LiteralPath $ubtAutomationRecord -Destination $uatAutomationRecord -Force
}
if ($uhtArgs) { Set-Content -LiteralPath $lastTarget -Value $glueKey -Encoding ascii }
$projectArgs = @("-ScriptsForProject=$project", "-Project=$project", "-ScriptDir=$projectRoot", '-NoCompile')
$targetArgs = @("-TargetPlatform=$Platform", "-TargetArchitecture=$managedArch", "-UETargetType=$TargetType", "-UEBuildConfig=$Configuration")
$flat = Join-Path $projectRoot 'Binaries/Managed/net10.0'
if ($mobile) {
    # Publish runtime and glue for this target before building user assemblies.
    # Editor bindings are generated separately for the cook host below.
    # Keep the chosen configuration for MC projects outside the generated UE solution.
    & $uat PackageProjectMobile @projectArgs @targetArgs '-UserParams=-p:ShouldUnsetParentConfigurationAndPlatform=false'
} else {
    $managedArchive = Join-Path $projectRoot "Content/Managed/$Platform"
    [void][IO.Directory]::CreateDirectory($managedArchive)
    & $uat PackageProject @projectArgs @targetArgs "-ArchiveDirectory=$managedArchive"
}
CheckExit 'Ordinary managed solution publication'
& $build PalUnrealEditor $hostPlatform Development "-Project=$project" -WaitMutex
CheckExit 'Cook editor prerequisite'
# An older desktop staging rule copied the Game installed marker into the
# development folder. Editor builds must use their own generated glue/host.
$installed = Join-Path $flat 'UnrealSharpBuild.flag'
if (Test-Path -LiteralPath $installed) { Remove-Item -LiteralPath $installed }
& $uat BuildUserGlue @projectArgs -TargetType=Editor -TargetConfiguration=Development "-OutputDirectory=$flat"
CheckExit 'Editor glue'
& $uat BuildUserSolution @projectArgs -TargetConfiguration=Development "-OutputPath=$flat"
CheckExit 'Editor managed solution'
. (Join-Path $PSScriptRoot 'ScriptTools/ManagedUiLoadOrder.ps1')
Repair-UserLoadOrder $flat
if ($mobile) { Repair-UserLoadOrder (Join-Path $projectRoot "Content/Managed/$Platform") }
else { Repair-UserLoadOrder (Join-Path $managedArchive 'Binaries/Managed/net10.0') }
& dotnet run --project (Join-Path $projectRoot 'Tools/ManagedModules/Tests/ManagedModules.Tests.csproj') -c Release -- --verify Editor $Platform
CheckExit 'Managed delivery checks'
if (!$ArchiveDirectory) { $ArchiveDirectory = Join-Path $projectRoot ("ArchivedBuilds/" + $Platform + '-' + $Configuration) }
$package = @('BuildCookRun',"-project=$project",'-SkipBuild',"-Target=$target","-TargetPlatform=$Platform","-ClientConfig=$Configuration",'-Pak','-Stage','-Archive','-package','-nocompileuat',"-archivedirectory=$ArchiveDirectory")
if ($SkipCook) { $package += '-skipcook' } else { $package += '-Cook' }
try {
    & $uat @package @archArgs
    CheckExit 'UE package'
} finally {
    # Starting the cook editor can rebuild UserCode.LoadOrder.json from the
    # UE solution alone. Restore the shared frontend and rendering dependencies.
    if (!$SkipCook) { Repair-UserLoadOrder $flat }
}
if (!$SkipCook) {
    & dotnet run --project (Join-Path $projectRoot 'Tools/ManagedModules/Tests/ManagedModules.Tests.csproj') -c Release --no-build -- --verify Editor
    CheckExit 'Post-cook editor delivery check'
}
if ($Platform -eq 'Android') {
    $archiveRoot = [IO.Path]::GetFullPath($ArchiveDirectory)
    $namedApk = Join-Path $archiveRoot "PalUnreal-Android-$Configuration-$managedArch.apk"
    $uatApk = Join-Path $archiveRoot "PalUnreal-$managedArch.apk"
    if ((Test-Path -LiteralPath $uatApk) -and ($uatApk -ne $namedApk)) {
        Copy-Item -LiteralPath $uatApk -Destination $namedApk -Force
    }
}
