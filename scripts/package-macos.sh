#!/bin/sh
# Packs a published macOS build into ThixGit.app, a zip (for the update of installed versions) and a disk image
# (for the first installation: drag ThixGit into "Programme").
#
#   scripts/package-macos.sh <publish folder> <rid: osx-arm64|osx-x64> <version> <build number> <output folder>
#
# Runs on macOS (iconutil, codesign, ditto, hdiutil). The app has a window and a menu bar icon; whether it shows in the Dock is not
# in Info.plist: "Anwendung ins Tray minimieren" decides at run time (TrayBehavior).
# Without an Apple Developer ID the app is signed ad hoc (needed on Apple Silicon); Gatekeeper then asks once
# (right click > Öffnen, or System Settings > Privacy & Security). The usage description says why it talks to the local network
# (Git servers there).
set -eu

publish="$1"
rid="$2"
version="$3"
build="$4"
out="$5"

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${rid#osx-}"
major=$(sed -n 's:.*<ThixGitMajor>\(.*\)</ThixGitMajor>.*:\1:p' "$root/Directory.Build.props")
minor=$(sed -n 's:.*<ThixGitMinor>\(.*\)</ThixGitMinor>.*:\1:p' "$root/Directory.Build.props")
work="$(mktemp -d)"
app="$work/ThixGit.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/ThixGit"

# App icon from the rendered branding (Matthix.Apps tools/icon-system/render.mjs): the macOS variant keeps Apple's margin around the tile.
iconset="$work/ThixGit.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  cp "$root/branding/png/thixgit-mac-${size}.png" "$iconset/icon_${size}x${size}.png"
  double=$((size * 2))
  cp "$root/branding/png/thixgit-mac-${double}.png" "$iconset/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/ThixGit.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>info.schmoldt.thixgit</string>
  <key>CFBundleName</key>
  <string>ThixGit</string>
  <key>CFBundleDisplayName</key>
  <string>ThixGit</string>
  <key>CFBundleExecutable</key>
  <string>ThixGit</string>
  <key>CFBundleIconFile</key>
  <string>ThixGit</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${major}.${minor}.${build}</string>
  <key>CFBundleVersion</key>
  <string>${build}</string>
  <key>CFBundleGetInfoString</key>
  <string>ThixGit ${version}</string>
  <key>NSHumanReadableCopyright</key>
  <string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.developer-tools</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDevelopmentRegion</key>
  <string>de</string>
  <key>NSLocalNetworkUsageDescription</key>
  <string>ThixGit verbindet sich mit Git-Servern in deinem lokalen Netzwerk (z. B. Gitea oder MatGit), um abzurufen und zu pushen.</string>
  <key>NSAppTransportSecurity</key>
  <dict>
    <key>NSAllowsLocalNetworking</key>
    <true/>
  </dict>
</dict>
</plist>
PLIST

# A UUID of its own, before signing: with the one of every .NET program macOS takes the app for another one and never asks for "Lokales Netzwerk" (Apple TN3179).
perl "$root/scripts/macho-uuid.pl" "$app/Contents/MacOS/ThixGit" "info.schmoldt.thixgit/$rid"

# Ad-hoc signature: Apple Silicon runs only signed code. A Developer ID signature + notarization can replace it later.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

# Update package (MacAppBundle unpacks it with ditto) and disk image for the first installation.
ditto -c -k --keepParent "$app" "$out/ThixGit-macOS-${arch}.zip"

dmg_root="$work/dmg"
mkdir -p "$dmg_root"
cp -R "$app" "$dmg_root/"
ln -s /Applications "$dmg_root/Programme"
# hdiutil fails now and then with "Resource busy" on the CI runners (Spotlight, a disk image of the run before): try again a few times
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "ThixGit" -srcfolder "$dmg_root" -ov -format UDZO "$out/ThixGit-macOS-${arch}.dmg" >/dev/null; then
    break
  fi
  if [ "$attempt" = 5 ]; then
    echo "hdiutil create failed five times" >&2
    exit 1
  fi
  echo "hdiutil create failed (attempt $attempt), trying again" >&2
  sleep $((attempt * 5))
done

rm -rf "$work"
ls -l "$out"
