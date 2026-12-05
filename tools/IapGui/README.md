# IAP GUI（WPF 上位机）

STM32H743 IAP 的图形客户端。**依赖框架发布**，需 .NET 9 Desktop Runtime。

## 构建与运行

```bash
cd tools/IapGui
dotnet build                     # 调试
dotnet run                       # 直接运行
dotnet publish -c Release        # 发布到 bin/Release/net9.0-windows/
```

发布产物约 **1.8 MB**（含 System.IO.Ports），不含运行时。

## 使用

1. 选择串口与波特率（默认 460800），点「连接」。
2. 选固件：拖入 `.hex`/`.bin`，或点「浏览…」。
3. 点「开始下载」。若设备在 App 模式，会自动发 `CMD 0x40` 切入 Bootloader 再下载。
4. 下载完成后自动重启并回读 INFO 确认。

日志区右键可清空或复制全部。

## 代码结构

```
IapGui/
├── Iap/IapClient.cs    协议实现（帧、CRC16/32、命令），对齐 tools/iap_host.py
├── Iap/IapImage.cs     HEX/BIN 解析、整包 CRC、下载流程 DownloadService
├── Theme.xaml          深色主题、按钮/下拉框/进度条模板
├── MainWindow.xaml     界面布局（声明式，无手工坐标）
└── MainWindow.xaml.cs  交互逻辑（耗时操作全在 Task.Run）
```

## 协议一致性

`Iap/IapClient.cs` 与 `tools/iap_host.py` **必须同步修改**。两端共用：
帧头 `AA 55`、CRC16-CCITT-FALSE、CRC32-IEEE、2 KB 帧、128 KB 块、同一套命令字。

改协议时的验证方法：用 Python 侧算出的 `len`/`crc32` 与 C# 侧对比，两者必须完全相同。
本仓库实测：镜像 45 368 B → CRC32 `0xE065B7E4`，两侧一致；实机下载 2.75 s / 27.9 KB/s。
