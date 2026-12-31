param()

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$fonts = Join-Path $repoRoot 'View\Shared\Fonts'
$layouts = Join-Path $repoRoot 'ModelController\Pal.UI\Layouts'
$sharedData = Join-Path $repoRoot 'ModelController\Shared\Data'

function Copy-DirFiles([string]$source, [string]$destination, [string]$filter = '*') {
    if (-not (Test-Path $source)) { return 0 }
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    $count = 0
    Get-ChildItem -Path $source -File -Filter $filter |
        Where-Object { $_.Name -notlike '*.bak*' -and $_.Name -notlike '*.meta' -and $_.Name -notlike '*.import' } |
        ForEach-Object {
            Copy-Item -Path $_.FullName -Destination (Join-Path $destination $_.Name) -Force
            $count++
        }
    return $count
}

$fontCopies = 0
$unreal = Join-Path $repoRoot 'View\Unreal'
if (Test-Path $unreal) {
    foreach ($pattern in 'LXGWZhenKai*', 'ZhenKai-OFL.txt', 'Lora-*') {
        $fontCopies += Copy-DirFiles $fonts (Join-Path $unreal 'Script\Shared\Fonts') $pattern
    }
    $unrealLayoutCopies = 0
    $unrealLayoutCopies += Copy-DirFiles (Join-Path $layouts 'Shared') (Join-Path $unreal 'Script\Shared\Layouts')
    $unrealLayoutCopies += Copy-DirFiles (Join-Path $layouts 'Pal3') (Join-Path $unreal 'Script\Pal3.Frontend\Layouts')
    $unrealLayoutCopies += Copy-DirFiles (Join-Path $layouts 'Pal4') (Join-Path $unreal 'Script\Pal4.Frontend\Layouts')
    $unrealLayoutCopies += Copy-DirFiles (Join-Path $layouts 'Pal5') (Join-Path $unreal 'Script\Pal5.Frontend\Layouts')
    $catalogFolder = Join-Path $unreal 'Script\GameHost\Resources'
    [void][IO.Directory]::CreateDirectory($catalogFolder)
    $catalog = [IO.File]::ReadAllText((Join-Path $sharedData 'Games.json'))
    [IO.File]::WriteAllText((Join-Path $catalogFolder 'Games.json'), $catalog, [Text.UTF8Encoding]::new($false))
    $dataCopies = 1
    Write-Host "Unreal synced: layouts=$unrealLayoutCopies data=$dataCopies"
}
