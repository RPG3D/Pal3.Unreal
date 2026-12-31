param()

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$errors = New-Object System.Collections.Generic.List[string]
$neutralRoots = @((Join-Path $repoRoot 'ModelController'), (Join-Path $repoRoot 'View\Shared'))

function Add-Error([string]$message) { $script:errors.Add($message) }

function Test-BuildPath([string]$fullName) {
    return ($fullName -like '*\bin\*' -or $fullName -like '*\obj\*' -or
            $fullName -like '*\Library\*' -or $fullName -like '*\Logs\*')
}

$neutralRoots += Join-Path $repoRoot 'View\Cli\Pal.Rendering.NullRhi'
$neutralRoots += Join-Path $repoRoot 'View\Cli\PalUiFramework.Null'

# 1. MC and shared frontend projects must be engine-neutral and path-clean.
Get-ChildItem -Path $neutralRoots -Recurse -Filter '*.csproj' | ForEach-Object {
    $text = Get-Content -Raw -LiteralPath $_.FullName
    if ($text -match 'UnrealSharp|Godot\.NET|GodotSharp|UnityEngine|SharpDemoDir|D:\\UEProject|D:\\Code\\|CoreBuild') {
        Add-Error "Shared project references forbidden dependency/path: $($_.FullName)"
    }
}

# 2. MC and shared frontend C# sources must not import engine namespaces.
Get-ChildItem -Path $neutralRoots -Recurse -Filter '*.cs' |
    Where-Object { -not (Test-BuildPath $_.FullName) } | ForEach-Object {
    $text = Get-Content -Raw -LiteralPath $_.FullName
    if ($text -match '(?m)^\s*(?:global\s+)?using\s+(?:static\s+|\w+\s*=\s*)?(?:global::)?(Godot|UnityEngine|UnityEditor|UnrealSharp)\b' -or
        $text -match '(?m)^\s*#if\s+.*(GODOT|UE_BUILD|UNREAL|UNITY_)') {
        Add-Error "Shared source imports engine namespace/macro: $($_.FullName)"
    }
}

# 3. Non-Unreal View projects must not keep old SharpDemo/Core links.
$viewRoots = @('View\Shared', 'View\Cli', 'Tests', 'Tools')
foreach ($rel in $viewRoots) {
    $root = Join-Path $repoRoot $rel
    if (-not (Test-Path $root)) { continue }
    Get-ChildItem -Path $root -Recurse -Include '*.csproj','*.props','*.targets','*.ps1','*.cs' |
        Where-Object {
            -not (Test-BuildPath $_.FullName) -and $_.Name -notlike '*.bak*' -and
            $_.Name -ne 'verify-boundaries.ps1'
        } | ForEach-Object {
        $text = Get-Content -Raw -LiteralPath $_.FullName
        if ($text -match 'SharpDemoDir|D:\\UEProject\\SharpDemo|D:/UEProject/SharpDemo|DotNetPal\\Core|DotNetPal/Code') {
            Add-Error "Old external path remains: $($_.FullName)"
        }
    }
}

# 4. Reject local data and captures.
$tracked = git -C $repoRoot ls-files
if ($LASTEXITCODE -ne 0) { throw 'Could not list tracked files.' }
foreach ($file in $tracked) {
    if ($file -match '(^|/)(gujian3-keys|archive-keys)\.json$|\.(rdc|apk)$|(^|/)libRuntimeCodecs\.so$') {
        Add-Error "Tracked local artifact: $file"
    }
}

# 6. Shared presenters may only depend on portable UI contracts.
$gameUiRoots = @('View\Shared\Pal.UI.Frontend','View\Shared\Pal3.UI.Frontend',
    'View\Shared\Pal4.UI.Frontend','View\Shared\Pal5.UI.Frontend',
    'View\Unreal\Script')
foreach ($rel in $gameUiRoots) {
    Get-ChildItem -LiteralPath (Join-Path $repoRoot $rel) -Recurse -File |
        Where-Object { $_.Extension -in @('.cs','.csproj') -and -not (Test-BuildPath $_.FullName) } | ForEach-Object {
        if ((Get-Content -Raw -LiteralPath $_.FullName) -match '\b(PalMyGuiHost|MyGuiPage|MyGuiNative)\b') {
            Add-Error "Game UI must use PalUiFramework: $($_.FullName)"
        }
    }
}
# 7. Game-specific readers and resource conventions belong upstream of the
# engine and host rendering assemblies. Check project references and source.
$renderRoots = @('View\Shared\Pal.Rendering', 'View\Cli\Pal.Rendering.NullRhi', 'View\Unreal\Script\Shared\Rendering')
foreach ($rel in $renderRoots) {
    Get-ChildItem -LiteralPath (Join-Path $repoRoot $rel) -Recurse -File |
        Where-Object { $_.Extension -in @('.cs','.csproj','.asmdef') -and -not (Test-BuildPath $_.FullName) } |
        ForEach-Object {
            $source = Get-Content -Raw -LiteralPath $_.FullName
            if ($source -match '\b(?:[UAF]?Pal[345]|Gujian[0-9])|\.Frontend\b') {
                Add-Error "Rendering depends on a game or frontend: $($_.FullName)"
            }
        }
}
if ($errors.Count -eq 0) {
    Write-Host 'Boundary check passed.'
    exit 0
}
$errors | ForEach-Object { Write-Error $_ }
exit 1
