#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
bundle=build/QuickVideo.app
mkdir -p "$bundle/Contents/MacOS" "$bundle/Contents/Resources"
cp macos/Info.plist "$bundle/Contents/Info.plist"
cp shared/policy.json "$bundle/Contents/Resources/policy.json"
plutil -lint "$bundle/Contents/Info.plist"
for arch in arm64 x86_64; do
  xcrun swiftc -swift-version 5 -O -whole-module-optimization -target "$arch-apple-macosx15.0" \
    -framework Cocoa -framework Carbon -framework ScreenCaptureKit -framework AVFoundation \
    macos/*.swift -o "build/QuickVideo-$arch"
done
xcrun lipo -create build/QuickVideo-arm64 build/QuickVideo-x86_64 -output "$bundle/Contents/MacOS/QuickVideo"
codesign --force --sign - "$bundle"
codesign --verify --strict --verbose "$bundle"
ditto -c -k --keepParent "$bundle" build/QuickVideo-macOS.zip
echo "Built $bundle"
