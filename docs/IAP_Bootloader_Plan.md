# STM32H743 IAP Bootloader 设计规划

> 目标：在现有 `Test_ZIT6_Bootloader` 工程基础上实现串口 IAP，调试口 USART1 / 460800-8-N-1（DAPLink 板载 CH340，PC 侧枚举为 COM3）。
> 版本：v0.1 规划稿（2026-12-05）

---

## 0. 结论摘要

| 决策项 | 建议 |
|---|---|
| 分区架构 | **Boot 固定在 Bank1 扇区 0；App 双槽位于 Bank2（各 512 KB）** |
| 升级方式 | Bootloader 接收 → 写空闲槽 → 校验 → 改写元数据 → 复位跳转 |
| 擦写与通信隔离 | 借助双 Bank 独立性：Boot 运行于 Bank1 时擦写 Bank2，**不会暂停 CPU 与中断**，串口不丢字节 |
| 协议 | 自定义二进制帧（0xAA55 帧头 + SEQ + CMD + LEN + CRC16），负载 1024 B，停止等待 ACK |
| 镜像完整性 | 整包 CRC32（升级时校验）+ 逐帧 CRC16（传输纠错） |
| 选项字节 | **v1 不修改**（不用 SWAP_BANK / BOOT_ADD0），降低变砖风险 |
| 512 KB 升级耗时 | 约 18 s（典型值），最坏约 24 s |

---

## 1. 已核实的硬件与 HAL 约束

| 项目 | 事实 | 影响 |
|---|---|---|
| Flash 容量 | 2 MB，2 个独立 Bank，各 1 MB（Bank1 `0x08000000`、Bank2 `0x08100000`） | 可 A/B 双槽 |
| 扇区 | 每 Bank 8 个扇区 × 128 KB | 最小擦除粒度 128 KB，槽位必须按 128 KB 对齐 |
| 编程粒度 | Flash Word = 32 B（256 bit + 10 bit ECC） | 写入地址与长度均须 32 B 对齐/整数倍 |
| 擦除时间 | 128 KB 扇区：**1 s 典型 / 2 s 最大**（并行度 x64） | 看门狗周期须 > 2 s，或按扇区之间喂狗 |
| 编程时间 | 32 B Flash Word：**100 µs 典型 / 200 µs 最大**（x64） | 512 KB ≈ 16384 字 ≈ 1.6 s |
| 同 Bank 擦写 | 擦写所在 Bank 会**停止该 Bank 上执行的所有代码与中断** | 必须在异 Bank 内擦写，否则串口数据丢失 |
| 扇区编号（HAL） | `FLASH_SECTOR_TOTAL = 8`，**每个 Bank 内部编号 0–7**，Bank 由 `FLASH_EraseInitTypeDef.Banks` 选择 | Bank2 首个扇区写 `FLASH_SECTOR_0 + FLASH_BANK_2`；`FLASH_SECTOR_8` 在 H743 上不存在 |
| VTOR 对齐 | 向量表偏移须为 **512 B 的整数倍** | 槽位地址天然满足（512 KB 对齐） |
| 选项字节 | `SWAP_BANK`（`OB_USER_SWAP_BANK`）、`BOOT_ADD0/1`（`OPTIONBYTE_CM7_BOOTADD`） | v1 不动；仅在设计 C 方案时使用 |
| 擦写寿命 | 10 k 次/扇区 | 元数据需日志式/交替写，避免反复擦同一扇区 |

数据来源：ST `STM32H7-Memory-Flash` 培训资料、DS12110 Rev10 表 53（Flash programming）、AN4767（双 Bank 固件更新）、本工程 `stm32h743xx.h`（`FLASH_SECTOR_TOTAL=8`、`FLASH_BANK2_BASE=0x08100000`）、`stm32h7xx_hal_flash_ex.c`（`FLASH_Erase_Sector` 将扇区号写入所选 Bank 的 `CR1/CR2`）。

