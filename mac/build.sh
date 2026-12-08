#!/bin/bash
# Builds mac/build/Goblin.app: the Swift host plus the shared web/ page.
# GOBLIN_UNIVERSAL=1 builds arm64 + x86_64; GOBLIN_CODESIGN_IDENTITY picks a signing identity (default: ad hoc).
set -euo pipefail
MAC="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$MAC/.." && pwd)"
export CLANG_MODULE_CACHE_PATH="$MAC/.build/clang-cache"
export SWIFTPM_MODULECACHE_OVERRIDE="$MAC/.build/module-cache"

ARGS=(--package-path "$MAC" --configuration release)
if [[ "${GOBLIN_UNIVERSAL:-0}" == 1 ]]; then
    SLICES=()
    for ARCH in arm64 x86_64; do
        swift build "${ARGS[@]}" --arch "$ARCH"
        SLICES+=("$(swift build "${ARGS[@]}" --arch "$ARCH" --show-bin-path)/Goblin")
    done
    BIN="$MAC/.build/universal"; mkdir -p "$BIN"
    lipo -create "${SLICES[@]}" -output "$BIN/Goblin"
else
    swift build "${ARGS[@]}"
    BIN="$(swift build "${ARGS[@]}" --show-bin-path)"
fi

APP="$MAC/build/Goblin.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN/Goblin" "$APP/Contents/MacOS/Goblin"
cp "$MAC/Info.plist" "$APP/Contents/Info.plist"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Goblin.csproj")"
[[ -n "$VERSION" ]] && plutil -replace CFBundleShortVersionString -string "$VERSION" "$APP/Contents/Info.plist"
rsync -a --exclude .DS_Store "$ROOT/web/" "$APP/Contents/Resources/web/"
cp "$ROOT/LICENSE" "$APP/Contents/Resources/"

ICONSET="$MAC/.build/Goblin.iconset"
rm -rf "$ICONSET"
swift -module-cache-path "$MAC/.build/module-cache" "$MAC/make_icon.swift" "$ICONSET"
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/Goblin.icns"

codesign --sign "${GOBLIN_CODESIGN_IDENTITY:--}" --force "$APP"
codesign --verify --deep --strict "$APP"
echo "Built $APP"
