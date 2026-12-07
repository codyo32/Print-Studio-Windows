# Builds p900color.dll: Little CMS + the original p900shim.c (unchanged) + p900win.c.
# Needs Zig (winget install zig.zig). Output goes next to the app project so it ships with the build.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$lcms = Join-Path $here '..\..\Sources\CLcms2'
$out = Join-Path $here '..\KalinaPrintStudio\native'
New-Item -ItemType Directory -Force $out | Out-Null

$zig = (Get-Command zig -ErrorAction SilentlyContinue).Source
if (-not $zig) {
    $zig = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter zig.exe -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $zig) { throw 'Zig not found. Install it with: winget install zig.zig' }

$sources = @(Get-ChildItem (Join-Path $lcms 'src') -Filter *.c | ForEach-Object FullName)
$sources += (Join-Path $lcms 'p900shim.c')
$sources += (Join-Path $here 'p900win.c')

& $zig cc -target x86_64-windows-gnu -shared -O2 -DNDEBUG `
    -I (Join-Path $lcms 'include') -I (Join-Path $lcms 'src') `
    '-Wl,--export-all-symbols' `
    -o (Join-Path $out 'p900color.dll') @sources
if ($LASTEXITCODE -ne 0) { throw "zig cc failed ($LASTEXITCODE)" }
Remove-Item (Join-Path $out 'p900color.lib'), (Join-Path $out 'p900color.pdb') -ErrorAction SilentlyContinue
Write-Host "Built $out\p900color.dll"
