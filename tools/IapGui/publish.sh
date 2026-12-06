#!/usr/bin/env bash
# 把 WPF 客户端发布到 dist/（Windows x64，依赖框架）。
# 用法：./publish.sh
#
# 产物约 420 KB，包含 exe/dll/json 与使用说明。目标机器需装 .NET 10 Desktop Runtime。
set -euo pipefail

cd "$(dirname "$0")"

echo "==> 清理旧的构建产物（保留 使用说明.txt）"
mkdir -p dist
rm -f dist/IapGui.exe dist/IapGui.dll dist/IapGui.deps.json \
      dist/IapGui.runtimeconfig.json dist/System.IO.Ports.dll dist/*.pdb

echo "==> 发布（win-x64, framework-dependent）"
# -r win-x64 让 System.IO.Ports 只带 Windows 原生库，
# 否则会拖进 android/linux 的 .so，体积从 420 KB 涨到 900 KB以上
dotnet publish -c Release -r win-x64 --self-contained false -o dist --nologo

echo "==> 清理调试符号"
rm -f dist/*.pdb

echo
echo "==> 完成，dist/ 内容："
ls -lh dist | tail -n +2 | awk '{printf "  %-30s %s\n", $9, $5}'
echo
echo "总大小：$(du -sh dist | cut -f1)"
echo
echo "分发方法：把整个 dist/ 目录拷给用户，双击 IapGui.exe。"
echo "前提：目标机器已安装 .NET 10 Desktop Runtime。"
