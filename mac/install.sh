#!/bin/bash
# Builds Goblin, copies it to ~/Applications and links the `goblin` command into ~/.local/bin.
#   --system   install to /Applications instead
set -euo pipefail
MAC="$(cd "$(dirname "$0")" && pwd)"
DEST="$HOME/Applications"
[[ "${1:-}" == "--system" ]] && DEST="/Applications"

bash "$MAC/build.sh"
mkdir -p "$DEST"
# a running Goblin keeps its tabs: the new build is picked up on its next start
rsync -a --delete "$MAC/build/Goblin.app/" "$DEST/Goblin.app/"
/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -f "$DEST/Goblin.app"
/System/Library/CoreServices/pbs -update 2>/dev/null || true

mkdir -p "$HOME/.local/bin"
ln -sf "$DEST/Goblin.app/Contents/MacOS/Goblin" "$HOME/.local/bin/goblin"
echo "Installed $DEST/Goblin.app"
case ":$PATH:" in *":$HOME/.local/bin:"*) ;; *) echo "Add ~/.local/bin to PATH for the goblin command." ;; esac
