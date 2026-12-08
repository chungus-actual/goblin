# Goblin

A frameless terminal for Windows and macOS. Tabs live in the title bar or a rail beside the terminal, and NAV watches all of them at once: what each one is printing, whether it's busy, and which one finished while you were somewhere else.

![NAV overview with four tabs: a Claude Code session with its subagents, worktrees and background shells, a finished site build in Git Bash, a live dev server in cmd opened from a profile, and a git log in PowerShell](docs/screenshots/nav.png)

![NAV as a rail beside a Claude Code tab: a card per tab, the session's agent tree on its card, and Remote Control in the footer](docs/screenshots/rail.png)

![A PowerShell tab with the settings drawer open, NAV set to the rail](docs/screenshots/settings.png)

## Features

- Native shells, detected at start:
  - Windows (ConPTY): PowerShell 7, Windows PowerShell, cmd, every WSL distro, Git Bash and Claude Code
  - macOS (a PTY per tab): your login shell, zsh, bash, fish, Nushell, PowerShell 7 and Claude Code, each started as a login shell so PATH comes from your profile
- xterm.js with WebGL, Nerd Font glyphs and clickable links
- NAV overview: a live preview card per tab with CPU, memory, process count and output activity; tabs that went quiet while you were away are marked READY
- NAV as a left rail instead (Settings > Interface > NAV): a full-height column of cards beside the terminal, one per tab, with its state, folder, activity and running agents, folding to a column of tiles; the rail replaces the title-bar tabs, and hovering a card shows its close button
- Claude Code token counts per tab (input, output, cache, context), read from Claude Code's own session files, so they work with any provider: a plan, an API key, Bedrock or Vertex
- Claude Code agents per tab: the session's status and a tree of its subagents (what each was asked, its model, the git worktree it works in, its latest tool call and tokens), read from the same session files; running agents are counted on the tab, and clicking an agent's row opens a tab in its worktree; its background shells and monitors sit in the same tree with their latest output line; the footer shows whether the session has Remote Control on, and opens it
- Launcher with recent folders, path completion and one-click reopen of closed tabs
- Profiles: save a shell, folder and args from the launcher with an emoji, a name and their own color scheme and accent; each one is a chip in the launcher, and its tabs carry the emoji and name
- Each tab follows the folder its prompt is in and shows its git branch, marked when the folder is a linked worktree (OSC 7 / OSC 9;9 on Windows; on macOS the folder is read from the shell itself)
- Settings drawer: window opacity with a backdrop (clear, blur or Mica on Windows; clear, blur or vibrant on macOS), font, cursor, a color scheme and accent per shell, renderer and scrollback
- Closing a tab ends everything it started (a job object on Windows, the tab's session on macOS)
- Shells run in the host process, so if the web view crashes the page is rebuilt with every tab and its recent output

## Requirements

| | Windows | macOS |
|---|---|---|
| OS | Windows 10 1809 or later, or Windows 11 | macOS 14 or later, Apple silicon or Intel |
| Runtime | [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (already on Windows 11) | none (WebKit ships with macOS) |
| To build | .NET SDK 10 (the app targets .NET Framework 4.8, which ships with Windows) | Xcode or the Xcode command line tools (Swift 5.9 or later) |

## Install

### Windows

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

### macOS

```bash
git clone https://github.com/chungus-actual/goblin
cd goblin
mac/install.sh
```

This builds `mac/build/Goblin.app`, copies it to `~/Applications` and links the `goblin` command into `~/.local/bin`. Finder's right-click menu gets Services > New Goblin Tab Here, the macOS counterpart of "Goblin here".

| Option | |
|---|---|
| `--system` | installs to `/Applications` instead |

`mac/build.sh` builds without installing; `GOBLIN_UNIVERSAL=1` makes an arm64 + x86_64 app and `GOBLIN_CODESIGN_IDENTITY` signs it with your own identity (ad hoc by default).

## Use

```
Goblin.exe [folder]                       goblin [folder]
Goblin.exe -s <shell> <folder>            goblin -s <shell> <folder>
```

Shells: `cc` (Claude Code) on both; `pwsh`, `powershell`, `cmd`, `bash`, `wsl:<distro>` on Windows; `zsh`, `bash`, `fish`, `nu`, `pwsh` on macOS.

A second launch opens a tab in the running window. On macOS a folder also opens as a tab when you drop it on the Dock icon, use `open -a Goblin <folder>`, or pick New Goblin Tab Here in Finder.

| Action | Windows | macOS |
|---|---|---|
| launcher | Ctrl+Shift+T | ⌘T |
| duplicate tab | Ctrl+Shift+D | ⌘D |
| close tab (press twice for a busy tab) | Ctrl+Shift+W | ⌘W |
| fold or unfold the rail | Ctrl+Shift+B | ⌘B |
| next / previous tab | Ctrl+Tab / Ctrl+Shift+Tab | Ctrl+Tab / Ctrl+Shift+Tab, ⌘⇧] / ⌘⇧[ |
| NAV, or from NAV the oldest READY tab | Ctrl+` | Ctrl+` |
| tab n / last tab | Ctrl+1..8 / Ctrl+9 | ⌘1..8 / ⌘9 |
| settings | Ctrl+, | ⌘, |
| font size | Ctrl+= / Ctrl+- / Ctrl+0 | ⌘= / ⌘- / ⌘0 |
| copy, paste | Ctrl+C with a selection, Ctrl+V, right-click | ⌘C, ⌘V, right-click |
| clear the screen | | ⌘K |
| open link | Ctrl+click | ⌘-click |

On macOS, Shift is optional with ⌘ (⌘⇧T works too), Option acts as Meta, and the window keeps the system's own close, minimize and zoom buttons. In rail mode those buttons sit in the rail's header: open, the rail's keys stand at its right; folded, they start below the buttons.

## Settings

Everything in the settings drawer is saved to `state.json`, with the same keys on both systems:

- Windows: `%LOCALAPPDATA%\Goblin\state.json`
- macOS: `~/Library/Application Support/Goblin/state.json`

Two things are only set there:

| Key | |
|---|---|
| `Roots` | folders whose subfolders the launcher lists: `[{ "Path": "C:\\src", "Depth": 2 }]` (macOS: `"~/src"`) |
| `Schemes` | extra color schemes by name, using xterm.js theme keys (`background`, `foreground`, `cursor`, `black` .. `brightWhite`) |

## How it's built

One page, two hosts. `web/` is the whole interface (xterm.js, NAV, launcher, settings) and is shared. Each host runs the shells, keeps their output and talks to the page over the same messages:

- `src/`: the Windows host, C# with WinForms, WebView2 and ConPTY
- `mac/`: the macOS host, Swift with AppKit, WKWebView and a PTY per tab

Claude Code's token counts, agent tree and Remote Control state are read from its own files the same way on both (`src/ClaudeWatch.cs`, `mac/Sources/Goblin/ClaudeWatch.swift`): nothing is configured or injected into the session.

## License

MIT. Bundled: [xterm.js](https://github.com/xtermjs/xterm.js) (MIT), [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) and [Barlow](https://github.com/jpt/barlow) (SIL OFL 1.1), [Symbols Nerd Font](https://github.com/ryanoasis/nerd-fonts) (MIT). License texts are in `web/vendor` and `web/fonts`.