---

## 2. 架构方案对比

### 方案 A：Boot 在 Bank1，App 双槽在 Bank2（推荐）

```
Boot   : Bank1 sector0   0x08000000 – 0x0801FFFF   (128 KB)
Meta   : Bank1 sector1   0x08020000 – 0x0803FFFF   (128 KB)
Meta 备: Bank1 sector7   0x080E0000 – 0x080FFFFF   (128 KB)
备用   : Bank1 sector2–6                          (640 KB 预留：Boot 备份/参数/日志)
App A  : Bank2 sector0–3 0x08100000 – 0x0817FFFF   (512 KB)
App B  : Bank2 sector4–7 0x08180000 – 0x081FFFFF   (512 KB)
```

- 优点：擦写 Bank2 时 Boot 在 Bank1 继续运行，串口零丢包；A/B 天然支持回滚；不碰选项字节。
- 缺点：App 需两套链接配置（槽 A/槽 B 起始地址不同）；单槽上限 512 KB。

### 方案 B：单槽 + Bank2 暂存再回拷

App 固定运行在 `0x08020000`，新镜像先写 Bank2 暂存，校验后回拷到 Bank1。
- 优点：App 只有一套链接配置。
- 缺点：回拷阶段擦写 Bank1 会停 CPU（可接受，此时不通信），但掉电窗口内 App 被破坏，且无 A/B 回滚；额外多耗一次擦写寿命。

### 方案 C：Bank 交换（AN4767 风格，免独立 Boot）

App 自身接收新固件写入另一 Bank，翻 `SWAP_BANK` 后复位。两 Bank 均链接到 `0x08000000`，只需一套镜像。
- 优点：无独立 Boot 分区占用，1 MB 全给应用，切换近乎瞬时。
- 缺点：**交换期间必须有"不可修改代码"**（关闭中断/清 Cache/改 VTOR/翻位），该段二进制必须逐版本保持一致；`SWAP_BANK` 属于选项字节，写失败风险高于常规 Flash；掉电恢复依赖 `BOOT_ADD` 兜底，变砖概率上升。

**建议：v1 采用方案 A。** 方案 C 适合产品成熟后追求"零停机、无 Boot 分区"的场景，不建议在验证阶段引入。

---

## 3. 启动与升级流程

### 3.1 上电启动

1. `HAL_Init()` → 时钟 → `MX_GPIO_Init()` → `MX_DMA_Init()` → `MX_USART1_UART_Init()` → `Uart_Init/Uart_Start_Receive`。
2. 读取元数据（主/备两份，按 `seq` 取最新且 CRC32 正确者；都无效则回退默认 `active_slot = A`）。
3. 读取槽头：栈顶指针、复位向量、镜像长度、镜像 CRC32、有效标志。
4. 合法性检查（栈顶在 RAM 区、复位向量落在本槽地址范围、Thumb 位为 1、`valid` 标志为真）。
5. 合法 → 跳转；不合法 → 留在 Boot，LED 2 Hz 快闪，等待串口命令（1 s 内无数据则继续快闪）。

### 3.2 升级流程（状态机）

```
IDLE ──CMD_BEGIN──► ERASING ──擦除完成──► RECEIVING ──CMD_END──► VERIFYING ──CRC 匹配──► DONE ──► RESET
  │                     │                     │                      │
  └──任何错误──────────► ERROR ◄─────────────┴──── ACK 超时/CRC 错 ────┘
```

关键顺序（不可调换）：

1. `BEGIN{slot, size, crc32}` → 校验 size ≤ 512 KB、slot 非当前活动槽 → ACK。
2. 擦除目标槽的 4 个扇区（**逐扇区擦除并在扇区间喂狗**），擦除完成后回 `READY`。
3. `DATA{offset, payload}` → 累积到 32 B 对齐缓冲 → 编程 → ACK（重复帧按 offset 幂等处理）。
4. `END{crc32}` → 回读全镜像计算 CRC32 → 与声明值比对 → 写元数据（置 `valid=1`、切换 `active_slot`）。
5. `RESET` → 软复位后从新槽启动。

