# UAT emits only solution entries. Load shared MC and UI dependencies before the game frontends.
function Repair-UserLoadOrder([string]$Directory) {
    $manifestPath = Join-Path $Directory 'UserCode.LoadOrder.json'
    if (!(Test-Path -LiteralPath $manifestPath)) { return }
    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    $order = @(
        'GameHost.Contracts', 'Pal.UI', 'PalUiFramework', 'Pal.UI.Frontend', 'GameHost.Contracts.Unreal',
        'Pal.Rendering', 'Pal.Rendering.Unreal', 'Pal.UI.Unreal',
        'Pal.Rw', 'Pal.SceneRuntime', 'Pal3.Core', 'PalUnreal.RuntimeGlue', 'GameHost',
        'Pal5.Core', 'Pal4.Core', 'Pal3.Runtime', 'ManagedPalUnreal', 'Pal5.Runtime', 'Pal3.UI.Frontend', 'Pal4.UI.Frontend', 'Pal3.Rendering', 'Pal4.Rendering', 'Pal5.Rendering', 'Pal5.UI.Frontend',
        'Pal4.Frontend', 'Pal3.Frontend', 'Pal5.Frontend'
    )
    foreach ($existing in @($manifest.LoadOrder)) { if ($order -notcontains $existing) { $order += $existing } }
    $filtered = @($order | Where-Object { Test-Path -LiteralPath (Join-Path $Directory ($_ + '.dll')) })
    $out = [ordered]@{ Priority = [int]$manifest.Priority; Collectible = [bool]$manifest.Collectible; LoadOrder = $filtered }
    $out | ConvertTo-Json -Compress | Set-Content -LiteralPath $manifestPath -Encoding utf8
}
