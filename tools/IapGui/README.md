# IAP GUI（WPF 上位机）

STM32H743 IAP 的图形客户端。**依赖框架发布**，需 .NET 10 Desktop Runtime。

## 直接用（推荐）

`dist/` 目录里是**已发布的现成程序**，无需编译：

```
dist/
├── IapGui.exe                 图形界面，双击运行
├── IapGui.dll / *.json
├── IapCli.exe                 命令行客户端（见 ../IapCli/README.md）
├── IapCli.dll / *.json
├── System.IO.Ports.dll
└── 使用说明.txt
```

**前提**：目标机器装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)（一次性，约 60 MB）。
分发时把整个 `dist/` 拷过去即可，共约 654 KB。

## 从源码构建

```bash
cd tools/IapGui
dotnet build                     # 调试
dotnet run                       # 直接运行
./publish.sh                     # 重新生成 dist/（推荐）
python make_icon.py              # 重新生成图标（可选）
```

`publish.sh` 做了两件关键的事：

1. `-r win-x64` —— 只带 Windows 原生库。不加这个参数会把 android/linux 的 `.so` 全拖进来，体积从 340 KB 涨到 900 KB；
2. 删掉 `.pdb` 调试符号。

手工等价命令：

```bash
dotnet publish -c Release -r win-x64 --self-contained false -o dist --nologo
rm -f dist/*.pdb
```

## 使用

1. 选择串口与波特率（默认 460800），点「连接」。
2. 选固件：拖入 `.hex`/`.bin`，或点「浏览…」。
3. 点「开始下载」。若设备在 App 模式，会自动发 `CMD 0x40` 切入 Bootloader 再下载。
4. 下载完成后自动重启并回读 INFO 确认。

日志区右键可清空或复制全部。

## 功能切换与串口终端

顶部「下载功能 / 串口终端」切换。**切换时端口不关闭**，只更换读取模型，因此不会断连、不需要重新点「连接」。

| 功能页 | 读取模型 | 连接后行为 |
|---|---|---|
| 下载功能 | `IapClient`（同步请求-应答） | 发 PING 探测设备模式 |
| 串口终端 | `SerialTerminal`（轮询读） | 不发任何协议帧 |

终端功能：文本/HEX 接收视图、UTF-8/GBK/ASCII 编码、多行发送（`Enter` 发送、`Shift+Enter` 换行）、行尾 CRLF/LF/CR、HEX 发送、自动滚动、清空、保存、RX/TX 计数。

发送侧的两个开关：

- 「显示发送」（默认开）：在接收区用 `→` 标出写出的内容，避免把「设备没回显」误判成「没发出去」；
- 「发送后清空」（默认开，状态被记住）：关闭后输入框内容保留，便于重复发送同一条命令；
- 行尾选择（无 / CRLF / LF / CR）同样写入配置，默认 CRLF；
- 「时间戳」（默认关，状态被记住）：在每批接收数据前标注 `[HH:mm:ss.fff]`，跨批次自动换行。

时间在字节到达时记录（入队时打时间戳），不是在界面刷新时取当前时间，否则多批数据会被刷成同一时刻。
时间戳不进入原始字节缓存，因此切换文本/HEX 视图或切换编码后不会重现。

## 快捷指令

发送区可切到「快捷」模式，提供 8 个固定槽位，按 **4 行 × 2 列** 排布（序号按行递增 1-2 / 3-4 / 5-6 / 7-8），纵向只占单列的一半高度：

- 每行一个输入框，空槽也显示，填上即用，不需要「添加/删除」操作；
- 每条可单独勾选 HEX，按十六进制解析发送；
- 行尾沿用上方的共用设置（发二进制帧时请把行尾设为「无」）；
- 点击即发，槽内内容保留，便于反复点击；
- 内容与模式都写入 `settings.json`，编辑后 2 秒防抖保存，退出时也会保存。


未连接时点「发送」会提示原因，不会静默返回。

实现要点：

