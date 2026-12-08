# Goblin

A frameless terminal for Windows. Tabs live in the title bar, and a NAV tab watches all of them at once: what each one is printing, whether it's busy, and which one finished while you were somewhere else.

![NAV overview with three tabs: a finished git log in PowerShell, a finished site build in WSL and a live dev server in cmd](docs/screenshots/nav.png)

![A PowerShell tab with the settings drawer open](docs/screenshots/settings.png)

## Features

- Native shells over ConPTY: PowerShell 7, Windows PowerShell, cmd, every WSL distro, Git Bash and Claude Code, detected at start
- xterm.js with WebGL, Nerd Font glyphs and clickable links
- NAV overview: a live preview card per tab with CPU, memory, process count and output activity; tabs that went quiet while you were away are marked READY
- Claude Code token counts per tab (input, output, cache, context), read from Claude Code's own session files, so they work with any provider: a plan, an API key, Bedrock or Vertex
- Launcher with recent folders, path completion and one-click reopen of closed tabs
- Profiles: save a shell, folder and args from the launcher with an emoji, a name and their own color scheme and accent; each one is a chip in the launcher, and its tabs carry the emoji and name
- Each tab follows the folder its prompt is in (OSC 7 / OSC 9;9) and shows its git branch
- Settings drawer: window opacity with a clear, blur or Mica backdrop, font, cursor, a color scheme and accent per shell, renderer and scrollback
- Shells run in the host process, so if the web view crashes the page is rebuilt with every tab and its recent output

## Requirements

- Windows 10 1809 or later, or Windows 11
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (already on Windows 11)
- .NET SDK 10 to build (the app targets .NET Framework 4.8, which ships with Windows)

## Install

```powershell
git clone https://github.com/chungus-actual/goblin
cd goblin
.\install.ps1
```

This builds to `bin\`, copies Goblin to `%LOCALAPPDATA%\Programs\Goblin` and adds a Start menu shortcut.

| Option | |
|---|---|
| `-ContextMenu` | adds "Goblin here" to folder right-click menus |
| `-Dotnet <path>` | a `dotnet.exe` that isn't on PATH |

## Use

```
Goblin.exe [folder]
Goblin.exe -s <shell> <folder>      shell: pwsh, powershell, cmd, bash, cc, wsl:<distro>
```

A second launch opens a tab in the running window.

| Key | Action |
|---|---|
| Ctrl+Shift+T | launcher |
| Ctrl+Shift+D | duplicate tab |
| Ctrl+Shift+W | close tab (press twice for a busy tab) |
| Ctrl+Tab / Ctrl+Shift+Tab | next / previous tab |
| Ctrl+` | NAV, or from NAV the oldest READY tab |
| Ctrl+1..8 / Ctrl+9 | tab n / last tab |
| Ctrl+, | settings |
| Ctrl+= / Ctrl+- / Ctrl+0 | font size |
| Ctrl+C with a selection, Ctrl+V, right-click | copy, paste |
| Ctrl+click | open link |

## Settings

Everything in the settings drawer is saved to `%LOCALAPPDATA%\Goblin\state.json`. Two things are only set there:

| Key | |
|---|---|
| `Roots` | folders whose subfolders the launcher lists: `[{ "Path": "C:\\src", "Depth": 2 }]` |
| `Schemes` | extra color schemes by name, using xterm.js theme keys (`background`, `foreground`, `cursor`, `black` .. `brightWhite`) |

## License

MIT. Bundled: [xterm.js](https://github.com/xtermjs/xterm.js) (MIT), [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) and [Barlow](https://github.com/jpt/barlow) (SIL OFL 1.1), [Symbols Nerd Font](https://github.com/ryanoasis/nerd-fonts) (MIT). License texts are in `web/vendor` and `web/fonts`.
