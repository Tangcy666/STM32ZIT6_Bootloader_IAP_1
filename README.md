# STM32H743 串口 IAP Bootloader

基于 USART1 的 Bootloader 与配套上位机工具。支持现场固件升级、镜像完整性校验、掉电恢复，以及应用运行期间切换至升级模式。

## 文档索引

| 文档 | 内容 |
|---|---|
| 本页 | 使用指南：环境准备、编译、烧录、固件升级、工程接入 |
| [`docs/PROTOCOL_REFERENCE.md`](docs/PROTOCOL_REFERENCE.md) | 协议规范：存储分区、帧格式、命令字、分块参数、客户端移植检查点 |
| [`docs/PITFALLS.md`](docs/PITFALLS.md) | 已知问题与规避方法：跳转、外设清理、CubeMX 协作、传输、工具链、WPF 布局 |
| [`docs/IAP_Bootloader_Plan.md`](docs/IAP_Bootloader_Plan.md) | 设计决策与实测数据 |

## 快速定位

| 任务 | 参见 |
|---|---|
| 环境准备、编译、首次烧录 | [3. 使用指南](#3-使用指南) |
| 现场设备固件升级 | [3.4 烧录 App](#34-烧录-app)、[3.5 图形界面](#35-图形界面客户端) |
| 接入新的应用工程 | [4. 工程接入](#4-将-cubemx--keil-工程接入为-app) |
| 故障排查 | [6. 故障排查](#6-故障排查) |

---

## 1. 存储分区

| 区域 | 地址范围 | 容量 | 内容 |
|---|---|---|---|
| Bootloader | `0x08000000` – `0x0801FFFF` | 128 KB | `BL/` 工程 |
| App | `0x08020000` – `0x081FFFFF` | 1920 KB（15 个扇区） | 应用固件 |
| 镜像头 | `0x08020400` – `0x0802041F` | 32 B | IAP 安装成功后写入 |

通信接口：**USART1，460800-8-N-1**。经 ESP8266 等透传模块连接时，波特率须与上述值一致。

---

## 2. 仓库结构

```
App/                   App 工程（独立 CubeMX 工程，Target: Test）
  Core/                CubeMX 生成区（保持原样，不放 IAP 相关代码）
  myCode/              业务代码，CubeMX 不会清理本目录
    Hardware/          uart / timer / DAC_DMA / AD9959 / HMI
    Software/          iap_app_port.c/.h（接入本 BL 的全部代码）、logging 等
  Drivers/ Middlewares/
  MDK-ARM/             Test.uvprojx
  Test.ioc
BL/                    Bootloader 工程（独立 CubeMX 工程，Target: BL）
  Core/                CubeMX 生成区
  myCode/Boot/         boot.c / boot_led.c / boot_wdg.c / iap_*.c
  Drivers/             库副本（CubeMX 生成，83 MB，未纳入版本控制）
  BL.ioc
  MDK-ARM/             BL.uvprojx
tools/                 iap_host.py（Python 命令行）、iap_bench.py（分尺寸测速）
  IapGui/              WPF 图形客户端（.NET 10，框架依赖部署）
  IapCli/              C# 命令行客户端（与 GUI 共享协议层源码）
docs/                  设计与实测文档
```

两个工程为平级关系，互不引用。`App/` 内的 `../Core`、`../Drivers`、`../myCode`、`../Middlewares` 均为相对 `App/MDK-ARM/` 的路径，因此移动目录不影响工程文件。

> 克隆仓库后若 `BL/Drivers/` 缺失，须执行 `cp -r App/Drivers BL/Drivers` 补齐（两工程共用同一版本 HAL），或用 CubeMX 打开 `BL/BL.ioc` 重新生成。

---

## 3. 使用指南

### 3.1 环境准备

```bash
git clone https://github.com/Tangcy666/STM32ZIT6_Bootloader_IAP_1.git
cd STM32ZIT6_Bootloader_IAP_1

# BL/Drivers 未纳入版本控制（83 MB 库副本），须补齐
cp -r App/Drivers BL/Drivers
```

硬件要求：

| 项 | 说明 |
|---|---|
| 目标板 | STM32H743 |
| 调试器 | DAPLink 或任意 SWD 调试器（仅首次烧录 Bootloader 时必需） |
| 调试串口 | USART1，PA9(TX) / PA10(RX) |
| 无线方案（可选） | ESP8266 透传，波特率 460800 |

### 3.2 编译

```bash
# App
"D:/Program Files/Keil_v5/UV4/UV4.exe" -b App/MDK-ARM/Test.uvprojx -t Test -j0 -o build_app.txt

# Bootloader
"D:/Program Files/Keil_v5/UV4/UV4.exe" -b BL/MDK-ARM/BL.uvprojx -t BL -j0 -o build_bl.txt
```

当前构建尺寸：App `Code 44 520 B`，Bootloader `Code 40 550 B`，均为 0 Error、0 Warning。

### 3.3 首次烧录 Bootloader

Bootloader 无法通过 IAP 写入自身，首次烧录必须使用调试器：

```bash
UV4.exe -f BL/MDK-ARM/BL.uvprojx -t BL -j0 -o flash_bl.txt
```

成功标志：`Erase Done. Programming Done. Application running.`

### 3.4 烧录 App

**方式一：调试器直接烧录**（适用于开发阶段）

```bash
UV4.exe -f App/MDK-ARM/Test.uvprojx -t Test -j0 -o flash_app.txt
```

App 镜像在 `0x08020400` 处包含 `"KEIL"` 标记，Bootloader 检测到该标记后直接跳转，无需附加操作。

**方式二：串口 IAP**（适用于现场升级，无需调试器）

```bash
python tools/iap_host.py --port COM7 ping         # 确认通信正常
python tools/iap_host.py --port COM7 download App/MDK-ARM/Test/Test.hex --reboot
```

若目标设备正在运行 App，工具会先发送 `CMD 0x40` 使其切换至 Bootloader，再执行下载。

### 3.5 图形界面客户端

图形界面提供已发布版本，无需编译：运行 `tools/IapGui/dist/IapGui.exe`。

```
tools/IapGui/dist/          已发布版本，共约 654 KB
├── IapGui.exe              图形界面（已内嵌应用图标）
├── IapCli.exe              命令行客户端
├── *.dll / *.json          依赖文件
└── 使用说明.txt
```

分发时复制整个 `dist/` 目录即可。

**运行前提**：目标机器须安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)（一次性安装，约 60 MB）。

修改代码后重新构建：

```bash
cd tools/IapGui
dotnet run        # 以调试配置运行
./publish.sh      # 重新生成 dist/
```

操作流程：

1. 选择串口与波特率（默认 460800），点击「连接」
2. 指定固件：拖入 `.hex`/`.bin` 文件、点击「浏览…」，或将文件拖至 `IapGui.exe` 图标
3. 点击「开始下载」。若设备处于 App 模式，程序会自动切换至 Bootloader
4. 下载完成后自动重启，并回读 INFO 确认镜像状态

界面实时显示传输百分比、速率与预计剩余时间。日志区支持右键清空或复制全部内容。

#### 功能切换与串口终端

窗口顶部提供两种功能页，**切换时串口保持连接**：端口不关闭，仅更换读取模型，因此不会出现断开重连，也无需重新点击「连接」。下载进行中禁止切换。

| 功能页 | 用途 | 连接后的行为 |
|---|---|---|
| 下载功能 | 固件下载、设备信息查询、测速 | 自动发送 PING 探测设备当前模式 |
| 串口终端 | 作为普通串口助手使用 | 不发送任何协议帧，只做收发 |

串口终端的能力：

| 项 | 说明 |
|---|---|
| 接收视图 | 文本 / HEX 随时切换，切换时按缓存字节重新渲染 |
| 编码 | UTF-8 / GBK / ASCII，同时作用于接收解码与文本发送 |
| 发送 | 多行输入，`Enter` 发送、`Shift+Enter` 换行 |
| 行尾 | 无 / CRLF / LF / CR |
| HEX 发送 | 输入 `AA 55 00 00 40 00 00 A1 0C` 直接发送原始字节 |
| 发送反馈 | 未连接时点「发送」会给出原因提示；勾选「显示发送」后，发出的内容在接收区用 `→` 标出 |
| 发送后清空 | 可选，开关状态会被记住。默认清空输入框，便于连续输入 |
| 行尾记忆 | 行尾选择（无 / CRLF / LF / CR）随配置保存，默认 CRLF |
| 时间戳 | 可选，按每批数据的**到达时刻**标注 `[HH:mm:ss.fff]`，跨批次自动换行；开关状态会被记住 |
| 快捷指令 | 发送区可切到「快捷」模式：8 个固定槽位（4 行 × 2 列），每条独立勾选 HEX，点击即发送；内容与模式均被记住 |
| 设置 | 顶部「设置…」打开设置窗口，可调接收区字体大小（8–24 pt，默认 12）；改动即时生效并被记住 |
| 滚动 | 滚轮按 16 ms 一帧缓动到目标位置，不再一次跳几行；手动向上翻看时暂停自动跟随，滚回底部自动恢复 |
| 其他 | 自动滚动、清空接收（同时清零 RX 计数）、保存接收内容、RX/TX 字节计数 |

接收区上限 20 万字符，超出后裁掉前 1/4 并给出提示；原始字节另缓存 64 KB，用于视图与编码切换时重渲染。

> 串口数据含 `0x00`，计算接收长度时不可对缓冲区使用 `strlen()`，会被截断。

#### 配置记忆

退出时保存上次的功能页、端口与波特率到 `%LOCALAPPDATA%\IapGui\settings.json`，下次启动恢复这三项。

**不自动连接**：启动后仍需点击「连接」，避免程序一启动就占用串口。配置缺失、损坏或字段非法时回落到默认值（下载功能、自动选择端口、460800），不影响启动。

#### 命令行客户端 `IapCli`

同一 `dist/` 目录内的 `IapCli.exe` 是命令行版本，与图形界面共享协议层源码，行为一致：

```bash
IapCli.exe --port COM3 ping
IapCli.exe --port COM3 info
IapCli.exe --port COM3 download App.hex --enter --reboot
IapCli.exe --port COM3 bench --sizes 64,128,512
```

| 命令 | 说明 |
|---|---|
| `ping` / `info` | 握手、查询设备信息；App 运行时 `ping` 返回 `App version 1.0 tag=AP`，其余命令可加 `--enter` |
| `enter-boot` / `reboot` | 切入 Bootloader / 重启（App 与 BL 均直接响应；等待约 1 s 回到 App） |
| `download <file> [--reboot] [--enter]` | 下载固件；仅接受 `.hex` / `.bin`（其他扩展名拒绝），解析校验通过后才切入 Bootloader |
| `read <addr> <len> [--enter]` | 读内存/Flash，地址为十六进制；`len` 1..4096，按设备上限 32 B/帧自动分片 |
| `bench [--sizes a,b,c] [--enter]` | 分尺寸测速（会用合成镜像覆盖 App 区） |
| `term [选项]` | 普通串口终端：`--send` / `--send-hex` / `--expect` / `--duration`，也支持管道与交互（Ctrl+C 退出） |
| `ports` | 列出可用串口 |

全局选项 `--port`（默认 COM3）、`--baud`（默认 460800）、`--enter`、`--json`（stdout 只输出一个 JSON 对象，便于机器解析）。退出码 0 成功 / 1 运行时失败 / 2 参数错误 / 3 `--expect` 超时，适合脚本与 AI 调用。App 运行时直接响应 `PING`（tag=AP）与 `REBOOT`；`info/read/download/bench` 仍由 Bootloader 提供，CLI 检测到 App 或回显后给出明确提示，`--enter` 可自动切入。`READ` 只校验长度不校验地址（未编程区读回 `0xFF`）。各命令、`term` 三种形态（批处理 / 管道 / 交互）与各选项的适用场景见 `dist/使用说明.txt`，参数细节见 [`tools/IapCli/README.md`](tools/IapCli/README.md)。

面向 AI 的一次调用示例（发命令、等关键字、拿结构化结果）：

```bash
IapCli --port COM3 term --send "AT+RST" --expect "ready" --duration 5 --json
# {"ok":true,"command":"term","result":{"sent":8,"received":"AT+RST\r\nready","matched":true,"elapsed_ms":42,...}}
```

### 3.6 典型操作场景

| 场景 | 操作方式 |
|---|---|
| 修改 App 代码后验证 | 在 Keil 中直接烧录（调试器），路径最短 |
| 现场设备固件升级 | 图形界面或 `iap_host.py download`，有线与无线链路均适用 |
| 设备无响应 | 复位后在 **800 ms** 内发送 PING 使其驻留 Bootloader；或断电重启后立即执行下载 |
| 确认当前已安装固件 | `iap_host.py info` 或图形界面「查询信息」，查看长度与有效标志 |

### 3.7 性能测试

```bash
python tools/iap_bench.py --port COM7 --sizes 64,128,512
```

实测参考值：512 KB 镜像经有线链路约 18.5 s，经 ESP8266 无线链路约 23 s。

---

## 4. 将 CubeMX + Keil 工程接入为 App

适用于任意基于 CubeMX 生成的 STM32 工程。全部接入代码只有**一个模块（`iap_app_port.c` + `iap_app_port.h`）**。

完成后的能力：能被 Bootloader 启动、调试器直烧也能直接运行、运行期间可被上位机一条命令切到升级模式。

### 4.1 第一步：加入 `iap_app_port.c` 与 `iap_app_port.h`

把这两个文件复制到你的工程（建议放 `myCode/Software/`，该目录不被 CubeMX 清理），`.c` 加入 Keil 工程。

该模块承担四项职责：

| 职责 | 实现方式 |
|---|---|
| 在 `0x08020400` 放置 32 B `"KEIL"` 标记，供 Bootloader 识别调试器直烧的镜像 | `__attribute__((used, section(".ARM.__at_0x08020400")))` |
| 在 `main()` 之前设置 `SCB->VTOR`，使中断向量表指向 App 区 | `__attribute__((constructor))` |
| 监听 IAP 命令并直接响应：`PING` 回版本 + `"AP"`、`REBOOT` 回 ACK 后重启回 App、`ENTER_BOOT` 写标志并软复位入驻留 Bootloader | `AppBootCmd_Feed()`，自带帧同步与 CRC16 |
| 发送应答帧（默认走 `Uart_Debug`；换工程只改 `app_tx()`） | `Uart_Send_Data(&Uart_Debug, ...)`（`uart.h`） |

构造函数在 C 库初始化阶段（`__rt_entry`）执行，早于 `main()`，因此 `SystemClock_Config()` 与任何中断发生前 VTOR 已就位。这样无需在 Keil 里添加 `VECT_TAB_OFFSET` / `USER_VECT_TAB_ADDRESS` 宏，也无需往 `main.c` 粘贴数组。

> 若工程使用 AC5 而非 AC6，需把 `.ARM.__at_0x08020400` 改为 `__attribute__((at(0x08020400)))`。
> 若链接脚本未展开 `.init_array` 段（罕见），构造函数不会执行，此时需改用宏定义方式设置 VTOR。

### 4.2 第二步：在串口收包路径调用一次

```c
#include "iap_app_port.h"

/* PING 直接应答；REBOOT / ENTER_BOOT 软复位（后者驻留 Bootloader），不返回 */
AppBootCmd_Feed(rx_buf, rx_len);
```

这一步使设备能在**运行期间**响应上位机命令：`ping` 直接返回 `App version 1.0 tag=AP`、`reboot` 直接重启回 App、`enter-boot` 切入升级模式（GUI 的"自动切入 Bootloader"依赖于此）。不调用时，设备只能回显串口数据，`PING`/`REBOOT`/`ENTER_BOOT` 均无应答，只能在手动复位后的 800 ms 窗口内被握手捕获。

模块通过 `uart.h` 的 `Uart_Send_Data(&Uart_Debug, ...)` 发送应答；移植到其它工程时只需修改 `iap_app_port.c` 中的 `app_tx()`。

调用位置须是"本次新收到的原始字节"，不可传入缓冲区全量，否则同一帧会被重复投喂。本仓库的做法是在主循环读走一帧后立即投喂（`App/Core/Src/main.c` 中 `Uart_GetAvailableData` / `Uart_Read` 之后）。

**两种调用方式，按接收侧的数据形态选择**

| 函数 | 状态 | 扫描范围 | 适用场景 |
|---|---|---|---|
| `AppBootCmd_Feed(buf, len)` | 有状态，增量投喂 | 逐字节 | 环形缓冲，取走即消费，每次只喂新增字节 |
| `AppBootCmd_Check(buf, len)` | 无状态 | 仅开头 9 字节，O(1) | 接收侧按整帧交付、命令固定位于数据开头 |

`AppBootCmd_Check()` 只比较开头一帧，不消费缓冲区，可继续用同一块数据做其它解析；
重复调用结果一致，不会因重复投喂而错位。

```c
/* 整块传入、命令在开头的场景 */
AppBootCmd_Check(rx_buf, rx_len);
```

> 若你的协议在 IAP 帧之前还有自己的头部，请把 `buf` 指向该帧的起始位置再调用。

> **两者的长度都必须显式给出，不可用 `strlen()`。** 帧内第 3、4、6、7 字节为 `0x00`
> （SEQ 与 LEN 均为 0），`strlen()` 会在第 2 字节处截断，实际只传入 2 字节，永远无法命中。
> 若缓冲区以字符串方式管理，须另存一个长度变量。

两端须保持一致的约定（已定义在 `iap_app_port.h`）：

| 项 | 值 |
|---|---|
| 标志地址 | `0x2001FFF0`（DTCM 顶部 4 B，不经 Cache，软复位后保留） |
| 魔数 | `0xB00710AD` |
| 命令字 | `0x40` |

> 该标志不可置于 AXI SRAM：AXI SRAM 为 cacheable 区域，调试器或 DMA 写入可能被 D-Cache 掩盖。

### 4.3 第三步：修改链接基址

链接基址配置错误会导致跳转后立即触发 HardFault。

Keil（`Options for Target → Target`）：

| 项 | 值 |
|---|---|
| IROM1 Start | `0x08020000` |
| IROM1 Size | `0x1E0000`（1920 KB） |

IRAM 配置保持芯片原有设置，无需改动。CubeMX 侧 `Minimum Stack Size` 建议 ≥ `0x800`。

参考：本仓库 `App/MDK-ARM/Test.uvprojx` 中写为 `IROM(0x8020000-0x81FFFFF)`。

### 4.4 保证时钟与外设自洽

Bootloader 在跳转前会将时钟树恢复为复位状态（HSI 64 MHz、PLL 关闭），并复位其使用过的外设。因此 App 须满足：

- `SystemClock_Config()` 中完整配置 PLL、电压档位（VOS0）与 Flash latency，不得假设上电时已运行于 480 MHz；
- 自行初始化全部外设（USART、DMA、TIM 等），不得依赖 Bootloader 遗留的配置；
- 若使用 IWDG，须由 App 自行初始化并喂狗。Bootloader 不会在跳转前启动看门狗。

### 4.5 生成镜像并下载

Keil `Options for Target → Output` 中勾选 **Create HEX File**（工程默认已启用）。构建后在输出目录生成 `xxx.hex`。如需 `.bin`，在 `User → After Build` 中添加：

```
fromelf --bin --output ".\Test\Test.bin" ".\Test\Test.axf"
```

> 推荐使用 `.hex`：其自带地址信息，工具会校验起始地址是否为 `0x08020000`。

下载（推荐使用本项目工具，自动处理 CRC32、分块、写头与重启）：

```bash
python tools/iap_host.py --port COM3 ping
python tools/iap_host.py --port COM3 enter-boot        # App 运行期间亦可切入
python tools/iap_host.py --port COM3 download App/MDK-ARM/Test/Test.hex --reboot
```

工具执行顺序：按镜像长度计算扇区数 → 擦除 → 以 2 KB 为单位逐帧传输并确认 → 回读整包计算 CRC32 → 写入 32 B 镜像头 → 重启。

### 4.6 接入检查清单

| # | 检查项 | 不满足的后果 |
|---|---|---|
| 1 | IROM 起始 `0x08020000`，大小 ≤ `0x1E0000` | 跳转即 HardFault（`CFSR=0x20000`，`PC=0`） |
| 2 | 已加入 `iap_app_port.c/.h`：`0x08020400` 有 32 B `"KEIL"`，且 VTOR 被设为 `0x08020000` | 调试器烧录后设备停留 Boot 模式，或中断跳转异常 |
| 3 | 收包路径已调用 `AppBootCmd_Feed()` | App 不响应 `PING`/`REBOOT`/`ENTER_BOOT`，GUI 的"自动切入"与 `enter-boot` 失效，只能手动复位抢 800 ms 窗口 |
| 4 | `SystemClock_Config()` 自包含，不依赖既有时钟 | 进入 `Error_Handler()` 或时钟异常 |
| 5 | 镜像 ≤ 1.92 MB | 下载被 `BEGIN` 拒绝（`NAK 0x01`） |
| 6 | 串口波特率 460800（含透传模块） | 握手无响应或数据乱码 |
| 7 | 未占用 `0x2001FFF0`（若使用 DTCM 顶部） | 运行期间切换升级功能失效 |

---

## 5. Bootloader 行为说明

| 场景 | 行为 |
|---|---|
| 上电，800 ms 内无合法帧且镜像有效 | 跳转至 App |
| 上电，镜像无效或镜像头为 `0xFF` | 驻留升级模式（LED 5 Hz 闪烁） |
| App 发送 `CMD 0x40` | App 软复位 → Bootloader 驻留升级模式 |
| 下载过程中 | LED：5 Hz 待机 → 常亮（擦除） → 2 Hz（传输） → 常亮（校验与写头） → 5 Hz |
| 擦除或传输失败、CRC 不符 | LED 每秒短促闪烁；不写镜像头，设备停留升级模式 |
| 升级过程掉电 | 镜像头不存在 → 下次上电驻留升级模式，可重新传输 |

命令行工具子命令：

```bash
python tools/iap_host.py --port COM3 ping        # 握手，返回版本与 tag
python tools/iap_host.py --port COM3 info        # 查询基址/容量/已装长度/有效标志
python tools/iap_host.py --port COM3 read 0x08020400 32
python tools/iap_host.py --port COM3 enter-boot  # App 运行期间切换升级模式
python tools/iap_host.py --port COM3 download app.hex --reboot
python tools/iap_host.py --port COM3 reboot
python tools/iap_bench.py --port COM3 --sizes 64,512   # 分尺寸测速
```

---

## 6. 故障排查

| 现象 | 原因 | 处理 |
|---|---|---|
| 跳转后 `CFSR=0x00020000`、`PC=0` | 跳转代码写成 `__set_MSP(); func();`，AC6 在切换栈指针后仍从新栈读取函数指针 | 改用单段汇编 `msr msp / dsb / isb / cpsie i / bx`（参见 `BL/myCode/Boot/boot.c`） |
| 调试器烧录后 App 不启动、串口无输出 | 镜像头缺少 `"KEIL"` 标记 | 按 4.1 节加入 `iap_app_port.c` |
| IAP 下载返回 `NAK 0x01` | 镜像超过 1.92 MB，或帧负载与固件 `IAP_DATA_MAX` 不匹配 | 检查镜像大小与 `IAP_PAYLOAD_MAX`/`IAP_DATA_MAX` |
| 设备周期性复位（约 0.8 s 一次） | 跳转清理逻辑执行了全外设复位，导致 PWR 电压档位恢复默认 | 仅复位 Bootloader 使用过的外设，且须在降频之后执行 |
| 升级后 App 卡死或复位循环 | App 镜像不完整，或 CRC 校验未通过 | 重新下载；用 `READ 0x08020400` 确认镜像头为 `IMAP` |
| 无线链路数据乱码 | 透传模块波特率非 460800 | ESP8266 使用 `AT+UART_DEF` 设为 460800 |

---

## 7. 设计约束

- **单槽设计**：无 A/B 分区与版本回滚。升级失败依赖"镜像头最后写入"保证设备可恢复，但无法回退至旧版本。
- **无签名与加密**：仅提供 CRC32 完整性校验，不具备防篡改能力。
- **Bootloader 不可自更新**：Bootloader 损坏时只能通过调试器（Keil/DAPLink）恢复。
- **App 侧看门狗需自行实现**：Bootloader 不会遗留 IWDG 配置。