- 读线程只入 `ConcurrentQueue<byte[]>`，50 ms 定时器批量 `AppendText`。逐包刷 UI 在 460800 满速下会打满界面线程。
- 解码用同一个 `Decoder` 实例，跨批次保留状态，否则多字节字符被拆包会显示 `�`。
- 接收区上限 20 万字符，超出裁掉前 1/4；另缓存 64 KB 原始字节，用于视图/编码切换时重渲染。
- `SerialTerminal` 用 `BytesToRead` 轮询而非 `BaseStream.ReadAsync`：后者一旦挂起无法取消，只能靠关端口解除，与「切换不断连」冲突。

## 配置记忆

`%LOCALAPPDATA%\IapGui\settings.json` 保存 `LastMode` / `Port` / `Baud`，退出与切换时写入。

**启动不自动连接**，只恢复这三项配置；配置损坏或非法值静默回落到默认。

## 接收区滚动

默认 `TextBox` 是按行滚动、滚轮一次跳多行，观感上"一帧一帧"。这里做了三处改动：

- 模板里的 `PART_ContentHost` 设 `CanContentScroll="False"`，把滚动单位从"行"换成像素；
- 接管 `PreviewMouseWheel`，每格约 2 行高度（随字号缩放），用 16 ms 定时器逐帧逼近目标，约 100 ms 到位；
- 维护 `_followTail`：距底部 2 px 内才自动跟随末尾，用户向上翻看历史时不会被新数据拽回，滚回底部自动恢复。

阈值说明：`ScrollToEnd()` 是按行/字符定位的，像素模式下必须操作内部 `ScrollViewer.ScrollToEnd()`，否则不跟手。

## 设置

顶部「设置…」打开设置窗口：

- **接收区字体大小**：滑块调节 8–24 pt，默认 12，右侧实时显示数值，下方用同字号渲染一段预览；
- 改动**立即应用**到接收区，关闭窗口时写入 `settings.json` 的 `ReceiveFontSize`；
- 「恢复默认」回到 12 pt。

窗口结构按「分组 + 逐项设置」预留，后续加同类显示项直接往下排即可。

## 测速

点「测速…」打开独立窗口，对不同镜像尺寸记录**擦除 / 传输 / 校验**三阶段耗时。

- 尺寸可多选（默认勾选 64 KB / 128 KB / 512 KB）
- 设备在 App 模式时会先询问是否切入 Bootloader
- 结果表格可按列排序，点「复制结果」得到制表符对齐的文本，可直接贴进文档

**注意：测速用合成镜像覆盖 App 区，完成后必须重新下载真实固件。** 窗口和主界面都会提示。

实现见 `Iap/BenchService.cs`，与 `tools/iap_bench.py` 行为一致。实测对比（COM7，460800）：

| 尺寸 | Python | C# |
|---|---|---|
| 64 KB | 3.33 s / 30.5 KB/s | 3.39 s / 29.8 KB/s |
| 128 KB | 5.73 s / 27.2 KB/s | 5.89 s / 26.4 KB/s |
| 512 KB | 23.07 s / 27.0 KB/s | 23.54 s / 26.3 KB/s |

差异 <3%，属串口抖动，说明两侧实现等价。

## 代码结构

```
IapGui/
├── Iap/IapClient.cs          协议实现（帧、CRC16/32、命令），对齐 tools/iap_host.py
├── Iap/IapImage.cs           HEX/BIN 解析、整包 CRC、下载流程 DownloadService
├── Iap/BenchService.cs       分尺寸测速（合成镜像 + 三阶段计时）
├── Terminal/SerialTerminal.cs  裸串口轮询读，不拥有端口
├── Terminal/TerminalView.xaml   终端界面（接收/发送/视图/编码）
├── Settings/AppSettings.cs  界面偏好持久化（功能页、端口、波特率）
├── Theme.xaml                深色主题、按钮/下拉框/复选框/进度条模板
├── MainWindow.xaml           主界面布局（声明式，无手工坐标）
├── MainWindow.xaml.cs        交互逻辑（耗时操作全在 Task.Run）
├── BenchWindow.xaml          测速窗口（DataGrid 结果表）
└── BenchWindow.xaml.cs       测速交互与结果导出
```

