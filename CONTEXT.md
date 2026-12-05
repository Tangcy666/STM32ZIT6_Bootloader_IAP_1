# 项目上下文（CONTEXT）

> 面向接手者与 AI 助手的速览。**先读这份，再读 README（怎么用）与 docs/IAP_Bootloader_Plan.md（为什么这样设计 + 全部实测数据）。**

最后更新：2026-12-05

---

## 1. 这个项目是什么

STM32H743ZIT6 上的 **单槽串口 IAP Bootloader** 与配套上位机工具。核心能力：

- 通过 USART1（460800-8-N-1）现场升级 App，无需拆机、无需调试器；
- 掉电安全：整包校验通过后才写镜像头，任何时刻断电都不会变砖；
- App 运行中可命令切回升级模式；
- 有线 512 KB 约 18.5 s，无线（ESP8266 透传）约 23 s。

硬件：STM32H743ZIT6（2 MB Flash / 1 MB RAM），Keil MDK + ARMCLANG V6.24，调试器 DAPLink（CMSIS-DAP 克隆件）。

---

## 2. 目录结构

```
Test_ZIT6_Bootloader/
├── App/                    应用工程（与 BL 平级，CubeMX + Keil，Target: Test）
│   ├── Core/               CubeMX 生成区（含自定义 app_bootcmd.c）
│   ├── myCode/             Hardware/ 与 Software/ 业务代码
│   ├── Drivers/  Middlewares/
│   ├── Test.ioc
│   └── MDK-ARM/Test.uvprojx
├── BL/                     Bootloader 工程（Target: BL）
│   ├── Core/               CubeMX 生成区
│   ├── myCode/Boot/        boot.c / boot_led.c / boot_wdg.c / iap_*.c
│   ├── Drivers/            库副本（CubeMX 生成，83 MB，gitignore）
│   ├── BL.ioc
│   └── MDK-ARM/BL.uvprojx
├── tools/                  iap_host.py（协议实现 + CLI）、iap_bench.py（测速）
│   └── IapGui/             WPF 客户端（.NET 9，需 .NET 9 Desktop Runtime）
├── docs/IAP_Bootloader_Plan.md   设计决策 + 27 节实测记录
├── README.md               使用与接入指南
└── CONTEXT.md              本文件
```

**新克隆仓库后必须执行一次**（`BL/Drivers/` 不入库）：

```bash
cp -r App/Drivers BL/Drivers
```

---

## 3. 关键常量（改协议时两边都要改）

| 常量 | 值 | 位置 |
|---|---|---|
| Boot 区 | `0x08000000` – `0x0801FFFF`（128 KB） | `BL/myCode/Boot/iap_flash.h` |
| App 区 | `0x08020000` – `0x081FFFFF`（1920 KB，15 扇区） | 同上 |
| 镜像头 | `0x08020400`（32 B） | `iap_image.h` |
| IMAP 魔数 | `0x50414D49`（IAP 安装后写入） | `iap_image.h` |
| KEIL 魔数 | `0x4C49454B`（编译进镜像，调试器直烧用） | `iap_image.h` / `App/Core/Src/main.c` |
| 帧负载 | 4 B offset + **2048 B 数据** | `IAP_PAYLOAD_MAX=2052`、`IAP_DATA_MAX=2048`、主机 `CHUNK=2048` |
| 编程块 | 128 KB（=1 个扇区，64 帧） | `IAP_BLOCK_SIZE=131072` |
| 启动窗口 | 800 ms | `BOOT_WINDOW_MS` |
| 进 Boot 请求 | 地址 `0x2001FFF0`，魔数 `0xB00710AD`，命令 `0x40` | `App/Core/Inc/app_bootcmd.h` |
| IWDG | LSI + `IWDG1`，PR=4(/64)，RLR=3000 → 6 s | `BL/myCode/Boot/boot_wdg.c` |
| 串口 | USART1，PA9/PA10，**460800-8-N-1** | 两端一致，透传模块也必须一致 |

---

## 4. 当前状态（已完成 / 未完成）

**已完成并验证**

- UART IAP 端到端（擦除→传输→CRC32 回读→写头→重启）
- App 运行中切 Boot（`CMD 0x40` + 软复位 + RAM 标志）
- 双魔数：IAP 安装用 `IMAP`，Keil 直烧用 `KEIL`
- 跳转前环境清理（定向复位 BL 用过的外设，非全网复位）
- BL 侧 IWDG（只在驻留时启动，跳转前绝不启动）
- 2 KB 帧负载（有线/无线均验证）
- 无线透传（ESP8266，COM7）
- BL 彻底去 DMA（`.ioc` 与代码同步）
- App 外设精简（去掉 DAC1/TIM2/TIM5/USART3，Code 44 520 B）
- 分尺寸测速：46 KB / 64 KB / 128 KB / 132 KB / 512 KB
- Keil/DAPLink 下载对比（512 KB ≈ 49 s，串口 IAP 18.5 s）

