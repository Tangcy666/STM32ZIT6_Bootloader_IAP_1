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
  Core/                CubeMX 生成区（含 app_bootcmd.c）
  myCode/              业务代码（Hardware / Software）
  Drivers/ Middlewares/
  MDK-ARM/             Test.uvprojx
  Test.ioc
BL/                    Bootloader 工程（独立 CubeMX 工程，Target: BL）
  Core/                CubeMX 生成区
  myCode/Boot/         boot.c / boot_led.c / boot_wdg.c / iap_*.c
  Drivers/             库副本（CubeMX 生成，83 MB，未纳入版本控制）
  BL.ioc
  MDK-ARM/             BL.uvprojx
tools/                 iap_host.py（协议实现与命令行工具）、iap_bench.py（分尺寸测速）
  IapGui/              WPF 图形客户端（.NET 9，框架依赖部署）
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
tools/IapGui/dist/          已发布版本，共约 390 KB
├── IapGui.exe              可执行文件（已内嵌应用图标）
├── *.dll / *.json          依赖文件
└── 使用说明.txt
```

分发时复制整个 `dist/` 目录即可。

**运行前提**：目标机器须安装 [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)（一次性安装，约 60 MB）。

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

以下步骤适用于任意基于 CubeMX 生成的 STM32 工程，使其可被本 Bootloader 加载。

### 4.1 修改链接基址

链接基址配置错误会导致跳转后立即触发 HardFault。

CubeMX → `Project Manager` → `Linker Settings`：

```
Minimum Heap Size / Stack 保持不变
Minimum Stack Size        ≥ 0x800（建议值）
```

Keil（`Options for Target → Target`）：

| 项 | 值 |
|---|---|
| IROM1 Start | `0x08020000` |
| IROM1 Size | `0x1E0000`（1920 KB） |
| IRAM1 | 按芯片实际配置，通常 `0x20000000` 起 128 KB |
| IRAM2 | 使用 AXI SRAM 时为 `0x24000000` 起 512 KB |

`BL.uvprojx` 中将基址写于 `<Cpu>` 行：`IROM(0x8020000-0x81FFFFF)`。

### 4.2 配置向量表

CubeMX 生成的 `system_stm32h7xx.c` 中，该赋值被宏包裹：

```c
#if defined(USER_VECT_TAB_ADDRESS)
  SCB->VTOR = FLASH_BANK1_BASE | VECT_TAB_OFFSET;
#endif
```

`USER_VECT_TAB_ADDRESS` 默认处于注释状态，须在 Keil `Options for Target → C/C++ → Define` 中添加：

```
VECT_TAB_OFFSET=0x00020000,USER_VECT_TAB_ADDRESS
```

> 未定义该宏时，经 Bootloader 跳转仍可运行（跳转前已设置 VTOR），但使用调试器直接启动 App 时向量表指向错误位置。因此该项为必需配置。

### 4.3 预留镜像头并写入 KEIL 标记

`0x08020400` 处的 32 B 槽位须由 App 自身占用并填充 `"KEIL"`。在 `main.c` 的 `USER CODE BEGIN 0` 段加入：

```c
/* 0x08020400 的 32 B 镜像头槽位：编译进镜像时写入 "KEIL"（0x4C49454B），
   表示该镜像由调试器直接烧录，Bootloader 仅校验向量表即放行；
   经串口 IAP 安装时，Bootloader 会先将该 32 B 清为 0xFF，再写入 IMAP 头。 */
__attribute__((used, section(".ARM.__at_0x08020400")))
const uint8_t boot_hdr_reserved[32] =
{
    0x4B, 0x45, 0x49, 0x4C,     /* "KEIL" */
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF
};
```

注意事项：

- `__attribute__((used))` 不可省略，否则未被引用的常量数组会被链接器丢弃；
- 绝对地址段 `.ARM.__at_0x08020400` 适用于 AC6（ARMCLANG）；AC5 应使用 `__attribute__((at(0x08020400)))`；
- 除前 4 字节外须保持 `0xFF`，且不得被其它代码占用。Flash 位只能由 1 变为 0，写入错误的位无法恢复。

### 4.4 保证时钟与外设自洽

Bootloader 在跳转前会将时钟树恢复为复位状态（HSI 64 MHz、PLL 关闭），并复位其使用过的外设。因此 App 须满足：

- `SystemClock_Config()` 中完整配置 PLL、电压档位（VOS0）与 Flash latency，不得假设上电时已运行于 480 MHz；
- 自行初始化全部外设（USART、DMA、TIM 等），不得依赖 Bootloader 遗留的配置；
- 若使用 IWDG，须由 App 自行初始化并喂狗。Bootloader 不会在跳转前启动看门狗。

### 4.5 支持运行期间切换升级模式（可选）

在 App 中增加命令监听：收到 `CMD 0x40` 后写入请求标志并触发软复位，Bootloader 启动时读取该标志并驻留升级模式。

可直接复用本仓库的 `App/Core/Src/app_bootcmd.c` 与 `App/Core/Inc/app_bootcmd.h`（约 120 行，无其它模块依赖），在主循环的收包路径调用：

```c
AppBootCmd_Feed(rx_buf, rx_len);   /* 命中 CMD_ENTER_BOOT 时写标志并 NVIC_SystemReset()，不返回 */
```

两端须保持一致的约定：

| 项 | 值 |
|---|---|
| 标志地址 | `0x2001FFF0`（DTCM 顶部 4 B，不经 Cache，软复位后保留） |
| 魔数 | `0xB00710AD` |
| 命令字 | `0x40` |

> 该标志不可置于 AXI SRAM：AXI SRAM 为 cacheable 区域，调试器或 DMA 写入可能被 D-Cache 掩盖。

### 4.6 生成镜像并下载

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

### 4.7 接入检查清单

| # | 检查项 | 不满足的后果 |
|---|---|---|
| 1 | IROM 起始 `0x08020000`，大小 ≤ `0x1E0000` | 跳转即 HardFault（`CFSR=0x20000`，`PC=0`） |
| 2 | 定义 `VECT_TAB_OFFSET=0x00020000,USER_VECT_TAB_ADDRESS` | 调试器直接启动时中断跳转异常 |
| 3 | `0x08020400` 存在 32 B `"KEIL"` 标记且带 `used` | 调试器烧录后设备停留 Boot 模式不启动 |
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
| 调试器烧录后 App 不启动、串口无输出 | 镜像头缺少 `"KEIL"` 标记 | 按 4.3 节添加预留数组 |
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
