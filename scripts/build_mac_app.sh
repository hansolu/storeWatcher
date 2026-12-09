#!/bin/bash
# StoreWatcher.app 빌드 (macOS에서 실행, .NET 8 SDK 필요)
#   ./scripts/build_mac_app.sh            → dist/StoreWatcher.app
#   ./scripts/build_mac_app.sh --install  → ~/Applications 에 설치 후 실행
#   RID=osx-x64 ./scripts/build_mac_app.sh → 인텔 맥용
set -euo pipefail
cd "$(dirname "$0")/.."

APP_NAME="StoreWatcher"
PROJ="src/StoreWatcher/StoreWatcher.csproj"
ASSETS="src/StoreWatcher/Assets"
if [ -z "${RID:-}" ]; then
  [ "$(uname -m)" = "arm64" ] && RID="osx-arm64" || RID="osx-x64"
fi
DIST="dist"
APP="$DIST/$APP_NAME.app"
PUBLISH_DIR="$DIST/publish-$RID"

echo "▶ publish ($RID)"
dotnet publish "$PROJ" -c Release -r "$RID" --self-contained true -o "$PUBLISH_DIR"

echo "▶ .app 번들 구성"
mkdir -p "$DIST"
if [ -d "$APP" ]; then mv "$APP" "$DIST/.old.$(date +%s).app"; fi
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUBLISH_DIR/." "$APP/Contents/MacOS/"

ICONSET="$DIST/AppIcon.iconset"
mkdir -p "$ICONSET"
for s in 16 32 128 256 512; do
  sips -z $s $s "$ASSETS/app.png" --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
  sips -z $((s*2)) $((s*2)) "$ASSETS/app.png" --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"

VERSION="${VERSION:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJ")}"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$APP_NAME</string>
  <key>CFBundleDisplayName</key><string>StoreWatcher</string>
  <key>CFBundleIdentifier</key><string>com.storewatcher.app</string>
  <key>CFBundleExecutable</key><string>$APP_NAME</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST

echo "▶ ad-hoc 서명"
codesign --force --deep --sign - "$APP"
echo "✅ 완료: $APP"

if [ "${1:-}" = "--install" ]; then
  mkdir -p "$HOME/Applications"
  pkill -x "$APP_NAME" 2>/dev/null || true
  if [ -d "$HOME/Applications/$APP_NAME.app" ]; then
    mv "$HOME/Applications/$APP_NAME.app" "$HOME/.Trash/$APP_NAME.$(date +%s).app"
  fi
  cp -R "$APP" "$HOME/Applications/"
  open "$HOME/Applications/$APP_NAME.app"
  echo "✅ 설치 및 실행: ~/Applications/$APP_NAME.app (메뉴바 아이콘 확인)"
fi
