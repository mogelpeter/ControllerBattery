#!/bin/sh
# Builds dist/ControllerBattery-<rid>.tar.gz. Usage: unix/package.sh linux-x64|linux-arm64|osx-arm64|osx-x64
# The macOS packages need a Mac (iconutil, codesign).
set -eu
rid=$1
cd "$(dirname "$0")/.."
version=$(sed -n 's/.*AssemblyVersion("\([0-9]*\.[0-9]*\.[0-9]*\)\..*/\1/p' Core.cs)
out=dist/$rid
rm -rf "$out"
mkdir -p "$out"
dotnet publish unix -c Release -r "$rid" -o "$out/bin"

case $rid in
osx-*)
    app=$out/ControllerBattery.app/Contents
    mkdir -p "$app/MacOS" "$app/Resources" "$out/icon.iconset"
    cp "$out/bin/ControllerBattery" "$app/MacOS/"
    for size in 16 32 128 256; do
        sips -z $size $size assets/icon.png --out "$out/icon.iconset/icon_${size}x${size}.png" >/dev/null
    done
    iconutil -c icns "$out/icon.iconset" -o "$app/Resources/icon.icns"
    cat > "$app/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleName</key><string>ControllerBattery</string>
<key>CFBundleIdentifier</key><string>com.mogelpeter.controllerbattery</string>
<key>CFBundleExecutable</key><string>ControllerBattery</string>
<key>CFBundleIconFile</key><string>icon</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>CFBundleVersion</key><string>$version</string>
<key>LSMinimumSystemVersion</key><string>14.0</string>
<key>LSUIElement</key><true/>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
    codesign --force --sign - "$out/ControllerBattery.app"
    tar czf "dist/ControllerBattery-$rid.tar.gz" -C "$out" ControllerBattery.app ;;
*)
    chmod 755 "$out/bin/ControllerBattery"
    tar czf "dist/ControllerBattery-$rid.tar.gz" -C "$out/bin" ControllerBattery ;;
esac
echo "dist/ControllerBattery-$rid.tar.gz"
