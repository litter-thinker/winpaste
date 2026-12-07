#!/usr/bin/env bash
# 一键出包：发布主程序 -> 打包安装器 -> 输出到 release/
set -e

ROOT="$(cd "$(dirname "$0")" && pwd)"
export PATH="/c/Users/goodl/.dotnet:$PATH"
export DOTNET_ROOT="C:\\Users\\goodl\\.dotnet"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

VERSION=$(grep -oP '(?<=<Version>)[^<]+' "$ROOT/Directory.Build.props" | head -1)
echo "==> 版本 $VERSION"

echo "==> 关闭正在运行的实例"
taskkill //IM WinPaste.exe //F >/dev/null 2>&1 || true
sleep 1

echo "==> 发布主程序"
dotnet publish "$ROOT/src/WinPaste.App/WinPaste.App.csproj" \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true -p:DebugType=none \
  -o "$ROOT/dist" | grep -E "error|-> .*dist" || true

echo "==> 复制载荷"
mkdir -p "$ROOT/src/WinPaste.Setup/payload"
cp "$ROOT/dist/WinPaste.exe" "$ROOT/src/WinPaste.Setup/payload/WinPaste.exe"

echo "==> 打包安装器"
rm -rf "$ROOT/release"
mkdir -p "$ROOT/release"
dotnet publish "$ROOT/src/WinPaste.Setup/WinPaste.Setup.csproj" \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none \
  -o "$ROOT/release" | grep -E "error|-> .*release" || true

SETUP="$ROOT/release/WinPaste-Setup.exe"
FINAL="$ROOT/release/WinPaste-$VERSION-Setup.exe"
if [ -f "$SETUP" ]; then mv -f "$SETUP" "$FINAL"; fi

echo "==> 产物"
ls -lh "$ROOT/release" | tail -3