## 协议一致性

`Iap/IapClient.cs` 与 `tools/iap_host.py` **必须同步修改**。两端共用：
帧头 `AA 55`、CRC16-CCITT-FALSE、CRC32-IEEE、2 KB 帧、128 KB 块、同一套命令字。

改协议时的验证方法：用 Python 侧算出的 `len`/`crc32` 与 C# 侧对比，两者必须完全相同。
本仓库实测：镜像 45 368 B → CRC32 `0xE065B7E4`，两侧一致；实机下载 2.75 s / 27.9 KB/s。

## 命令行参数

把 `.hex` / `.bin` 作为第一个文件参数传入即可预加载：

```
IapGui.exe "App\MDK-ARM\Test\Test.hex"
```

也可以直接把固件文件拖到 exe 图标上。

## 诊断开关（开发用）

三个环境变量，正常使用不会触发：

| 变量 | 作用 |
|---|---|
| `IAPGUI_CAPTURE=<png 路径>` | 启动后把窗口渲染成 PNG。用 `RenderTargetBitmap` 直接渲染视觉树，**不受其它窗口遮挡**，适合无人值守环境核对布局 |
| `IAPGUI_CAPTURE_WIDTH=<像素>` | 配合上一项，指定渲染宽度（最小 300） |
| `IAPGUI_AUTOTEST=<串口>` | 连接该串口并自动下载已加载的镜像，结果写入 `IAPGUI_AUTOTEST_OUT` 后退出。用于验证 GUI 的真实代码路径（连接 → 自动切入 BL → 下载 → 重启） |

自动下载验证的实测输出：

```
connected=True
image=45368B
phase=重启并等待 App 启动…
percent=100%
result=OK
```

## 图标

`app.ico` 由 `make_icon.py` 脚本生成，非位图素材，可随时重新生成：

```bash
python make_icon.py      # 输出 app.ico（9 个尺寸）与 app-256.png
```

设计为蓝底圆角方块 + 白色上传箭头 + 底部托盘线，含义是固件上传/更新。
每个尺寸独立按 8 倍超采样绘制再缩放，16px 下另有加粗、加大间距的参数，
避免缩到小尺寸后箭头与托盘粘连。

接入方式有两处，缺一不可：

| 位置 | 作用 |
|---|---|
| `<ApplicationIcon>app.ico</ApplicationIcon>` | exe 文件本身的图标（资源管理器、任务栏固定项） |
| `<Resource Include="app.ico" />` + 窗口 `Icon="app.ico"` | 运行时标题栏与任务栏按钮的图标 |

只设 `ApplicationIcon` 时，exe 图标正确，但窗口标题栏仍显示默认图标。

## 布局注意事项

三条都是实际踩过的：

- **镜像路径用 `Border + TextBlock`，不要用 `TextBox`**：自定义 TextBox 模板下 `PART_ContentHost` 与 `Padding` 冲突，文字会垂直裁切；且 TextBox 不支持省略号，长路径会溢出。改用 `TextTrimming="CharacterEllipsis"`。
- **该 Border 不要设固定 `Height`**：改为 `MinHeight` + `Padding`，否则字体或 DPI 变化时字顶会被切掉。
- **渲染截图必须按系统 DPI**：`RenderTargetBitmap` 固定传 96 DPI 时，在 192 DPI（200% 缩放）的机器上渲染结果与实际显示不一致，会看不出高 DPI 下的裁切。应按 `CompositionTarget.TransformToDevice` 取真实 DPI。
- **串口行用 `MinWidth` + 可压缩列**：窗口缩到 760 px 时先挤状态文字，不挤按钮，否则内容会跑出卡片右边界。
- **卡片用 `Border` + `CornerRadius`，不用 `GroupBox`**：后者在深色主题下边框是系统灰，与整体不协调。

