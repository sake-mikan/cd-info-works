#!/bin/bash
# Test build for macOS: an ad-hoc signed app in a disk image. Run it on a Mac; it is not notarized.
# Usage: scripts/publish-mac.sh <osx-arm64|osx-x64> <TagLibSharp source ZIP> <new output folder>
set -euo pipefail
runtime=$1 taglib_source=$2 output=$3
case $runtime in osx-arm64 | osx-x64) ;; *) echo "Unknown runtime: $runtime" >&2; exit 2 ;; esac
[ -f "$taglib_source" ] || { echo 'Specify the corresponding TagLibSharp source ZIP.' >&2; exit 2; }
[ ! -e "$output" ] || { echo "Use a new output folder: $output" >&2; exit 2; }
repo=$(cd "$(dirname "$0")/.." && pwd)
project=$repo/src/CDInfoWorks.Desktop/CDInfoWorks.Desktop.csproj
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$project")
name=CDInfoWorks-$version-macos-${runtime#osx-}
mkdir -p "$output/image"
output=$(cd "$output" && pwd)
app="$output/image/CD Info Works.app"
code=$app/Contents/MacOS
resources=$app/Contents/Resources

dotnet publish "$project" -c Release -r "$runtime" --self-contained true -o "$code" -p:DebugType=None -p:DebugSymbols=false
mkdir -p "$resources/docs/licenses"
sed "s/@VERSION@/$version/" "$repo/packaging/macos/Info.plist" > "$app/Contents/Info.plist"
# Only code may be in Contents/MacOS subfolders, so the language files live in Resources.
mv "$code/Language" "$resources/Language"
ln -s ../Resources/Language "$code/Language"

iconset=$output/CDInfoWorks.iconset
mkdir "$iconset"
for size in 16 32 128 256; do
    sips -s format png -z $size $size "$repo/src/CDInfoWorks.Desktop/Assets/CDInfoWorks.ico" --out "$iconset/icon_${size}x$size.png" > /dev/null
done
iconutil -c icns "$iconset" -o "$resources/CDInfoWorks.icns"

# License texts of everything in the app, including the bundled .NET runtime.
cp "$repo/LICENSE" "$repo/CHANGELOG.md" "$resources/"
cp "$repo/docs/THIRD-PARTY-NOTICES.md" "$repo/docs/PRIVACY.md" "$resources/docs/"
cp -R "$repo/docs/licenses/" "$resources/docs/licenses/"
cp "$taglib_source" "$resources/docs/licenses/TagLibSharp-2.3.0/TagLibSharp-2.3.0-source.zip"
runtime_version=$(python3 -c 'import json, sys
print(next(f["version"] for f in json.load(open(sys.argv[1]))["runtimeOptions"]["includedFrameworks"] if f["name"] == "Microsoft.NETCore.App"))' \
    "$code/CDInfoWorks.Desktop.runtimeconfig.json")
runtime_pack=${NUGET_PACKAGES:-$HOME/.nuget/packages}/microsoft.netcore.app.runtime.$runtime/$runtime_version
mkdir "$resources/docs/licenses/dotnet-runtime-$runtime_version"
cp "$runtime_pack/LICENSE.TXT" "$runtime_pack/THIRD-PARTY-NOTICES.TXT" "$resources/docs/licenses/dotnet-runtime-$runtime_version/"

# Ad-hoc signature: Apple silicon does not start unsigned code. Inner files first, then the bundle.
# Microsoft's timestamped signatures are removed first: replacing one failed with "timestamps differ".
find "$code" -type f \( -name '*.dylib' -o -name createdump \) -exec codesign --remove-signature {} \;
find "$code" -type f ! -name CDInfoWorks.Desktop -print0 | xargs -0 codesign --force --sign - --timestamp=none
codesign --force --sign - --timestamp=none "$app"
codesign --verify --deep --strict "$app"

cp "$repo/packaging/macos/README-Mac.md" "$repo/LICENSE" "$output/image/"
ln -s /Applications "$output/image/Applications"
hdiutil create -quiet -volname 'CD Info Works' -srcfolder "$output/image" -format UDZO -fs HFS+ "$output/$name.dmg"
cd "$output"
shasum -a 256 "$name.dmg" > "$name.dmg.sha256"
cat "$name.dmg.sha256"
