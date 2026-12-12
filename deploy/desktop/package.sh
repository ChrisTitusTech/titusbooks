#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."

if [[ $# != 2 || ! $2 =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Usage: $0 {linux-x64|win-x64|osx-arm64|osx-x64} MAJOR.MINOR.PATCH" >&2
    exit 2
fi
target=$1
version=$2
case $target in
linux-x64) tool=rpmbuild ;;
win-x64) tool=makensis ;;
osx-x64 | osx-arm64) tool=zip ;;
*)
    echo "Unsupported desktop target: $target" >&2
    exit 2
    ;;
esac
for command in dotnet "$tool"; do
    command -v "$command" >/dev/null || {
        echo "Missing tool: $command" >&2
        exit 1
    }
done

output="$PWD/artifacts/packages"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
mkdir -p "$output"
publish="$work/publish"
options=()
if [[ $target == win-x64 ]]; then
    options+=(-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true)
fi
dotnet publish src/FinancialApp.Desktop -c Release -r "$target" --self-contained true \
    -p:Version="$version" -p:DebugType=None -p:DebugSymbols=false "${options[@]}" -o "$publish"
if [[ -e "$publish/appsettings.Local.json" ]]; then
    echo "Refusing to package local settings." >&2
    exit 1
fi
name="TitusBooks-$version-$target"
case $target in
linux-x64)
    rpmbuild -bb --define "_topdir $work" --define "app_version $version" \
        --define "_build_id_links none" --target x86_64 deploy/desktop/titusbooks.spec
    cp "$work"/RPMS/x86_64/titusbooks-*.rpm "$output/$name.rpm"
    ;;
win-x64)
    makensis -V2 "-DINPUT=$publish" "-DOUTPUT=$work/$name.exe" "-DVERSION=$version" deploy/desktop/installer.nsi
    cp "$work/$name.exe" "$output/"
    ;;
osx-*)
    contents="$work/TitusBooks.app/Contents"
    mkdir -p "$contents"
    mv "$publish" "$contents/MacOS"
    chmod +x "$contents/MacOS/FinancialApp.Desktop"
    sed "s/@VERSION@/$version/g" deploy/desktop/Info.plist >"$contents/Info.plist"
    (cd "$work" && zip -qr "$name.zip" TitusBooks.app)
    cp "$work/$name.zip" "$output/"
    ;;
esac
