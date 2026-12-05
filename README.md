# STM32H743 串口 IAP Bootloader

基于 USART1 的 Bootloader + 上位机工具，支持现场升级、镜像校验、断电恢复、运行中切入升级模式。

| 文档 | 内容 |
|---|---|
| 本页 | 怎么用：搭环境、烧录、升级、接入新工程 |
| [`docs/PROTOCOL_REFERENCE.md`](docs/PROTOCOL_REFERENCE.md) | 协议与常量：分区、帧格式、命令字、分块参数、移植检查点 |
| [`docs/PITFALLS.md`](docs/PITFALLS.md) | 踩坑记录：跳转、外设清理、CubeMX、传输、WPF 布局 |
| [`docs/IAP_Bootloader_Plan.md`](docs/IAP_Bootloader_Plan.md) | 设计决策与全部实测数据 |

**我要做什么？**

| 需求 | 看哪里 |
|---|---|
| 第一次搭环境、编译、烧录 | [3. 使用方法](#3-使用方法) |
| 给现场设备升级固件 | [3.4](#34-烧录-app) / [3.5 GUI](#35-图形界面推荐给不熟悉命令行的同事) |
| 把新工程接进来当 App | [4. 接入指南](#4-把新的-cubemx--keil-工程接入为-app重点) |
| 出问题了 | [6. 常见故障对照](#6-常见故障对照) |

---

## 1. 分区约定

| 区域 | 地址范围 | 大小 | 内容 |
|---|---|---|---|
| Bootloader | `0x08000000` – `0x0801FFFF` | 128 KB | 本工程的 `BL/` |
| App | `0x08020000` – `0x081FFFFF` | 1920 KB（15 扇区） | 应用固件 |
| 镜像头 | `0x08020400` – `0x0802041F` | 32 B | IAP 安装成功后才写入 |

协议串口：**USART1，460800-8-N-1**（也适用于 ESP8266 等透传模块，波特率必须一致）。

---

## 2. 目录

```
App/                   App 工程（与 BL 同级，独立 CubeMX 工程，Target: Test）
  Core/                CubeMX 生成区（含 app_bootcmd.c）
  myCode/              业务代码（Hardware / Software）
  Drivers/ Middlewares/
  MDK-ARM/             Test.uvprojx
  Test.ioc
BL/                    Bootloader 工程（独立 CubeMX 工程，Target: BL）
  Core/                CubeMX 生成区
  myCode/Boot/         boot.c / boot_led.c / boot_wdg.c / iap_*.c
  Drivers/             库副本（CubeMX 生成，83 MB，已 gitignore）
  BL.ioc
  MDK-ARM/             BL.uvprojx
tools/                 iap_host.py（协议实现 + CLI）、iap_bench.py（测速）
  IapGui/              WPF 图形客户端（.NET 9，依赖框架，约 1.8 MB）
docs/                  设计与实测文档
```

两个工程完全平级、互不引用；`App/` 内的 `../Core`、`../Drivers`、`../myCode`、`../Middlewares`
都是相对 `App/MDK-ARM/` 的路径，因此搬迁目录不影响工程文件。

> 新克隆仓库后，若 `BL/Drivers/` 不存在，执行 `cp -r App/Drivers BL/Drivers`（两工程用同一版本 HAL），或用 CubeMX 打开 `BL/BL.ioc` 生成一次。

---

## 3. 使用方法

### 3.1 首次准备

```bash
git clone https://github.com/Tangcy666/STM32ZIT6_Bootloader_IAP_1.git
cd STM32ZIT6_Bootloader_IAP_1

# BL/Drivers 不入库（83 MB 副本），必须补一次
cp -r App/Drivers BL/Drivers
```

硬件：STM32H743 板 + DAPLink（或任意 SWD 调试器），调试串口接 **PA9/PA10**。
无线方案则用 ESP8266 透传，同样 460800-8-N-1。

### 3.2 编译两个工程

```bash
# App
"D:/Program Files/Keil_v5/UV4/UV4.exe" -b App/MDK-ARM/Test.uvprojx -t Test -j0 -o build_app.txt

# Bootloader
"D:/Program Files/Keil_v5/UV4/UV4.exe" -b BL/MDK-ARM/BL.uvprojx -t BL -j0 -o build_bl.txt
```

当前尺寸：App `Code 44 520 B`，BL `Code 40 550 B`。均为 0 Error 0 Warning。

### 3.3 第一次烧录 Bootloader（必须用调试器）

Bootloader 本身**不能通过 IAP 写入**，首次必须用 DAPLink/ST-Link 烧：

```bash
UV4.exe -f BL/MDK-ARM/BL.uvprojx -t BL -j0 -o flash_bl.txt
```

成功标志：`Erase Done. Programming Done. Application running.`

### 3.4 烧录 App

**方式一：调试器直烧**（开发阶段最快）

```bash
UV4.exe -f App/MDK-ARM/Test.uvprojx -t Test -j0 -o flash_app.txt
```

App 镜像里带 `"KEIL"` 标记（`0x08020400`），Bootloader 见到就直接跳转，无需额外操作。

**方式二：串口 IAP**（现场升级，无需调试器）

```bash
python tools/iap_host.py --port COM7 ping         # 确认能通信
python tools/iap_host.py --port COM7 download App/MDK-ARM/Test/Test.hex --reboot
```

若设备正在运行 App，工具会先发 `CMD 0x40` 让它切到 Bootloader 再下载。

### 3.5 图形界面（推荐给不熟悉命令行的同事）

**开箱即用**：直接运行 `tools/IapGui/dist/IapGui.exe`，无需编译。

```
tools/IapGui/dist/          已发布版本，共约 340 KB
├── IapGui.exe              双击运行
├── *.dll / *.json          依赖文件
└── 使用说明.txt
```

分发时把整个 `dist/` 目录拷给对方即可。

**前提**：需安装 [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)（一次性，约 60 MB）。

需要改代码时：

```bash
cd tools/IapGui
dotnet run        # 直接跑
./publish.sh      # 重新生成 dist/
```

操作流程：

1. 选串口与波特率（默认 460800）→ 点「连接」
2. 选固件：**拖入** `.hex`/`.bin`，或点「浏览…」，或把文件拖到 exe 图标上
3. 点「开始下载」——若设备在 App 模式，会自动切入 Bootloader
4. 完成后自动重启，并回读 INFO 确认

界面下方实时显示百分比、速率、剩余时间；日志区右键可清空或复制全部。

### 3.6 日常升级流程（最常用）

| 场景 | 操作 |
|---|---|
| 改了 App 代码，要验证 | Keil 里 F8 直烧（调试器），最快 |
| 给现场设备升级 | GUI 或 `iap_host.py download`，串口/无线均可 |
| 设备起不来（无响应） | 复位后在 **800 ms 内**发 PING 即可驻留 Bootloader；或断电重上电后立刻下载 |
| 想确认装了什么 | `iap_host.py info` 或 GUI 的「查询信息」，看长度与有效标志 |

### 3.7 测速

```bash
python tools/iap_bench.py --port COM7 --sizes 64,128,512
```

实测参考：512 KB 有线约 18.5 s，无线（ESP8266）约 23 s。

---

## 4. 把**新的 CubeMX + Keil 工程**接入为 App（重点）

以下步骤适用于任何基于 CubeMX 生成的 STM32 工程，用于让它被本 Bootloader 加载。

### 4.1 第一步：改链接基址（否则跳转后必然 HardFault）

CubeMX → `Project Manager` → `Linker Settings`：

```
Minimum Heap Size / Stack 保持不变
Minimum Stack Size        ≥ 0x800（建议）
```

Keil 侧（`Options for Target → Target`）：

| 项 | 值 |
|---|---|
| IROM1 Start | `0x08020000` |
| IROM1 Size | `0x1E0000`（1920 KB） |
| IRAM1 | 按芯片实际配置，通常 `0x20000000` 起 128 KB |
| IRAM2 | 若用 AXI SRAM：`0x24000000` 起 512 KB |

`BL.uvprojx` 里的写法是把基址放在 `<Cpu>` 行中：`IROM(0x8020000-0x81FFFFF)`。

### 4.2 第二步：让 App 自己设置向量表

CubeMX 生成工程里，`system_stm32h7xx.c` 的这段赋值被宏包住：

```c
#if defined(USER_VECT_TAB_ADDRESS)
  SCB->VTOR = FLASH_BANK1_BASE | VECT_TAB_OFFSET;
#endif
```

而 `USER_VECT_TAB_ADDRESS` **默认是注释状态**。必须在 Keil 的 `Options for Target → C/C++ → Define` 里加上：

```
VECT_TAB_OFFSET=0x00020000,USER_VECT_TAB_ADDRESS
```

> 不加也能跑（Bootloader 跳转前会设 VTOR），但用调试器直接启动 App 时向量表就错了。这是必须项。

### 4.3 第三步：`0x08020400` 预留 32 B 并写入 `"KEIL"` 标记

镜像头槽位在 App 镜像内必须**由 App 自己占用并填 `"KEIL"`**。加到 `main.c` 的 `USER CODE BEGIN 0`：

```c
/* 0x08020400 的 32 B 镜像头槽位：编译进镜像时写 "KEIL"（0x4C49454B），
   表示"本镜像由调试器直烧"，Bootloader 只校验向量表即放行；
   走串口 IAP 时 Bootloader 会先把这 32 B 清成 0xFF，再写真正的 IMAP 头。 */
__attribute__((used, section(".ARM.__at_0x08020400")))
const uint8_t boot_hdr_reserved[32] =
{
    0x4B, 0x45, 0x49, 0x4C,     /* "KEIL" */
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
    0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF
};
```

要点：

- `__attribute__((used))` 必须有，否则未引用的常量数组会被链接器丢弃；
- 绝对地址段 `.ARM.__at_0x08020400` 适用于 AC6（ARMCLANG）；AC5 用 `__attribute__((at(0x08020400)))`；
- **不要**改成全 `0xFF` 以外的其它值，也不要让代码占用这段——Flash 只能 1→0，写错的位无法恢复。

### 4.4 第四步：保证时钟与外设自洽（Bootloader 不会替你配置）

Bootloader 跳转前会把时钟树恢复为复位态（HSI 64 MHz、PLL 关闭），并复位它用过的外设。因此 App 必须：

- 在 `SystemClock_Config()` 里**完整**配置 PLL / 电压档位（VOS0）/ Flash latency，不要假设"上电时已经是 480 MHz"；
- 自己初始化所有外设（USART、DMA、TIM…），不要依赖 Bootloader 留下的配置；
- 若使用 IWDG：Bootloader **不会**在跳转前启动看门狗，所以 App 里的 IWDG 需由 App 自己初始化并喂狗。

### 4.5 第五步（可选）：支持"运行中切到升级模式"

在 App 里加入命令监听，收到 `CMD 0x40` 后写请求标志并软复位，Bootloader 启动时消费该标志并驻留升级模式。

可直接复制本仓库的 `App/Core/Src/app_bootcmd.c` + `App/Core/Inc/app_bootcmd.h`（约 120 行，不依赖其它模块），并在主循环的回显/收包路径调用：

```c
AppBootCmd_Feed(rx_buf, rx_len);   /* 命中 CMD_ENTER_BOOT 时写标志并 NVIC_SystemReset()，不返回 */
```

关键约定（两端必须一致）：

| 项 | 值 |
|---|---|
| 标志地址 | `0x2001FFF0`（DTCM 顶部 4 B，不经 Cache、软复位后保留） |
| 魔数 | `0xB00710AD` |
| 命令字 | `0x40` |

> 不要用 AXI SRAM 存放该标志：AXI SRAM 是 cacheable，调试器或 DMA 写入可能被 D-Cache 掩盖。

### 4.6 第六步：输出镜像并下载

Keil `Options for Target → Output` 勾选 **Create HEX File**（工程默认已开），构建后在输出目录得到 `xxx.hex`；如需 `.bin`，在 `User → After Build` 里加：

```
fromelf --bin --output ".\Test\Test.bin" ".\Test\Test.axf"
```

> 下载用 `.hex` 更省心：它自带地址信息，工具会校验起始地址是否为 `0x08020000`。

下载（推荐走本项目工具，自动处理 CRC32、分块、写头、重启）：

```bash
python tools/iap_host.py --port COM3 ping
python tools/iap_host.py --port COM3 enter-boot        # App 运行中也能切入
python tools/iap_host.py --port COM3 download App/MDK-ARM/Test/Test.hex --reboot
```

工具会：按镜像长度计算扇区数 → 擦除 → 每帧 2 KB 传输并逐帧 ACK → 回读整包 CRC32 → 写 32 B 镜像头 → 重启。

### 4.7 接入检查清单

| # | 检查项 | 不满足的后果 |
|---|---|---|
| 1 | IROM 起始 `0x08020000`，大小 ≤ `0x1E0000` | 跳转即 HardFault（`CFSR=0x20000`，`PC=0`） |
| 2 | 定义 `VECT_TAB_OFFSET=0x00020000,USER_VECT_TAB_ADDRESS` | 调试器直接启动时中断跑飞 |
| 3 | `0x08020400` 有 32 B 的 `"KEIL"` 标记且 `used` | Keil 直烧后设备停在 Boot 模式不启动 |
| 4 | `SystemClock_Config()` 自包含，不依赖既有时钟 | 卡在 `Error_Handler()` 或时钟异常 |
| 5 | 镜像 ≤ 1.92 MB | 下载时被 `BEGIN` 拒绝（`NAK 0x01`） |
| 6 | 串口波特率 460800（含透传模块） | 握手无响应或乱码 |
| 7 | 未占用 `0x2001FFF0`（若使用 DTCM 顶部） | "运行中切升级"失效 |

---

## 5. Bootloader 侧行为速查

| 场景 | 表现 |
|---|---|
| 上电，800 ms 内无合法帧，镜像有效 | 跳转 App |
| 上电，镜像无效或头为 `0xFF` | 驻留升级模式（LED 5 Hz 快闪） |
| App 发出 `CMD 0x40` | App 软复位 → Boot 驻留升级模式 |
| 下载中 | LED：5 Hz 待机 → 常亮（擦除） → 2 Hz（传输） → 常亮（校验写头） → 5 Hz |
| 擦除/传输失败或 CRC 不符 | LED 每秒短促一闪；镜像头不写，设备仍停留升级模式 |
| 升级中掉电 | 镜像头不存在 → 下次上电驻留升级模式，可重传 |

命令行工具的全部子命令：

```bash
python tools/iap_host.py --port COM3 ping        # 握手，返回版本与 tag
python tools/iap_host.py --port COM3 info        # 查询基址/容量/已装长度/有效标志
python tools/iap_host.py --port COM3 read 0x08020400 32
python tools/iap_host.py --port COM3 enter-boot  # App 运行中切升级
python tools/iap_host.py --port COM3 download app.hex --reboot
python tools/iap_host.py --port COM3 reboot
python tools/iap_bench.py --port COM3 --sizes 64,512   # 分尺寸测速
```

---

## 6. 常见故障对照

| 现象 | 原因 | 处理 |
|---|---|---|
| 跳转后 `CFSR=0x00020000`、`PC=0` | 跳转代码写成 `__set_MSP(); func();`，AC6 在切栈后仍从新栈读函数指针 | 用单段汇编 `msr msp/dsb/isb/cpsie i/bx`（见 `BL/myCode/Boot/boot.c`） |
| Keil 烧完 App 不启动、串口无输出 | 头区没有 `"KEIL"` 标记 | 按 4.3 添加预留数组 |
| IAP 下载后 `NAK 0x01` | 镜像超过 1.92 MB，或帧负载与固件 `IAP_DATA_MAX` 不匹配 | 检查镜像大小与 `IAP_PAYLOAD_MAX/IAP_DATA_MAX` |
| 设备周期性复位（约 0.8 s） | 跳转清理里做了"全网复位"，把 PWR 电压档位打回默认 | 只复位用过的外设，且在降频之后 |
| 升级后 App 卡死、复位循环 | App 镜像半包 / CRC 未通过 | 重新下载；`READ 0x08020400` 确认头为 `IMAP` |
| 无线链路乱码 | 透传模块波特率不是 460800 | ESP8266 用 `AT+UART_DEF` 设为 460800 |

---

## 7. 已知限制

- **单槽**：没有 A/B 分区与回滚，升级失败依赖"头最后写"保证不变砖，但不能回到旧版本。
- **无加密/签名**：仅 CRC32 完整性校验，不具备防篡改能力。
- **Boot 自更新**未实现：Bootloader 本身损坏只能靠调试器（Keil/DAPLink）恢复。
- **App 侧看门狗**需自行实现，Bootloader 不会遗留 IWDG。
