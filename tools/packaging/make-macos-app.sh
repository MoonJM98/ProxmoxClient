#!/usr/bin/env bash
# macOS 앱(.app) 만들기 — 배포할 파일은 macOS 에서 만든다(묶음 서명은 codesign 이 있어야 한다). Linux 에서도 돌지만 서명이 빠진다.
#   사용: tools/packaging/make-macos-app.sh [arm64|x64] [출력 폴더]
# 결과: <출력>/ProxmoxClient-<버전>-macos-<arch>.zip (안에 "Proxmox Client.app")
# 서명: 임시(ad-hoc) 서명만 한다. 개발자 ID 서명·공증은 codesign/notarytool 로 따로.
#       공증하지 않은 앱은 macOS 가 처음에 막는다: 시스템 설정 → 개인정보 보호 및 보안 → [그래도 열기]
set -euo pipefail
ARCH="${1:-arm64}"
mkdir -p "${2:-dist}"
OUT="$(cd "${2:-dist}" && pwd)"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
RID="osx-${ARCH}"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Directory.Build.props")"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
APP="$WORK/Proxmox Client.app"

dotnet publish "$ROOT/ProxmoxClient.Desktop" -c Release -r "$RID" --self-contained true \
    -p:UseAppHost=true -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -o "$WORK/publish" >/dev/null

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$WORK/publish/." "$APP/Contents/MacOS/"
chmod +x "$APP/Contents/MacOS/ProxmoxClient"

# 아이콘(.icns) — 앱 아이콘 PNG(256×256)를 그대로 담는다
python3 - "$ROOT/ProxmoxClient.UI/Assets/AppIcon.png" "$APP/Contents/Resources/AppIcon.icns" <<'PY'
import struct, sys
png = open(sys.argv[1], "rb").read()
entry = b"ic08" + struct.pack(">I", len(png) + 8) + png
open(sys.argv[2], "wb").write(b"icns" + struct.pack(">I", len(entry) + 8) + entry)
PY

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>Proxmox Client</string>
    <key>CFBundleDisplayName</key><string>Proxmox Client</string>
    <key>CFBundleIdentifier</key><string>io.github.moonjm98.proxmoxclient</string>
    <key>CFBundleExecutable</key><string>ProxmoxClient</string>
    <key>CFBundleIconFile</key><string>AppIcon</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>${VERSION}</string>
    <key>CFBundleVersion</key><string>${VERSION}</string>
    <key>LSMinimumSystemVersion</key><string>12.0</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>LSApplicationCategoryType</key><string>public.app-category.developer-tools</string>
    <key>NSHumanReadableCopyright</key><string>Proxmox Client</string>
</dict>
</plist>
PLIST

ZIP="$OUT/ProxmoxClient-${VERSION}-macos-${ARCH}.zip"
rm -f "$ZIP"
if command -v codesign >/dev/null; then
    # 묶음째 서명하지 않으면 받은 앱이 '손상됨'으로 나온다. DLL 의 서명은 확장 속성에 있어 ditto 로 묶어야 남는다
    codesign --force --deep --sign - "$APP"
    codesign --verify --deep --strict "$APP"
    ditto -c -k --sequesterRsrc --keepParent "$APP" "$ZIP"
else
    (cd "$WORK" && zip -qry "$ZIP" "Proxmox Client.app")
fi
echo "$ZIP"
