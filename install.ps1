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
Get-Process Goblin -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" } | Stop-Process -Force
New-Item -ItemType Directory -Force $dest | Out-Null
$keep = 'Goblin.exe', 'Goblin.exe.config', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll'
foreach ($f in $keep) { Copy-Item "$root\bin\$f" $dest -Force }
if (Test-Path "$dest\web") { Remove-Item "$dest\web" -Recurse -Force }
Copy-Item "$root\bin\web" "$dest\web" -Recurse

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
"installed $dest ({0:N1} MB)" -f ((Get-ChildItem $dest -Recurse | Measure-Object Length -Sum).Sum / 1MB)