### 3.3 元数据（载体：128 KB 扇区，主备交替）

```c
typedef struct {
    uint32_t magic;        /* 'IAPM' = 0x4D504149 */
    uint16_t struct_ver;
    uint8_t  active_slot;  /* 0=A, 1=B */
    uint8_t  flags;        /* bit0: 上次升级异常中断 */
    uint32_t slot_len[2];
    uint32_t slot_crc[2];
    uint32_t seq;          /* 单调递增，用于择新 */
    uint32_t record_crc;   /* 覆盖以上字段 */
} iap_meta_t;              /* 32 B，正好一个 Flash Word */
```

- 主记录 `0x08020000`，备记录 `0x080E0000`，每次只擦写"较旧"的那一份，另一份始终有效。
- 掉电分析：擦除主记录时断电 → 备记录有效；写主记录时断电 → CRC 失败，退回备记录。

---

## 4. 串口协议规范（USART1 / 460800-8-N-1）

### 4.1 帧格式

| 字段 | 长度 | 说明 |
|---|---|---|
| 帧头 | 2 B | `0xAA 0x55` |
| SEQ | 2 B | 小端，帧序号，用于重复帧判定 |
| CMD | 1 B | 命令字，应答最高位置 1 |
| LEN | 2 B | 负载长度 0–1024 |
| PAYLOAD | LEN B | 数据 |
| CRC16 | 2 B | CRC16-CCITT-FALSE，覆盖 SEQ..PAYLOAD |

### 4.2 命令表

| CMD | 名称 | 请求负载 | 应答 |
|---|---|---|---|
| 0x01 | PING | — | Boot 版本、芯片 ID |
| 0x02 | INFO | — | 槽位地址/长度、当前活动槽、扇区大小 |
| 0x10 | BEGIN | slot(1) + size(4) + crc32(4) | ACK，随后 READY（擦除期间最长 8 s 无响应） |
| 0x11 | DATA | offset(4) + data | ACK；offset 非 32 B 对齐由 MCU 内部缓冲处理 |
| 0x12 | END | crc32(4) | ACK / 校验失败 |
| 0x13 | ABORT | — | 清状态 |
| 0x20 | READ | addr(4) + len(2) | 回读数据（联机校验） |
| 0x30 | REBOOT | — | 无应答，直接复位 |
| 0x31 | SET_ACTIVE | slot(1) | 改元数据并复位 |

### 4.3 时序与超时

| 参数 | 建议值 | 依据 |
|---|---|---|
| 帧内字节间隔超时 | 20 ms | 460800 下 1 B ≈ 21.7 µs，20 ms 足够容错 |
| ACK 等待 | 300 ms | 单帧 1034 B 传输 22.4 ms |
| BEGIN→READY 等待 | 10 s | 4 扇区 × 2 s 最坏值 + 余量 |
| 重传次数 | 3 | 超过则判定链路故障 |
| 单帧负载 | 1024 B | 1024+10 = 1034 B，占 1 KB 整数页，便于 PC 侧缓冲 |

### 4.4 有效吞吐

- 理论线速：460800 / 10 = 46 080 B/s。
- 帧开销 10 B / 1024 B ≈ 1 %，ACK 8 B ≈ 0.8 %，停止等待空转约 1 ms/帧。
- 实测预期：**40–44 KB/s**；512 KB 镜像传输 ≈ 12–13 s。

---

## 5. Flash 驱动实现要点

