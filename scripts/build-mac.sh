#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
export MACOSX_DEPLOYMENT_TARGET=12.0
arch=$(uname -m)
case "$arch" in
    arm64) platform=arm64 ;;
    x86_64) platform=x64 ;;
    *) exit 2 ;;
esac
cargo test --manifest-path bridge/Cargo.toml --locked
cargo build --manifest-path bridge/Cargo.toml --locked --release
mkdir -p out release
stage=$(mktemp -d "$PWD/out/macos.XXXXXX")
app="$stage/Divoom USB Log.app"
bin="$app/Contents/MacOS"
resources="$app/Contents/Resources"
mkdir -p "$bin" "$resources"
cp macos/Info.plist "$app/Contents/"
cp bridge/target/release/divoom-adb "$bin/"
cp README.md scripts/USB-Driver.txt "$resources/"
python3 scripts/notices.py "$resources/THIRD-PARTY.txt"
swiftc -swift-version 5 -O -framework AppKit macos/main.swift macos/Updates.swift macos/SessionLog.swift -o "$bin/DivoomUsbLog"
plutil -lint "$app/Contents/Info.plist"
codesign -f -s - --timestamp=none "$bin/divoom-adb"
codesign -f -s - --timestamp=none "$app"
ln -s /Applications "$stage/Applications"
dmg="release/Divoom-USB-Log-0.1.1-mac-$platform.dmg"
hdiutil create -ov -volname "Divoom USB Log" -srcfolder "$stage" -format UDZO "$dmg"
hdiutil verify "$dmg"
mount=$(mktemp -d "$PWD/out/verify.XXXXXX")
hdiutil attach -readonly -nobrowse -mountpoint "$mount" "$dmg"
trap 'hdiutil detach "$mount"' EXIT
app="$mount/Divoom USB Log.app"
codesign --verify --strict --deep --verbose=2 "$app"
for file in DivoomUsbLog divoom-adb; do
    test "$(lipo -archs "$app/Contents/MacOS/$file")" = "$arch"
done
"$app/Contents/MacOS/DivoomUsbLog" --smoke-test
