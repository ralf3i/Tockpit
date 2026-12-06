#!/bin/zsh
# Baut Tockpit.app für macOS (Apple Silicon) und packt es als ZIP für einen GitHub-Release.
# Ergebnis: publish/Tockpit-macOS-arm64.zip
#
#   scripts/build-mac-app.sh [Version]     (Standard-Version: 1.0.0)
set -euo pipefail

VERSION="${1:-1.0.0}"
ROOT="${0:A:h:h}"
PROJ="$ROOT/Tockpit"
OUT="$ROOT/publish"
APP="$OUT/Tockpit.app"
RID="osx-arm64"

rm -rf "$APP" "$OUT/$RID-app" "$OUT/Tockpit-macOS-arm64.zip"

# 1. Self-contained veröffentlichen (kein .NET am Ziel-Mac nötig)
dotnet publish "$PROJ" -c Release -r "$RID" --self-contained \
  -p:DebugType=none -p:Version="$VERSION" -o "$OUT/$RID-app"

# 2. App-Bundle zusammenbauen
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$OUT/$RID-app/." "$APP/Contents/MacOS/"
rm -rf "$OUT/$RID-app"

# 3. Icon: app.ico → .icns
ICONSET="$(mktemp -d)/Tockpit.iconset"
mkdir -p "$ICONSET"
BASE="$ICONSET/base.png"
sips -s format png "$PROJ/app.ico" --out "$BASE" >/dev/null
for s in 16 32 128 256 512; do
  sips -z $s $s "$BASE" --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
  sips -z $((s*2)) $((s*2)) "$BASE" --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
done
rm "$BASE"
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/Tockpit.icns"

# 4. Info.plist
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Tockpit</string>
  <key>CFBundleDisplayName</key><string>Tockpit</string>
  <key>CFBundleIdentifier</key><string>at.tockpit.app</string>
  <key>CFBundleExecutable</key><string>Tockpit</string>
  <key>CFBundleIconFile</key><string>Tockpit</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSLocalNetworkUsageDescription</key><string>Tockpit stellt im lokalen Netz die Handy-Seite für die Mitarbeit bereit.</string>
</dict>
</plist>
PLIST

# 5. Ad-hoc signieren (ohne Apple-Developer-Account; nötig, damit Apple-Silicon-Macs es überhaupt starten)
codesign --force --deep --sign - "$APP"

# 6. ZIP (ditto erhält Signatur und Rechte)
ditto -c -k --keepParent "$APP" "$OUT/Tockpit-macOS-arm64.zip"
echo "Fertig: $OUT/Tockpit-macOS-arm64.zip"
