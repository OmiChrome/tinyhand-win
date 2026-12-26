<#
.SYNOPSIS
  Update the tinyhand/ submodule (the original nilbuild/tinyhand) to its latest commit and show
  what changed, so the changes can be ported. -CopyAssets also copies new or changed hands and sounds,
  and shrinks the copied images losslessly with optimize-images.py.

.EXAMPLE
  ./scripts/sync-upstream.ps1
  ./scripts/sync-upstream.ps1 -CopyAssets
#>
param([switch]$CopyAssets)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$before = (git -C tinyhand rev-parse HEAD).Trim()
git submodule update --init --remote tinyhand
$after = (git -C tinyhand rev-parse HEAD).Trim()

if ($before -eq $after) {
    Write-Host "tinyhand is already at the latest commit ($($after.Substring(0, 7)))."
    return
}

Write-Host "tinyhand moved $($before.Substring(0, 7)) -> $($after.Substring(0, 7))`n"
git -C tinyhand log --oneline "$before..$after"
Write-Host "`nChanged files:"
git -C tinyhand diff --stat "$before..$after"

if ($CopyAssets) {
    $changed = git -C tinyhand diff --name-only "$before..$after" |
        Where-Object { $_ -like 'assets/hand_*.png' -or $_ -like 'assets/sounds/*.wav' -or $_ -like 'assets/menubar_*.png' }
    $images = @()
    foreach ($file in $changed) {
        # The original's menu bar icons are the tray icons here.
        $dest = Join-Path $root ($file -replace 'menubar_', 'tray_')
        Copy-Item (Join-Path 'tinyhand' $file) $dest -Force
        Write-Host "copied $file"
        if ($dest -like '*.png') { $images += $dest }
    }

    # Shrink the copied images without changing any visible pixel (see scripts/optimize-images.py).
    if ($images.Count -gt 0) {
        $python = Get-Command python, python3 -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($python) {
            & $python.Source -I (Join-Path $PSScriptRoot 'optimize-images.py') @images
            if ($LASTEXITCODE -ne 0) { throw 'optimize-images.py failed' }
        } else {
            Write-Warning "Python not found, so the copied images weren't shrunk. Install Python, then run:`n  pip install pillow numpy pyoxipng`n  python -I scripts/optimize-images.py $($images -join ' ')"
        }
    }
}

Write-Host "`nPort the changes in tinyhand/Sources to src/TinyHand (Windows, and what Linux shares) and src/TinyHand.Mac, then commit the submodule bump."