```c
#define APP_SLOT_A_ADDR   0x08100000U
#define APP_SLOT_B_ADDR   0x08180000U
#define SLOT_SIZE         0x00080000U   /* 512 KB */

static uint8_t fw_buf[32] __attribute__((aligned(32)));

bool iap_erase_slot(uint8_t slot)
{
    FLASH_EraseInitTypeDef er = {0};
    uint32_t err = 0;

    er.TypeErase    = FLASH_TYPEERASE_SECTORS;
    er.Banks        = FLASH_BANK_2;                 /* H743：扇区号按 Bank 内部 0..7 */
    er.Sector       = (slot == 0U) ? FLASH_SECTOR_0 : FLASH_SECTOR_4;
    er.NbSectors    = 4U;
    er.VoltageRange = FLASH_VOLTAGE_RANGE_3;

    HAL_FLASH_Unlock();
    __HAL_FLASH_CLEAR_FLAG(FLASH_FLAG_ALL_ERRORS_BANK2);
    HAL_StatusTypeDef st = HAL_FLASHEx_Erase(&er, &err);
    HAL_FLASH_Lock();
    return (st == HAL_OK) && (err == 0xFFFFFFFFU);
}

bool iap_write(uint32_t addr, const uint8_t *data, uint32_t len)  /* len: 32 的整数倍 */
{
    HAL_FLASH_Unlock();
    for (uint32_t i = 0; i < len; i += 32U) {
        memcpy(fw_buf, data + i, 32U);
        SCB_CleanDCache_by_Addr((uint32_t *)fw_buf, 32);   /* D-Cache 回写，避免写到陈旧数据 */
        if (HAL_FLASH_Program(FLASH_TYPEPROGRAM_FLASHWORD, addr + i, (uint32_t)fw_buf) != HAL_OK) {
            HAL_FLASH_Lock();
            return false;
        }
    }
    HAL_FLASH_Lock();
    SCB_InvalidateICache();          /* 编程后 I-Cache 可能残留旧内容 */
    return true;
}
```

要点：

1. `HAL_FLASH_Program()` 固定编程 32 B，`FlashAddress` 与源缓冲都须 32 B 对齐；不足 32 B 的尾包补 `0xFF`。
2. 待写数据在可缓存区（AXI SRAM `0x24000000`）时，必须先 `SCB_CleanDCache_by_Addr()`，否则 Flash 可能写入缓存中的旧值。
3. 回读校验前 `SCB_InvalidateDCache_by_Addr()`，否则读到的是缓存副本而非 Flash 实际内容。
4. 每次擦写前清 `FLASH_FLAG_ALL_ERRORS_BANK2`，否则残留错误标志会让后续编程连续失败。
5. Bank2 操作期间不得切到 Bank2 执行代码；升级全程 Boot 只从 Bank1 取指。

---

## 6. 跳转实现要点

```c
void boot_jump_to(uint32_t base)
{
    uint32_t sp = *(volatile uint32_t *)base;
    uint32_t rv = *(volatile uint32_t *)(base + 4U);

    /* 栈顶须落在 DTCM(0x2000_0000–0x2001_FFFF) 或 AXI SRAM(0x2400_0000–0x2407_FFFF) */
    if ((sp < 0x20000000U) || (sp > 0x24080000U)) return;
    /* 复位向量须位于 0x0800_0000–0x081F_FFFF 且 Thumb 位为 1 */
    if ((rv < 0x08000000U) || (rv > 0x081FFFFFU) || ((rv & 1U) == 0U)) return;

    __disable_irq();

    for (uint32_t i = 0U; i < 8U; i++) {          /* 关全部 NVIC 通道并清挂起 */
        NVIC->ICER[i] = 0xFFFFFFFFU;
        NVIC->ICPR[i] = 0xFFFFFFFFU;
    }
    SysTick->CTRL = 0U;                            /* 停 SysTick，否则跳转后可能立刻进中断 */

    HAL_UART_DeInit(&huart1);                       /* 释放 USART1 / DMA1_Stream0 */
    HAL_DMA_DeInit(&hdma_usart1_tx);

    SCB_CleanInvalidateDCache();                    /* 清 D-Cache，避免 App 读到 Boot 残留 */
    SCB_InvalidateICache();

    SCB->VTOR = base;                               /* 512 B 对齐，槽位满足 */
    __DSB();
    __ISB();

    __set_MSP(sp);
    __DSB();
    __ISB();
    ((void (*)(void))rv)();                         /* 跳 Reset_Handler，不是 main */
}
```

