# Builds Kalina Print Studio for Windows and installs it for this user.
#   Installs to %LOCALAPPDATA%\Programs\Kalina Print Studio and adds a Start menu shortcut.
#   Needs: .NET 8 SDK (winget install Microsoft.DotNet.SDK.8) and, to rebuild the color library, Zig (winget install zig.zig).
param([switch]$Open)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $here 'KalinaPrintStudio'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\Kalina Print Studio'

if (-not (Test-Path (Join-Path $proj 'native\p900color.dll'))) {
    & (Join-Path $here 'native\build.ps1')
}

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
Get-Process KalinaPrintStudio -ErrorAction SilentlyContinue | Stop-Process
& $dotnet publish $proj -c Release -o $dest --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Kalina Print Studio.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk)
$s.TargetPath = Join-Path $dest 'KalinaPrintStudio.exe'
$s.WorkingDirectory = $dest
$s.Description = 'Print photos with Little CMS color management'
$s.Save()

$profiles = Join-Path $env:APPDATA 'KalinaPrintStudio\Profiles'
New-Item -ItemType Directory -Force $profiles | Out-Null

# Photoshop script: keep a copy next to the app, and put it in every installed Photoshop's own
# Presets\Scripts folder so it stays in File > Scripts. That folder is in Program Files, so Windows asks
# once for administrator approval (Photoshop on Windows doesn't read scripts from the user's AppData).
$jsx = Join-Path $dest 'SendToPrintStudio.jsx'
Copy-Item (Join-Path $here 'Photoshop\SendToPrintStudio.jsx') $jsx -Force
$psFolders = @(Get-ChildItem 'C:\Program Files\Adobe' -Directory -Filter 'Adobe Photoshop*' -ErrorAction SilentlyContinue |
    Where-Object { Test-Path (Join-Path $_.FullName 'Presets\Scripts') })
$needCopy = @($psFolders | Where-Object {
    $t = Join-Path $_.FullName 'Presets\Scripts\SendToPrintStudio.jsx'
    -not (Test-Path $t) -or (Get-FileHash $t).Hash -ne (Get-FileHash $jsx).Hash })
if ($needCopy.Count) {
    $targets = ($needCopy | ForEach-Object { "'" + (Join-Path $_.FullName 'Presets\Scripts') + "'" }) -join ','
    $cmd = "foreach (`$d in @($targets)) { Copy-Item '$jsx' `$d -Force }"
    try { $cmd | Invoke-Expression -ErrorAction Stop } catch {
        Write-Host "Adding the Photoshop script to File > Scripts needs administrator approval..."
        try { Start-Process powershell -Verb RunAs -Wait -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', $cmd -ErrorAction Stop } catch {}
    }
}
$inMenu = @($psFolders | Where-Object { Test-Path (Join-Path $_.FullName 'Presets\Scripts\SendToPrintStudio.jsx') } | ForEach-Object Name)

Write-Host "Installed to $dest"
Write-Host "Start menu: Kalina Print Studio"
Write-Host "Paper profiles go in: $profiles"
if ($inMenu.Count) {
    Write-Host "Photoshop: restart it, then File > Scripts > SendToPrintStudio  ($($inMenu -join ', '))"
} else {
    Write-Host "Photoshop: File > Scripts > Browse... and pick $jsx"
    Write-Host "  (to add it to File > Scripts, run this installer again and approve the administrator prompt)"
}
if ($Open) { Start-Process (Join-Path $dest 'KalinaPrintStudio.exe') }
