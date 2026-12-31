#!/bin/zsh
# Builds AfterClean.app and a disk image for Macs with Apple silicon. Installs nothing.
# Signed ad hoc only: without a Developer ID, Gatekeeper warns on other Macs.
set -euo pipefail
cd "${0:A:h}/.."
scripts/verify-mac.sh
version=$(sed -nE 's/.*<Version>(.*)<\/Version>.*/\1/p' Directory.Build.props)
out="$PWD/artifacts/publish/osx-arm64/$(date +%Y%m%d-%H%M%S)-$$"
image="$out/image"
app="$image/AfterClean.app/Contents"
mkdir -p "$app/MacOS" "$app/Frameworks" "$app/Resources" "$out/work/icon.iconset"

swiftc -swift-version 5 -target arm64-apple-macos14.0 -O -parse-as-library -emit-library \
    -Xlinker -install_name -Xlinker @rpath/AfterCleanUi.dylib \
    -o "$app/Frameworks/AfterCleanUi.dylib" src/AfterClean.Mac/Ui/AfterCleanUi.swift & ui=$!
dotnet publish src/AfterClean.Mac -c Release -r osx-arm64 --self-contained --nologo \
    -p:PublishSingleFile=true -p:DebugType=none -p:SatelliteResourceLanguages=en -o "$out/work/bin"
wait $ui
cp "$out/work/bin/AfterClean" "$app/MacOS/AfterClean"

for size in 16 32 128 256; do
    sips -s format png -z $size $size src/AfterClean.App/app.ico --out "$out/work/icon.iconset/icon_${size}x${size}.png" >/dev/null
done
iconutil -c icns "$out/work/icon.iconset" -o "$app/Resources/AfterClean.icns"
cp THIRD_PARTY_NOTICES.txt docs/USER_GUIDE.mac.md "$app/Resources/"

cat > "$app/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>io.github.mind0ry.afterclean</string>
<key>CFBundleName</key><string>AfterClean</string>
<key>CFBundleExecutable</key><string>AfterClean</string>
<key>CFBundleIconFile</key><string>AfterClean</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>CFBundleVersion</key><string>$version</string>
<key>CFBundleDevelopmentRegion</key><string>ko</string>
<key>CFBundleLocalizations</key><array><string>ko</string><string>en</string></array>
<key>LSMinimumSystemVersion</key><string>14.0</string>
<key>LSUIElement</key><true/>
<key>NSHighResolutionCapable</key><true/>
<key>NSDownloadsFolderUsageDescription</key><string>압축을 다 푼 ZIP 파일을 찾습니다. Finds ZIP files that were fully extracted.</string>
<key>NSDesktopFolderUsageDescription</key><string>압축을 다 푼 ZIP 파일을 찾습니다. Finds ZIP files that were fully extracted.</string>
<key>NSDocumentsFolderUsageDescription</key><string>압축을 다 푼 ZIP 파일을 찾습니다. Finds ZIP files that were fully extracted.</string>
</dict></plist>
PLIST
plutil -lint -s "$app/Info.plist"
codesign --force --sign - "$app/Frameworks/AfterCleanUi.dylib"
codesign --force --sign - "$image/AfterClean.app"
codesign --verify --deep --strict "$image/AfterClean.app"

ln -s /Applications "$image/Applications"
hdiutil create -quiet -volname AfterClean -srcfolder "$image" -format UDZO "$out/AfterClean-$version-arm64.dmg"
mv "$image/AfterClean.app" "$out/"
rm -r "$out/work" "$image"
(cd "$out" && shasum -a 256 *.dmg | tee SHA256SUMS.txt)
echo "Release candidate (manual checks pending): $out"