顺序不可调换：**关中断 → 停 SysTick → 关外设 → 清 Cache → 设 VTOR → 设 MSP → 跳转**。跳 `Reset_Handler` 而非 `main`，否则 App 的 `.data` 拷贝与 `.bss` 清零不会执行。

---

## 7. 工程组织

建议在**同一 Keil 工程内建三个 Target**，共享 `Core/` 与 `myCode/`，仅链接地址与宏不同：

| Target | IROM 起始 | IROM 大小 | `VECT_TAB_OFFSET` | 预处理宏 |
|---|---|---|---|---|
| `Boot` | 0x08000000 | 0x20000 | 0x00000000 | `BOOT_BUILD` |
| `App_A` | 0x08100000 | 0x80000 | 0x00100000 | `APP_SLOT=0` |
| `App_B` | 0x08180000 | 0x80000 | 0x00180000 | `APP_SLOT=1` |

- `VECT_TAB_OFFSET` 在 `Core/Src/system_stm32h7xx.c` 中通过宏覆盖（CubeMX 生成的 `#if !defined(VECT_TAB_OFFSET)` 正为此设计）。
- 命令行编译指定 Target：`UV4.exe -b Test.uvprojx -t "App_A" -j0 -o E:\keil_dbg\build_appA.txt`。
- 建议新增目录：

```
myCode/Boot/iap_flash.c/.h        Flash 擦写读封装（Bank2 专用）
myCode/Boot/iap_meta.c/.h         元数据主备记录
myCode/Boot/iap_protocol.c/.h     帧解析状态机 + CRC16/CRC32
myCode/Boot/boot.c/.h             启动决策与跳转
tools/iap_host.py                 PC 侧升级工具（复用现有 serial_echo_test.py 风格）
```

- Boot 体积预算：HAL + UART + Flash + 协议约 24–32 KB，128 KB 扇区余量充足。
- App 侧若需主动触发升级（`SET_ACTIVE`/请求进 Boot），可在 RAM 固定地址约定一个函数指针，或写元数据 `flags` 后软复位。

---

## 8. 时间预算（512 KB 镜像）

| 阶段 | 典型 | 最坏 | 依据 |
|---|---|---|---|
| 传输 512 帧 × 1034 B | 12.5 s | 13.5 s | 460800，停止等待 |
| 擦除 4 × 128 KB | 4 s | 8 s | 1 s / 2 s 每扇区 |
| 编程 16384 × 32 B | 1.6 s | 3.3 s | 100 / 200 µs 每字 |
| 回读 + CRC32 | < 0.1 s | < 0.1 s | 512 KB @480 MHz 查表法 |
| **合计** | **≈ 18 s** | **≈ 25 s** | |

提升空间：USART1 时钟源为 PLL2，改 921600 可将传输压到约 6.5 s（CH340 支持），但会牺牲链路裕量；建议 v1 保持 460800，功能稳定后再评估。

---

## 9. 风险清单与对策

