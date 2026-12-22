#!/bin/bash
set -Eeuo pipefail
trap 'echo "::error title=Packaging::Failure on line $LINENO for $rid"' ERR
rid="$1"
case "$rid" in
  osx-arm64) arch=arm64 ;;
  osx-x64) arch=x86_64 ;;
  *) exit 2 ;;
esac
out="$PWD/dist/$rid"
app="$out/EchiZAP.app"
bin="$app/Contents/MacOS"
mkdir -p "$bin" "$app/Contents/Resources"
dotnet publish Mac/EchiZAP.Mac.csproj -c Release -r "$rid" --self-contained true -o "$bin"
cp Mac/Info.plist "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist"
icons="$(mktemp -d)/EchiZAP.iconset"
mkdir -p "$icons"
sips -s format png EchiZAP.ico --out "$out-icon.png" >/dev/null || sips -c 853 853 Portrait.png --out "$out-icon.png" >/dev/null
for n in 16 32 128 256 512; do
  sips -z "$n" "$n" "$out-icon.png" --out "$icons/icon_$n""x$n.png" >/dev/null
  sips -z "$((n*2))" "$((n*2))" "$out-icon.png" --out "$icons/icon_$n""x$n@2x.png" >/dev/null
done
iconutil -c icns "$icons" -o "$app/Contents/Resources/EchiZAP.icns"
lipo "$bin/EchiZAP.Mac" -verify_arch "$arch"
find "$bin" -type f -name '*.dylib' -exec codesign --force --sign - {} \;
codesign --force --deep --sign - "$app"
codesign --verify --strict --deep --verbose "$app"
if [[ "$(uname -m)" == "$arch" ]]; then
  "$bin/EchiZAP.Mac" --offline
  "$bin/EchiZAP.Mac" --smoke | tee "$out-ui.log"
  grep -q 'OK UI' "$out-ui.log"
fi
ln -s /Applications "$out/Applications"
hdiutil create -quiet -volname "EchiZAP" -srcfolder "$out" -format UDZO "dist/EchiZAP-$rid.dmg"
hdiutil verify "dist/EchiZAP-$rid.dmg"
if [[ "$(uname -m)" == "$arch" ]]; then
  version="$(plutil -extract CFBundleShortVersionString raw -o - Mac/Info.plist)"
  dotnet build Checks/UpdateKit.csproj -c Release -p:PublishSingleFile=false -o "$out-check"
  dotnet "$out-check/EchiZAP.dll" "dist/EchiZAP-$rid.dmg" "$version"
fi