**未完成**

- 断电注入测试（擦除中 / 传输 50% / 写头前后各断电一次）
- App 侧独立 IWDG（BL 不会遗留，需 App 自己初始化）
- Boot 自更新（Boot 损坏只能靠调试器恢复）
- 镜像签名/加密（当前仅 CRC32 完整性）

---

## 5. 踩过的坑（改代码前务必看）

| 坑 | 症状 | 正确做法 |
|---|---|---|
| 跳转用 C 写法 | `CFSR=0x20000`、`PC=0`、INVSTATE | 必须单段汇编 `msr msp/dsb/isb/cpsie i/bx`；AC6 会在切栈后从新栈读函数指针 |
| 全网复位外设 | 约 0.8 s 一次复位循环，`uwTick` 反复归零 | 只复位 BL 用过的外设，且必须在降频到 HSI **之后**；全网复位会打回 PWR 电压档位，480 MHz 下立即锁死 |
| IWDG 在跳转前启动 | App 每 6 s 被复位一次 | IWDG 除复位无法停止，只能在"确定驻留"分支启动 |
| 手改 `.ioc` | CubeMX 一 Generate 就覆盖回去 | 必须在 CubeMX GUI 里关外设再生成 |
| 只改 `IAP_PAYLOAD_MAX` | 第一帧就 `NAK 0x01` | `IAP_DATA_MAX` 是独立常量，必须同步改 |
| 删外设只删实例 | `use of undeclared identifier 'Uart_HMI'` | `uart.c` 三处 HAL 回调（Rx/Tx/Error）里的分支要一并删 |
| `ser.read(256)` 读 ACK | 传输只有 14 KB/s | 按 `in_waiting` 读，否则每帧白等一个超时（实测差 3 倍） |
| 中断 pyOCD 操作 | `hid.device.open_path: already open` | DAPLink HID 句柄卡死，只能拔插 USB |
| 改 `uvprojx` 用跨块正则 | 文件项从 53 项被删到 8 项 | 改完必须核对 `<FilePath>` 计数并编译 |

---

## 6. 构建与烧录

```bash
# 编译（日志统一放 E:\keil_dbg\）
UV4.exe -b App\MDK-ARM\Test.uvprojx -t Test -j0 -o E:\keil_dbg\build_log.txt
UV4.exe -b BL\MDK-ARM\BL.uvprojx     -t BL   -j0 -o E:\keil_dbg\build_bl.txt

# 烧录（Keil 命令行）
UV4.exe -f BL\MDK-ARM\BL.uvprojx -t BL -j0 -o E:\keil_dbg\flash_bl.txt

# IAP 下载（推荐，自动处理 CRC/分块/写头/重启）
python tools/iap_host.py --port COM7 enter-boot
python tools/iap_host.py --port COM7 download App/MDK-ARM/Test/Test.hex --reboot
```

当前编译尺寸：App Code 44 520 B；BL Code 40 550 B（RAM 150 KB，AXI SRAM）。

---

## 7. Git 约定

- 分支 `main`，提交身份 `Tang <2247483203@qq.com>`，无远程。
- Conventional Commits：`feat|fix|refactor|chore|docs|build|perf|test(scope): summary`，正文用 `- ` 列改动点与验证结果。
- **每次功能改动并编译验证通过后必须提交**，不要长期留工作区。
- 不入库：`BL/Drivers/`（83 MB 副本）、Keil 产物（`*.axf/*.hex/*.map/*.o`）、`App/MDK-ARM/Test/`、`*.uvguix*`、`*.uvoptx`、`.workbuddy/`。
- 保留入库：`*.uvprojx`、`*.ioc`、`.mxproject`、启动汇编、`App/.vscode/settings.json`。

---

## 8. 已知限制

- **单槽**：无 A/B 分区与回滚，升级失败依赖"头最后写"保证不变砖，但不能回退旧版本。
- **无签名**：仅 CRC32，不具备防篡改能力。
- **Boot 不可自更新**。
- 无线链路单帧 RTT 约 30 ms，512 KB 有 256 次往返；想再快需要窗口/流水线（多帧在途），不是加大帧能解决的。

---

## 9. 相关文档

| 文件 | 内容 |
|---|---|
| `README.md` | 分区约定、六步接入新 App 工程、检查清单、故障对照表 |
| `docs/IAP_Bootloader_Plan.md` | 设计决策、协议细节、27 节实测数据与事故复盘 |
| `tools/IapGui/README.md` | WPF 客户端构建与使用 |
| `~/.workbuddy/skills/pyocd-debug/` | pyOCD 命令行调试技能（故障解码、复位循环检测、SWD 烧写） |
