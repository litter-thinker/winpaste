#!/usr/bin/env bash
# 一键出包：发布精简主程序 -> 打包安装器 + 免安装压缩包
set -e

ROOT="$(cd "$(dirname "$0")" && pwd)"
WINROOT="$(cygpath -w "$ROOT")"
export PATH="/c/Users/goodl/.dotnet:$PATH"
export DOTNET_ROOT="C:\\Users\\goodl\\.dotnet"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

VERSION=$(grep -oP '(?<=<Version>)[^<]+' "$ROOT/Directory.Build.props" | head -1)
echo "==> 版本 $VERSION"

echo "==> 关闭正在运行的实例"
taskkill //IM WinPaste.exe //F >/dev/null 2>&1 || true
sleep 1

# 自包含：用户无需安装 .NET 运行时，代价是体积大
echo "==> 发布主程序（自包含，免装运行时）"
rm -rf "$ROOT/publish-slim"
dotnet publish "$ROOT/src/WinPaste.App/WinPaste.App.csproj" \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -p:DebugType=none \
  -o "$ROOT/publish-slim" | grep -E "error|-> .*publish-slim" || true

echo "==> 打包载荷"
rm -rf "$ROOT/src/WinPaste.Setup/payload"
mkdir -p "$ROOT/src/WinPaste.Setup/payload"
( cd "$ROOT/publish-slim" && python -c "
import zipfile,os
z=zipfile.ZipFile(r'$WINROOT\src\WinPaste.Setup\payload\payload.zip','w',zipfile.ZIP_DEFLATED)
for f in sorted(os.listdir('.')):
    if os.path.isfile(f): z.write(f,f)
z.close()
" )

echo "==> 打包安装器"
rm -rf "$ROOT/release"
mkdir -p "$ROOT/release"
dotnet publish "$ROOT/src/WinPaste.Setup/WinPaste.Setup.csproj" \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -p:DebugType=none \
  -o "$ROOT/release" | grep -E "error|-> .*release" || true

SETUP="$ROOT/release/WinPaste-Setup.exe"
if [ -f "$SETUP" ]; then mv -f "$SETUP" "$ROOT/release/WinPaste-$VERSION-Setup.exe"; fi

echo "==> 免安装版压缩包"
( cd "$ROOT/publish-slim" && python -c "
import zipfile,os
z=zipfile.ZipFile(r'$WINROOT\release\WinPaste-$VERSION-Portable.zip','w',zipfile.ZIP_DEFLATED)
for f in sorted(os.listdir('.')):
    if os.path.isfile(f): z.write(f,f)
z.close()
" )

echo "==> 产物"
ls -lh "$ROOT/release"
