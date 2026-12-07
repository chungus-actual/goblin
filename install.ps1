# Builds Goblin and installs it to %LOCALAPPDATA%\Programs\Goblin with a Start menu shortcut.
# -ContextMenu also adds "Goblin here" to folder right-click menus (HKCU only).
param([switch]$ContextMenu)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dotnet = Join-Path $root '..\Relay\.tools\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
& $dotnet build "$root\Goblin.csproj" -c Release -o "$root\bin" | Select-String -Pattern ' error |Build succeeded'
if ($LASTEXITCODE) { throw 'build failed' }

$dest = Join-Path $env:LOCALAPPDATA 'Programs\Goblin'
New-Item -ItemType Directory -Force $dest | Out-Null
# Never stop a running Goblin (it may host the session doing the install): files in use are
# renamed aside, which Windows allows, and the new build loads on the next launch.
Get-ChildItem $dest -Filter '*.old-*' -Recurse -ErrorAction SilentlyContinue | ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
function Set-Fresh($src, $dst) {
  if (Test-Path $dst) {
    try { Remove-Item $dst -Recurse -Force -ErrorAction Stop }
    catch { Rename-Item $dst ("{0}.old-{1}" -f (Split-Path $dst -Leaf), [DateTime]::Now.Ticks) }
  }
  Copy-Item $src $dst -Recurse
}
$keep = 'Goblin.exe', 'Goblin.exe.config', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll'
foreach ($f in $keep) { Set-Fresh "$root\bin\$f" "$dest\$f" }
Set-Fresh "$root\bin\web" "$dest\web"

$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Goblin.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk); $s.TargetPath = "$dest\Goblin.exe"; $s.WorkingDirectory = $env:USERPROFILE; $s.Save()

if ($ContextMenu) {
  foreach ($k in 'Directory\shell\Goblin', 'Directory\Background\shell\Goblin') {
    $arg = if ($k -like '*Background*') { '%V' } else { '%1' }
    New-Item -Force "HKCU:\Software\Classes\$k\command" | Out-Null
    Set-ItemProperty "HKCU:\Software\Classes\$k" -Name '(default)' -Value 'Goblin here'
    Set-ItemProperty "HKCU:\Software\Classes\$k" -Name 'Icon' -Value "$dest\Goblin.exe"
    Set-ItemProperty "HKCU:\Software\Classes\$k\command" -Name '(default)' -Value "`"$dest\Goblin.exe`" `"$arg`""
  }
}
$running = @(Get-Process Goblin -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" }).Count
"installed $dest" + $(if ($running) { " (running copy keeps the old build until relaunch)" } else { "" })
