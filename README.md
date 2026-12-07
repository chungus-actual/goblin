# Goblin

Frameless DECK-styled terminal for Windows. Native shells over ConPTY, tabs in the title bar, a NAV tab that watches every tab at once.

| | |
|---|---|
| Host | .NET Framework 4.8 WinForms (in-box) + WebView2 |
| Terminal | xterm.js 5.5 + WebGL, fit, unicode11, web-links |
| Shells | Claude Code, PowerShell 7, Windows PowerShell, cmd, each WSL distro, Git Bash (detected at start) |
| Per tab | own ConPTY + job object (tree kill on close, CPU / memory / process accounting) |
| State | `%LOCALAPPDATA%\Goblin\state.json` |
| Install | `.\install.ps1` (`-ContextMenu` adds "Goblin here" to folders); never stops a running Goblin, the new build loads on next launch |
| Launch | `Goblin.exe [dir]`, `Goblin.exe -s <shell> <dir>`; a second launch hands off to the running window |
| Debug | `GOBLIN_CDP_PORT=9333` (DevTools protocol), `GOBLIN_DEVTOOLS=1`, `GOBLIN_PROFILE=test` (separate window, state, webview profile) |

## Keys

| Key | Action |
|---|---|
| Ctrl+Shift+T | launcher |
| Ctrl+Shift+D | duplicate tab |
| Ctrl+Shift+W | close tab (live tabs: press twice) |
| Ctrl+Tab / Ctrl+Shift+Tab | next / previous (NAV included) |
| Ctrl+` | NAV |
| Ctrl+1..9 | tab n |
| Ctrl+C with selection, Ctrl+Shift+C | copy |
| Ctrl+V, Ctrl+Shift+V, right-click | paste (right-click copies when there is a selection) |
| Ctrl+= / Ctrl+- / Ctrl+0 | font size |
| Ctrl+click | open link |
| Launcher: Alt+1..9, ↑↓, Tab, Enter | shell, pick, complete path, launch |
| NAV: 1..9, N | open tab, launcher |
| Exited tab: Enter | restart |

## state.json

| Key | Default | |
|---|---|---|
| `Roots` | `[]` | `[{ "Path": "E:\\Hobbies\\Tech", "Depth": 2 }]` folders listed in the launcher |
| `Font` | | terminal font family, ahead of the bundled JetBrains Mono / Nerd Font v3 / Hack NF chain |
| `FontSize` | 14 | |
| `WebGL` | true | false = DOM renderer, ~55 MB less, slower on heavy output |
| `Claude` | | path to claude.exe when not in `~\.local\bin` or PATH |

## NAV states

| | |
|---|---|
| LIVE | output streaming without typing (phosphor) |
| READY | was live 3 s+, went quiet while you were elsewhere; flashes the taskbar |
| QUIET | idle |
| EXIT n | process ended |

Taskbar: marquee while any tab is live, full bar when one is ready.
