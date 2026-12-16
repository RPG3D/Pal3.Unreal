<# Build the shared Editor solution. Variant only affects the launch reminder. #>
param([ValidateSet('PAL3','PAL3A')][string]$Variant='PAL3A', [string]$EngineRoot=$env:UE_ENGINE_ROOT)
$ErrorActionPreference='Stop'
if (!$EngineRoot) { throw 'Set UE_ENGINE_ROOT or pass -EngineRoot.' }
$repoRoot=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$engine = if (Test-Path (Join-Path $EngineRoot 'Engine/Build')) { Join-Path $EngineRoot 'Engine' } else { $EngineRoot }
$uat = Join-Path $engine $(if ($env:OS -eq 'Windows_NT') { 'Build/BatchFiles/RunUAT.bat' } else { 'Build/BatchFiles/RunUAT.sh' })
$project = Join-Path $repoRoot 'SharpDemo.uproject'
$output = Join-Path $repoRoot 'Binaries/Managed/net10.0'
$common = @("-ScriptsForProject=$project", "-Project=$project", "-ScriptDir=$repoRoot", '-NoCompile', '-TargetConfiguration=Development')
& $uat BuildUserGlue @common -TargetType=Editor "-OutputDirectory=$output"
if ($LASTEXITCODE -ne 0) { throw 'Editor glue build failed.' }
& $uat BuildUserSolution @common "-OutputPath=$output"
if ($LASTEXITCODE -ne 0) { throw 'Managed solution build failed.' }
& dotnet run --project (Join-Path $repoRoot 'tools/ManagedModules/Tests/ManagedModules.Tests.csproj') -c Release -- --verify Editor
if ($LASTEXITCODE -ne 0) { throw 'Editor delivery checks failed.' }
Write-Host "Editor assemblies built. Select $Variant from the game menu."
