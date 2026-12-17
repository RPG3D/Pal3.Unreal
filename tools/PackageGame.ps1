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
if (Get-Process UnrealEditor* -ErrorAction SilentlyContinue) { throw 'Close the editor before packaging shared managed outputs.' }
$engine = if (Test-Path -LiteralPath (Join-Path $EngineRoot 'Engine/Build')) { Join-Path $EngineRoot 'Engine' } else { $EngineRoot }
$windowsHost = [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)
$build = Join-Path $engine $(if ($windowsHost) { 'Build/BatchFiles/Build.bat' } else { 'Build/BatchFiles/Mac/Build.sh' })
$uat = Join-Path $engine $(if ($windowsHost) { 'Build/BatchFiles/RunUAT.bat' } else { 'Build/BatchFiles/RunUAT.sh' })
$hostPlatform = if ($windowsHost) { 'Win64' } else { 'Mac' }
$project = Join-Path $projectRoot 'SharpDemo.uproject'
$target = if ($TargetType -eq 'Game') { 'SharpDemo' } else { 'SharpDemo' + $TargetType }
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
$glueProject = Join-Path $glue 'SharpDemo/SharpDemo.csproj'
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
if ($uhtArgs) { Set-Content -LiteralPath $lastTarget -Value $glueKey -Encoding ascii }
$projectArgs = @("-ScriptsForProject=$project", "-Project=$project", "-ScriptDir=$projectRoot", '-NoCompile')
$targetArgs = @("-TargetPlatform=$Platform", "-TargetArchitecture=$managedArch", "-UETargetType=$TargetType", "-UEBuildConfig=$Configuration")
if ($mobile) {
    & $uat PackageProjectMobile @projectArgs @targetArgs
} else {
    $managedArchive = Join-Path $projectRoot "Content/Managed/$Platform"
    [void][IO.Directory]::CreateDirectory($managedArchive)
    & $uat PackageProject @projectArgs @targetArgs "-ArchiveDirectory=$managedArchive"
}
CheckExit 'Ordinary managed solution publication'
& $build SharpDemoEditor $hostPlatform Development "-Project=$project" -WaitMutex
CheckExit 'Cook editor prerequisite'
$flat = Join-Path $projectRoot 'Binaries/Managed/net10.0'
# An older desktop staging rule copied the Game installed marker into the
# development folder. Editor builds must use their own generated glue/host.
$installed = Join-Path $flat 'UnrealSharpBuild.flag'
if (Test-Path -LiteralPath $installed) { Remove-Item -LiteralPath $installed }
& $uat BuildUserGlue @projectArgs -TargetType=Editor -TargetConfiguration=Development "-OutputDirectory=$flat"
CheckExit 'Editor glue'
& $uat BuildUserSolution @projectArgs -TargetConfiguration=Development "-OutputPath=$flat"
CheckExit 'Editor managed solution'
& dotnet run --project (Join-Path $projectRoot 'tools/ManagedModules/Tests/ManagedModules.Tests.csproj') -c Release -- --verify Editor $Platform
CheckExit 'Managed delivery checks'
if (!$ArchiveDirectory) { $ArchiveDirectory = Join-Path $projectRoot ("ArchivedBuilds/" + $Platform + '-' + $Configuration) }
$package = @('BuildCookRun',"-project=$project",'-SkipBuild',"-Target=$target","-TargetPlatform=$Platform","-ClientConfig=$Configuration",'-Pak','-Stage','-Archive','-package','-nocompileuat',"-archivedirectory=$ArchiveDirectory")
if ($SkipCook) { $package += '-skipcook' } else { $package += '-Cook' }
& $uat @package @archArgs
CheckExit 'UE package'
