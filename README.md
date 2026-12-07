# Goblin

Frameless DECK-styled terminal for Windows. Native shells over ConPTY, tabs in the title bar, a NAV tab that watches every tab at once.

| | |
|---|---|
| Host | .NET Framework 4.8 WinForms (in-box) + WebView2 |
| Terminal | xterm.js 5.5 + WebGL, fit, unicode11, web-links |
| Shells | Claude Code, PowerShell 7, Windows PowerShell, cmd, each WSL distro, Git Bash (detected at start) |
| Per tab | own ConPTY + job object (tree kill on close, CPU / memory / process accounting); WebGL only while visible |
| Folder tracking | OSC 7 and OSC 9;9 from the shell prompt (DUP, FOLDER, branch, footer follow `cd`) |
| Tab names | Claude Code tabs take Claude's title, other tabs the current folder; duplicates numbered |
| History | last 12 closed tabs (and tabs open at quit): shell, folder, args; launcher row, one click reopens; nothing reopens by itself |
| Claude usage | NAV readout from Claude Code's own cache (`cachedUsageUtilization` in `~\.claude.json`): 5H / WK / per-model %, time to reset; dims when 6 h stale; never fetched |
| Recovery | shells run in the host: if the page or WebView2 dies, the page is rebuilt with every tab and its last ~768K chars of output; logged to `goblin.log` |
| Resize | while dragging: refit every 90 ms, PTY resized on pause (300 ms) or release |
| State | `%LOCALAPPDATA%\Goblin\state.json` |
| Install | `.\install.ps1` (`-ContextMenu` adds "Goblin here" to folders); never stops a running Goblin, the new build loads on next launch |
| Launch | `Goblin.exe [dir]`, `Goblin.exe -s <shell> <dir>`; a second launch hands off to the running window |
| Debug | `GOBLIN_CDP_PORT=9333` (DevTools protocol), `GOBLIN_DEVTOOLS=1`, `GOBLIN_PROFILE=test` (separate window, state, webview profile), `GOBLIN_NOGL=1`, `GOBLIN_WV_FLAGS` (replace WebView2 flags); page handle `window.goblin` |

## Keys

| Key | Action |
|---|---|
| Ctrl+Shift+T | launcher |
| Ctrl+Shift+D | duplicate tab |
| Ctrl+Shift+W | close tab (live tabs and running Claude Code: press twice; same for card CLOSE and quit) |
| Ctrl+Tab / Ctrl+Shift+Tab | next / previous (NAV included) |
| Ctrl+` | NAV; on NAV, oldest READY tab (else last tab) |
| Ctrl+1..8 / Ctrl+9 | tab n / last tab |
| Wheel on tab strip | scroll tabs |
| Ctrl+C with selection, Ctrl+Shift+C | copy |
| Ctrl+V, Ctrl+Shift+V, right-click | paste (right-click copies when there is a selection) |
| Ctrl+= / Ctrl+- / Ctrl+0 | font size |
| Ctrl+, | settings (gear in the title bar); changes apply live and save to state.json |
| Ctrl+click | open link |
| Launcher: Alt+1..9, ↑↓, Tab, Enter | shell, pick, complete path, launch |
| NAV: 1..9, N, Enter | open tab, launcher, oldest READY |
| Exited tab: Enter | restart |

## state.json

| Key | Default | |
|---|---|---|
| `Roots` | `[]` | `[{ "Path": "E:\\Hobbies\\Tech", "Depth": 2 }]` folders listed in the launcher |
| `Font` | | terminal font family, ahead of the bundled JetBrains Mono / Nerd Font v3 / Hack NF chain |
| `FontSize` | 14 | px; Ctrl+0 returns to the size Goblin started with |
| `LineHeight` | 1.12 | 1 = the font's natural height (Windows Terminal) |
| `WebGL` | true | false = DOM renderer, ~55 MB less, slower on heavy output |
| `Claude` | | path to claude.exe when not in `~\.local\bin` or PATH |
| `Opacity` | 1 | 0.2 to 1; below 1 the window is see-through |
| `Backdrop` | `clear` | behind a see-through window: `clear` (no blur), `blur` (acrylic), `mica` |
| `Cursor` / `CursorBlink` | `bar` / true | `bar`, `block`, `underline` |
| `Scrollback` | 10000 | lines per tab |
| `Scheme` / `Accent` | `DECK` / | default colour scheme; tab icon colour `#rrggbb` |
| `Profiles` | `{}` | per shell id (`cc`, `pwsh`, `wsl:Ubuntu`...): `{ "Scheme": "Tango Dark", "Accent": "#f2c879" }` |
| `Schemes` | `{}` | extra schemes by name, xterm theme keys: `background`, `foreground`, `cursor`, `selectionBackground`, `black` .. `brightWhite` |

## NAV states

| | |
|---|---|
| LIVE | output streaming without typing (phosphor) |
| READY | was live 3 s+, went quiet while you were elsewhere; flashes the taskbar |
| QUIET | idle |
| EXIT n | process ended |

Cards sort READY (oldest first), LIVE, QUIET, EXIT.

Taskbar: marquee while any tab is live, full bar when one is ready.