| 风险 | 后果 | 对策 |
|---|---|---|
| 在运行 Bank 内擦写 | 串口中断被停，数据丢包、帧错位 | 严格限定 Boot 在 Bank1、写 Bank2 |
| 擦除 4 s 内被看门狗复位 | 半写镜像 | 元数据 `valid` 位最后写；IWDG 周期 ≥ 5 s 且扇区间喂狗 |
| 升级中掉电 | 新槽不完整 | 活动槽始终不擦；下次上电读元数据仍指向旧槽 |
| 未清 Flash 错误标志 | 后续编程全部失败 | 每次擦写前清 `FLASH_FLAG_ALL_ERRORS_BANK2` |
| 未清 D-Cache | 写入内容错乱/ECC 报错 | 编程前 Clean，回读前 Invalidate |
| 尾包非 32 B 倍数 | 最后一字编程失败 | 补 `0xFF` 至 32 B 整数倍 |
| 跳转后 HardFault | 设备"假死" | 关中断/停 SysTick/清挂起/VTOR/DSB+ISB 全套 |
| 误用 `FLASH_SECTOR_8` | 断言失败或擦错扇区 | H743 用 `FLASH_SECTOR_0..7` + `Banks` |
| 误写选项字节 | 变砖 | v1 不操作 OB；如需，先在 DAPLink 下确认可恢复 |
| 帧解析越界 | 缓冲溢出 | 严格校验 `LEN ≤ 1024`，环形缓冲扩至 2 KB |

---

## 10. 测试计划

| 类别 | 用例 | 判据 |
|---|---|---|
| 单元 | 32 B 对齐写入/回读、扇区擦除后全 `0xFF`、CRC32 标准向量 | 逐字节一致 |
| 协议 | 正常帧、超长 `LEN`、CRC 错、SEQ 重复、半帧中断 | 错误帧被丢弃并回 NAK，不越界 |
| 功能 | A→B 升级、B→A 升级、重复升级同一槽 | 每次跳转后 App 正常运行 |
| 掉电 | 擦除中断电、传输 50 % 断电、写元数据中断电 | 上电后仍能从旧槽启动 |
| 联机 | `READ` 回读比对、`INFO` 字段正确 | 与 PC 侧记录一致 |
| 压力 | 连续 50 次升级 | 无失败、无寿命告警 |
| 性能 | 记录每阶段耗时 | 与第 8 节预算偏差 < 20 % |

---

## 11. 实施顺序（建议）

1. **阶段 1：Boot 骨架**（不涉及协议）：固定分区宏 + 元数据空实现 + 直接跳转 `0x08100000`，先把一个手动烧录到 Bank2 的 App 跳起来。
2. **阶段 2：Flash 驱动**：`iap_erase_slot` / `iap_write` / 回读校验，用 PC 脚本灌一个固定镜像验证 CRC。
3. **阶段 3：协议层**：帧收发 + PING/INFO/BEGIN/DATA/END，PC 侧 `iap_host.py` 同步实现。
4. **阶段 4：元数据与 A/B**：主备记录、活动槽切换、掉电恢复验证。
5. **阶段 5：健壮性**：看门狗、超时重传、异常帧、连续升级压力测试。
6. **阶段 6（可选）**：trial 启动 + App 确认回滚；再评估是否引入 Bank 交换（方案 C）。

每个阶段完成即按项目约定提交 Git。

---

## 12. 参考资料

- ST 培训资料 `STM32H7-Memory-Flash (FLASH)`：双 Bank、扇区交换、保护特性。
- ST DS12110 Rev10 表 53：Flash 编程/擦除时间与并行度（x64：t_prog 100 µs、t_erase 128 KB 1 s）。
- ST AN4767 `On-the-fly firmware update for dual-bank STM32 microcontrollers`：SWAP_BANK、VTOR 512 B 对齐、"不可修改代码"约束。
- ST 中文社区《STM32H7 内部 Flash 应用之模拟 EEPROM》：32 B 对齐、`HAL_FLASH_Program` 固定 32 B、同 Bank 停止执行。
- 本工程 `Drivers/CMSIS/Device/ST/STM32H7xx/Include/stm32h743xx.h`：`FLASH_SECTOR_TOTAL=8`、`FLASH_BANK2_BASE=0x08100000`。
- 本工程 `Drivers/STM32H7xx_HAL_Driver/Src/stm32h7xx_hal_flash_ex.c`：`FLASH_Erase_Sector()` 将扇区号写入所选 Bank 的 CR 寄存器。
