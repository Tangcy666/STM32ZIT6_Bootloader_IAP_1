# STM32H743 IAP Bootloader 设计规划

> 目标：Bootloader 独占扇区 0，其余 15 个扇区全部给 App；串口 USART1 / 460800-8-N-1（DAPLink 板载 CH340 → COM3）；RAM 分块缓冲后按镜像长度决定擦除扇区数。
> 版本：v0.5（2026-12-05，端到端联调通过；记录两处必须修正的实现坑位）

---

## 0. 结论摘要

| 决策项 | 采用方案 |
|---|---|
| Boot 分区 | Bank1 扇区 0，`0x08000000–0x0801FFFF`，128 KB |
| App 分区 | `0x08020000–0x081FFFFF`，**15 个扇区 / 1920 KB** |
| 升级方式 | 单槽原地升级：擦除目标扇区 → 分块写入 → 最后写镜像头 → 校验 → 跳转 |
| 缓冲 | **8 KB DMA 循环接收暂存 + 128 KB 编程块**（均位于 AXI SRAM，32 B 对齐） |
| 擦除策略 | `sectors = ceil(len / 128KB)`，下限 1、上限 15，逐扇区擦除 |
| 校验 | 逐帧 CRC16 + 整包 CRC32（镜像头最后写入，作为"有效"标志） |
| 回滚 | 无（单槽设计）；掉电中断后由 Boot 等待重新下载 |
| 选项字节 | 不修改（不用 SWAP_BANK / BOOT_ADD） |

---

## 1. 已核实的硬件与 HAL 约束

| 项目 | 事实 | 影响 |
|---|---|---|
| Flash | 2 MB，2 个独立 Bank，各 8 扇区 × 128 KB | Boot 在 Bank1 扇区 0；App 跨越 Bank1 后 7 扇区 + Bank2 全部 8 扇区 |
| 最小擦除单元 | **128 KB（扇区）** | 改 32 B 也要擦 128 KB；`FLASH_SECTOR_SIZE = 0x00020000` |
| 编程单元 | 32 B（Flash Word，256 bit + 10 bit ECC） | 地址与长度须 32 B 对齐 |
| 同 Bank 擦写 | 擦写期间该 Bank 的读取被阻塞 → CPU 与 ISR **停摆**，操作完成后自动恢复（非复位） | 停摆期间串口字节会丢（RX 仅 1 字节暂存，FIFO 已关闭） |
| 异 Bank 擦写 | 不影响另一 Bank 取指 | 写 Bank2 段时无停摆 |
| 擦除时间 | 128 KB：1 s 典型 / 2 s 最大（并行度 x64） | 停摆最长 2 s/扇区，ACK 超时必须大于此值 |
| 编程时间 | 32 B：100 µs 典型 / 200 µs 最大 | **128 KB 块（4096 字）≈ 409.6 ms 停摆，最坏 819 ms** |
| 扇区编号（HAL） | 每 Bank 内部 0–7，Bank 由 `Banks` 字段选 | Bank2 首扇区 = `FLASH_SECTOR_0 + FLASH_BANK_2` |
| VTOR | 偏移须 512 B 整数倍 | App 基址 `0x08020000` 满足 |
| 擦写寿命 | 10 k 次/扇区 | 单槽方案每次升级都消耗目标扇区寿命 |

来源：DS12110 Rev10 表 53、ST 培训资料、AN4767、ST 社区 "Bus stall when writing/erasing flash on STM32H7"、本地 `stm32h743xx.h`（`FLASH_SECTOR_SIZE=0x20000`）、`stm32h7xx_hal_flash_ex.c`（`FLASH_Erase_Sector`）。

---

## 2. 分区表

```
0x08000000 ┌──────────────────────────┐ sector 0     Bootloader (128 KB)
0x08020000 ├──────────────────────────┤ sector 1  ┐
           │                          │           │
           │        App 镜像区         │ sector 1–7│ 896 KB  (Bank1)
           │  0x08020000–0x081FFFFF   │           │
           │  15 扇区 / 1920 KB       ├───────────┤
           │                          │ sector 0–7│ 1024 KB (Bank2)
0x08200000 └──────────────────────────┘
```

- App 链接基址 `APP_BASE = 0x08020000`，`VECT_TAB_OFFSET = 0x00020000`。
- 最大镜像 `APP_MAX_SIZE = 15 × 131072 = 1 966 080 B`（1 920 KB）。
- 当前点灯 + 串口固件 46.8 KB → 只需擦 **1 个扇区**。

### 镜像头（兼作"有效"标志）

放在 `APP_BASE + 0x400 = 0x08020400`，占 32 B（一个 Flash Word）：

| 偏移 | 字段 | 说明 |
|---|---|---|
| 0x00 | `magic` | `0x50414D49`（"IMAP"） |
| 0x04 | `img_len` | 镜像长度（字节） |
| 0x08 | `img_crc32` | 整包 CRC32 |
| 0x0C | `version` | 固件版本 |
| 0x10 | `hdr_crc` | 本头结构 CRC32 |
| 0x14 | 保留 | 填 `0xFF` |

- **最后写入**：整个镜像编程完毕并通过 CRC 校验后才写这 32 B。掉电导致头缺失 → Boot 判定无有效镜像 → 留在 Boot 等下载。
- 头位于 `+0x400` 而非 `+0x200`：H743 向量表最多 (16+150)×4 = 664 B，`+0x200`（512 B）会与向量表重叠。
- App 工程须在该地址预留 32 B，避免被 `.text` 占用：

```c
__attribute__((used, section(".ARM.__at_0x08020400")))
const uint8_t boot_hdr_reserved[32] = {0};
```

- CRC 计算约定：PC 工具与 MCU 均把 `0x08020400–0x0802041F` 视为 `0xFF` 参与整包 CRC，保证两侧一致。

---

## 3. 升级流程

```
IDLE ──BEGIN{len,crc32}──► ERASING(ceil(len/128K) 扇区) ──READY──► RECEIVING
                                                                    │ 每 128 帧(128 KB) 落盘一次
                                                                    ▼
      DONE ◄──校验通过── VERIFYING ◄──END{crc32}── 写镜像头(32 B，最后写)
        │
        └──► RESET / 跳转 App
```

1. `BEGIN`：校验 `len ≤ APP_MAX_SIZE`，计算扇区数，逐扇区擦除并在扇区之间喂狗，完成后回 `READY`。
2. `DATA`：1024 B/帧写入 **128 KB RAM 缓冲**（一扇区一块）；缓冲满 → 整扇区按 32 B Flash Word 编程 → ACK。
3. `END`：回读全镜像计算 CRC32 比对；通过后写镜像头；再 `RESET`。
4. 任一步失败 → 回 `ERROR`，镜像头保持无效，设备仍停在 Boot。

### 停摆窗口与协议配合（本方案的关键）

| 阶段 | 停摆时长 | 主机行为 |
|---|---|---|
| 擦除 1 扇区 | 1–2 s | 收到 ACK 后等待 `READY`，超时 ≥ 3 s/扇区 |
| 写入 128 KB（整扇区） | ~410–820 ms | 停止等待 ACK，期间不发数据 |
| 写 Bank2 段 | 无停摆，但 HAL 调用仍阻塞 410 ms | 同上，协议不变 |

要求：**窗口必须为 1（严格停止等待）**。一旦上位机流水发送，停摆期间的字节必然丢失。
另外，128 KB 块的 ACK 延迟达 410 ms，`DATA` 的 ACK 超时须从 300 ms 放宽到 **1.5 s**，且主机侧不能把"慢 ACK"误判为失败而重传（重传整扇区要先重新擦除，代价 1 s + 2.9 s）。

---

## 4. 串口协议

### 4.1 帧格式

| 字段 | 长度 | 说明 |
|---|---|---|
| 帧头 | 2 B | `0xAA 0x55` |
| SEQ | 2 B | 小端，帧序号 |
| CMD | 1 B | 命令字，应答最高位置 1 |
| LEN | 2 B | 负载长度 0–1024 |
| PAYLOAD | LEN B | 数据 |
| CRC16 | 2 B | CRC16-CCITT-FALSE，覆盖 SEQ..PAYLOAD |

### 4.2 命令

| CMD | 名称 | 请求 | 应答 |
|---|---|---|---|
| 0x01 | PING | — | Boot 版本、芯片 ID |
| 0x02 | INFO | — | APP_BASE、最大镜像长度、当前镜像长度/CRC/版本 |
| 0x10 | BEGIN | len(4) + crc32(4) | ACK → 擦除 → READY |
| 0x11 | DATA | offset(4) + data(≤1024) | ACK（每帧；落盘按 128 KB 批量） |
| 0x12 | END | crc32(4) | ACK / 校验失败 |
| 0x13 | ABORT | — | 清状态，镜像头保持无效 |
| 0x20 | READ | addr(4) + len(2) | 回读数据（联机校验） |
| 0x30 | REBOOT | — | 无应答，复位 |
| 0x40 | ENTER_BOOT | — | 由 **App 侧**监听：写请求标志后软复位，BL 驻留升级模式 |

### 4.3 时序

| 参数 | 值 |
|---|---|
| 单帧负载 | 1024 B（帧总长 1034 B） |
| ACK 超时 | **1.5 s**（普通帧，覆盖 128 KB 块编程 410–820 ms）/ 5 s（BEGIN 后） |
| 重传 | 3 次 |
| 窗口 | 1（严格停止等待） |
| 有效吞吐 | 40–44 KB/s |

---

## 5. Flash 驱动要点

```c
#define APP_BASE        0x08020000U
#define APP_MAX_SECTORS 15U
#define FLASH_SECTOR_SZ 0x00020000U
#define STAGE_SIZE      8192U        /* 8 KB：DMA1_Stream1 循环接收暂存 */
#define BLOCK_SIZE      131072U      /* 128 KB：编程块，与擦除扇区等大 */

static uint8_t stage_buf[STAGE_SIZE] __attribute__((aligned(32)));   /* DMA 目标 */
static uint8_t block_buf[BLOCK_SIZE] __attribute__((aligned(32)));   /* 编程源 */

/* 按镜像长度决定擦除扇区数：1..15 */
uint32_t iap_sectors_for(uint32_t len)
{
    uint32_t n = (len + FLASH_SECTOR_SZ - 1U) / FLASH_SECTOR_SZ;
    if (n == 0U) n = 1U;
    if (n > APP_MAX_SECTORS) n = APP_MAX_SECTORS;
    return n;
}

/* 逐扇区擦除；全局扇区号 0..14（0..6 → Bank1 扇区 1..7，7..14 → Bank2 扇区 0..7） */
bool iap_erase(uint32_t first_global, uint32_t count)
{
    HAL_FLASH_Unlock();
    __HAL_FLASH_CLEAR_FLAG(FLASH_FLAG_ALL_ERRORS_BANK1 | FLASH_FLAG_ALL_ERRORS_BANK2);

    for (uint32_t i = 0U; i < count; i++) {
        uint32_t g    = first_global + i;
        uint32_t bank = (g < 7U) ? FLASH_BANK_1 : FLASH_BANK_2;
        uint32_t sec  = (g < 7U) ? (g + 1U) : (g - 7U);

        FLASH_EraseInitTypeDef er = {0};
        uint32_t err = 0;
        er.TypeErase    = FLASH_TYPEERASE_SECTORS;
        er.Banks        = bank;
        er.Sector       = sec;
        er.NbSectors    = 1U;
        er.VoltageRange = FLASH_VOLTAGE_RANGE_3;

        if (HAL_FLASHEx_Erase(&er, &err) != HAL_OK) { HAL_FLASH_Lock(); return false; }
        iap_wdg_feed();          /* 每扇区之间喂狗，避免 2 s 擦除期间触发复位 */
    }
    HAL_FLASH_Lock();
    return true;
}

/* 128 KB 块写（一整扇区）：32 B 对齐 */
bool iap_write_block(uint32_t addr, const uint8_t *data, uint32_t len)
{
    HAL_FLASH_Unlock();
    for (uint32_t i = 0U; i < len; i += 32U) {
        memcpy(fw_word, data + i, 32U);
        SCB_CleanDCache_by_Addr((uint32_t *)fw_word, 32);
        if (HAL_FLASH_Program(FLASH_TYPEPROGRAM_FLASHWORD, addr + i, (uint32_t)fw_word) != HAL_OK) {
            HAL_FLASH_Lock();
            return false;
        }
    }
    HAL_FLASH_Lock();
    SCB_InvalidateICache();
    return true;
}
```

要点：

1. 扇区号按 **Bank 内部 0–7** 编号，全局序号需自行映射（见 `iap_erase`）。
2. 128 KB 块 = 4096 个 Flash Word ≈ 409.6 ms 编程时间（最坏 819 ms）。块与扇区等大后，逻辑变为"擦一个扇区 → 收满 128 帧 → 整扇区编程 → ACK"，一块恰好对应一个扇区，重传与校验的粒度也落在扇区上。
3. RAM 占用：`blk_buf` 128 KB 放在 AXI SRAM（0x24000000，共 512 KB，当前 RW/ZI 仅约 14 KB）；不要放 DTCM（128 KB 会被占满，且 DMA 不可访问）。
4. 每块编程完成后可对 128 KB 做一次回读 CRC32（约 2–3 ms），在扇区粒度上立刻发现坏块，避免整个镜像传完才报错。
5. 缓存：编程时 `HAL_FLASH_Program` 由 CPU 逐字写 Flash（`*dest = *src` 循环 8 次），CPU 读自身缓存天然一致，Clean 属防御性动作；但**接收改为 DMA 之后，从 `stage_buf` 拷到 `block_buf` 之前必须先 `SCB_InvalidateDCache_by_Addr()`**，否则读到缓存中的旧数据。回读校验前同样必须 Invalidate。
6. 每次擦/写前清两个 Bank 的错误标志，避免一次失败连锁失败。
7. 尾包不足 32 B 补 `0xFF`。

---

## 6. 跳转要点

```c
void boot_jump_to_app(void)
{
    const uint32_t base = APP_BASE;
    uint32_t sp = *(volatile uint32_t *)base;
    uint32_t rv = *(volatile uint32_t *)(base + 4U);

    if ((sp < 0x20000000U) || (sp > 0x24080000U)) return;     /* 栈顶须在 RAM */
    if ((rv < APP_BASE) || (rv > 0x08200000U))      return;    /* 复位向量须在 App 区 */
    if ((rv & 1U) == 0U)                             return;    /* Thumb 位 */

    __disable_irq();
    for (uint32_t i = 0U; i < 8U; i++) { NVIC->ICER[i] = 0xFFFFFFFFU; NVIC->ICPR[i] = 0xFFFFFFFFU; }
    SysTick->CTRL = 0U;

    HAL_UART_DeInit(&huart1);
    HAL_DMA_DeInit(&hdma_usart1_tx);

    SCB_CleanInvalidateDCache();
    SCB_InvalidateICache();

    SCB->VTOR = base;                 /* 512 B 对齐 */
    __DSB(); __ISB();

    __set_MSP(sp);
    __DSB(); __ISB();
    ((void (*)(void))rv)();
}
```

顺序：关中断 → 停 SysTick → 关外设 → 清 Cache → 设 VTOR → 设 MSP → 跳 `Reset_Handler`。

---

## 7. 工程组织（已落地）

采用两个独立 CubeMX 工程、共用同一套 `Drivers/`：

| 工程 | 目录 / 工程文件 | IROM 起始 | IROM 大小 | `VECT_TAB_OFFSET` |
|---|---|---|---|---|
| Boot | `BL/` → `BL/MDK-ARM/BL.uvprojx`（Target `BL`） | 0x08000000 | 0x20000 | 0x00000000 |
| App | 仓库根 `Test.ioc` → `MDK-ARM/Test.uvprojx`（待改） | 0x08020000 | 0x1E0000 | 0x00020000 |

Boot 侧已完成（`BL/myCode/Boot/`）：

| 文件 | 职责 |
|---|---|
| `iap_flash.c/.h` | 全局扇区号 0–14 映射到 Bank1 扇区 1–7 / Bank2 扇区 0–7，擦除与 32 B 编程 |
| `iap_image.c/.h` | 32 B 镜像头（`0x08020400`）、整包 CRC32 回读校验 |
| `iap_uart.c/.h` | USART1 RX 由 `DMA1_Stream1` 循环写入 8 KB 暂存，主循环轮询 NDTR；TX 阻塞发送 |
| `iap_protocol.c/.h` | 0xAA55 帧解析状态机、命令派发、128 KB 块落盘与"先落盘再 ACK"时序 |
| `iap_crc.c/.h` | CRC16-CCITT-FALSE 与 CRC32 |
| `boot.c/.h` | 镜像合法性检查、关中断/清 Cache/改 VTOR/跳 Reset_Handler |

- 构建命令：`UV4.exe -b BL\MDK-ARM\BL.uvprojx -t BL -j0 -o E:\keil_dbg\build_bl.txt`
- 当前体积：Code 47.9 KB，RAM 149.6 KB（128 KB 编程块 + 8 KB 暂存 + 栈/堆），全部位于 AXI SRAM。
- Boot 镜像占据 `0x08000000–0x0800BEBF`，128 KB 扇区内余量充足。
- **App 工程注入要求**：`0x08020400` 处预留 32 B 且内容为 `0xFF`（不能是 `0x00`，Flash 只能 1→0，否则镜像头无法在烧写后再写入）：

```c
__attribute__((used, section(".ARM.__at_0x08020400")))
const uint8_t boot_hdr_reserved[32] = {
    0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,
    0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,
    0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,
    0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF,0xFF
};
```

- App 侧 `VECT_TAB_OFFSET` 设为 `0x00020000`（`system_stm32h7xx.c` 已支持宏覆盖）。

---

## 8. 时间预算

| 镜像大小 | 擦除扇区 | 编程块数 | 擦除 | 传输 | 编程 | 合计（典型） |
|---|---|---|---|---|---|---|
| 46.8 KB（当前） | 1 | 1（不满块） | 1 s | 1.1 s | 0.15 s | **≈ 2.3 s** |
| 512 KB | 4 | 4 | 4 s | 12.5 s | 1.6 s | ≈ 18 s |
| 1920 KB（最大） | 15 | 15 | 15 s | 45 s | 6.1 s | ≈ 66 s |

（擦除按 1 s/扇区典型、编程按 100 µs/字、传输按 42 KB/s 估算；最坏情况擦除翻倍。）

每 128 KB 块的实际耗时 ≈ 传输 2.87 s + 编程 0.41 s ≈ 3.3 s，其中编程的 410 ms 为整机停摆且 ACK 延迟——编程总时间是固定的，块大小只影响"停摆是分成 32 次小块还是 1 次大块"，对总时长影响 < 1%。

---

## 9. 风险与对策

| 风险 | 后果 | 对策 |
|---|---|---|
| 单槽升级中掉电 | 旧 App 已被擦，新 App 不完整 | 镜像头最后写；Boot 判定无效后停留等下载，Boot 永不擦除 → 不会变砖 |
| 停摆期间主机仍发送 | 丢字节、帧错位 | 协议强制 window=1，BEGIN 后必须等 READY |
| 擦除慢于 ACK 超时 | 主机误判失败并重发 BEGIN | BEGIN→READY 超时 ≥ 3 s/扇区 |
| 停摆导致 SysTick 计数丢失 | 超时判断偏短 | 超时按"停摆上限"取值，不依赖精确计时 |
| 看门狗在 2 s 擦除中复位 | 半擦状态 | IWDG ≥ 5 s，逐扇区喂狗 |
| 镜像头与向量表重叠 | 跳转后 HardFault | 头固定在 +0x400，App 预留 32 B |
| 未清 D-Cache / 未失效缓存 | 回读校验误判、编程内容错乱（DMA 场景） | 回读前 Invalidate；改用 DMA 接收后编程前必须 Clean |
| 块级编程失败 | 需重传整个 128 KB 块（先重新擦除，1 s + 2.9 s） | 每块编程后立即回读 CRC32，尽早暴露；失败即回 ERROR 让上位机整块重发 |
| 主机把 410 ms ACK 当超时 | 重复发送导致帧错位 | DATA 的 ACK 超时设 1.5 s，重传前必须与 MCU 的期望 offset 对齐 |
| 误用 `FLASH_SECTOR_8` | 断言失败/擦错扇区 | H743 用 0–7 + `Banks` |
| 反复升级同一扇区 | 寿命消耗（10 k） | 记录升级次数，接近上限告警 |

---

## 10. 测试计划

| 类别 | 用例 | 判据 |
|---|---|---|
| 单元 | 32 B 对齐写读、128 KB 整块写、扇区擦除后全 `0xFF` | 逐字节一致 |
| 扇区映射 | 46.8 KB → 1 扇区；300 KB → 3 扇区；1920 KB → 15 扇区 | 擦除数量与地址正确 |
| 协议 | 正常帧、超长 LEN、CRC 错、SEQ 重复、半帧中断 | 错误帧丢弃并 NAK，不越界 |
| 功能 | 升级后跳转运行；再次升级覆盖 | App 正常运行，版本号更新 |
| 掉电 | 擦除中、传输 50 %、写头前后断电 | 上电停留 Boot，可重新下载 |
| 联机 | `READ` 回读比对、`INFO` 字段 | 与 PC 记录一致 |
| 压力 | 连续 20 次升级 | 无失败 |

---

## 11. 实施顺序

1. **阶段 1 ✅**：`BL/` 工程已建立（CubeMX 生成，IROM 0x08000000/128 KB），跳转链路已实现；App 侧链接地址待改。
2. **阶段 2 ✅**：`iap_flash` 擦写 + 扇区映射已实现，待上板用 PC 脚本灌固定镜像回读比对。
3. **阶段 3 进行中**：协议层骨架已实现（PING/INFO/BEGIN/DATA/END/READ/REBOOT），待编写 `tools/iap_host.py` 联调。
4. **阶段 4**：掉电恢复与失败重传的实测。
5. **阶段 5**：看门狗、超时、压力测试。
6. **阶段 6（可选）**：评估是否需要 A/B 双槽（跨 Bank）以获得回滚能力。

每阶段通过后按项目约定提交 Git。

---

## 12. 参考资料

- DS12110 Rev10 表 53：Flash 编程/擦除时间（x64：32 B 编程 100 µs、128 KB 擦除 1 s）。
- ST 培训资料 `STM32H7-Memory-Flash (FLASH)`：双 Bank 独立、扇区交换、保护特性。
- ST 社区 "Bus stall when writing/erasing flash on STM32H7"：同 Bank 擦写导致总线停摆，运行代码触及 Flash 即停。
- ST 中文社区《STM32H7 内部 Flash 应用之模拟 EEPROM》：32 B 对齐、同 Bank 停止执行含 ISR。
- AN4767：VTOR 512 B 对齐约束。
- 本地 `stm32h743xx.h`：`FLASH_SECTOR_SIZE=0x00020000`、`FLASH_SECTOR_TOTAL=8`、`FLASH_BANK2_BASE=0x08100000`。
- 本地 `stm32h7xx_hal_flash_ex.c`：`FLASH_Erase_Sector()` 按所选 Bank 写 CR1/CR2 的 SNB。

---

## 13. 实测记录（2026-12-05，DAPLink + COM3 @460800）

| 项 | 结果 |
|---|---|
| `PING` | `BL version 1.0 tag=BL` |
| `INFO` | base=0x08020000 / max=0x001E0000 / len=0 / valid=0（未下载时） |
| IAP 下载 45640 B | 擦除 1 扇区 1.0 s；传输 1.9 s；校验+写头 0.2 s；**合计 3.1 s** |
| 下载后跳转 | 复位后 App 输出 `[APP] running at 0x08020000` |
| App 回显 | 发送 `IAP-OK\r\n` 原样返回 |
| BL 镜像 | Code 49.0 KB，位于 0x08000000–0x0800BF…，未触及 App 区 |

### 坑位 1：跳转必须用内联汇编（否则 `BLX 0` → INVSTATE 硬故障）

写成 C 语句 `__set_MSP(sp); ((void(*)(void))rv)();` 时，AC6 会在 `MSR MSP` **之后**仍用 `[sp,#4]` 读取局部变量 `rv`；此时 SP 已切到 App 栈，取到未初始化内存（实测为 0），结果 `BLX 0`：

```
CFSR = 0x00020000 (INVSTATE)   HFSR = 0x40000000 (FORCED)   stacked PC = 0
```

正确做法（BL/myCode/Boot/boot.c）：

```c
__ASM volatile("msr msp, %0 \n dsb \n isb \n cpsie i \n bx %1 \n" : : "r"(sp), "r"(rv));
```

### 坑位 2：App 必须自带 VTOR 设置

`system_stm32h7xx.c` 里 `SCB->VTOR` 的赋值被 `#if defined(USER_VECT_TAB_ADDRESS)` 包裹，而该宏在 CubeMX 生成文件中默认是注释状态。因此 App 工程必须在编译宏中显式加上：

```
VECT_TAB_OFFSET=0x00020000,USER_VECT_TAB_ADDRESS
```

否则 App 完全依赖 BL 事先写好的 VTOR，一旦用调试器直接启动 App 就会跑错向量表。

### 坑位 3：接收实现由 DMA 回退为中断

初版用 `DMA1_Stream1` 循环接收 8 KB，在此 DAPLink 板载 CH340 环境下未能验证通过（启动窗口内对 PING 无应答，且 `CR3.DMAR` 实测为 0、`NDTR` 为 0，说明流未真正启动）。为优先保证链路可用，改为 **RXNE 中断 + 8 KB 环形缓冲**，对外接口不变：

```c
#define IAP_RX_RING_SIZE 8192U   /* 2 的幂 */
/* HAL_UART_RxCpltCallback 中入环 + 重新挂接单字节接收 */
```

8 KB 接收块与 128 KB 编程块的结构保持不变；若后续确认 DMA 可用，仅需替换 `iap_uart.c` 实现。

### 坑位 4：进入升级模式的时间窗

窗口 `BOOT_WINDOW_MS = 800`，主机必须在**复位后 800 ms 内**发出合法帧才能驻留 Boot。实测做法：上位机先占住串口并以 20 ms 间隔连发 `PING`，再触发复位（例如下载器烧录 BL 或 `AIRCR.SYSRESETREQ`），捕获窗口只需约 30 ms。

---

## 14. App 运行中进入升级模式（已实现并验证）

### 机制

```
上位机 --CMD 0x40--> App 监听器 --写标志--> DTCM --NVIC_SystemReset--> BL 读标志 --> 驻留 IAP
```

| 角色 | 位置 | 行为 |
|---|---|---|
| 标志地址 | `0x2001FFF0`（DTCM 顶部 4 B） | TCM 不经过 Cache，且软复位后内容保留 |
| 魔数 | `0xB00710AD` | 与 `BOOT_REQ_MAGIC` 一致 |
| App | `myCode/Software/iap_app_port.c` | 在回显路径上顺带解析帧，命中 `0x40` 则写标志、`HAL_Delay(10)`、`NVIC_SystemReset()` |
| BL | `BL/Core/Src/main.c` | 启动时读取标志，命中则清零并置 `stay_in_boot = 1`，跳过 800 ms 窗口与跳转 |

App 侧只解析"无负载 + `CMD=0x40` + CRC16 正确"的帧，其余字节忽略，不影响既有回显功能。

### 为什么用 DTCM 而不是普通 RAM

首版把标志放在 AXI SRAM `0x2407FFF0`，用调试器写入后 BL 读不到：AXI SRAM 是 cacheable，调试器经 AHB-AP 写入只更新了 SRAM，D-Cache 里仍是旧值，BL 走缓存读到 0。改到 DTCM（`0x2001FFF0`）后即稳定生效——TCM 不参与 Cache，且同样跨软复位保留。

### 验证记录

| 步骤 | 结果 |
|---|---|
| App 运行中发送 `CMD 0x40` | 立即软复位 |
| BL 启动读标志 | 驻留升级模式（不再跳 App） |
| `PING` | `BL version 1.0 tag=BL` |
| `REBOOT` 后 | App 恢复运行（回显 `BACK-TO-APP` 正常） |

### 上位机命令

```bash
python tools/iap_host.py --port COM3 enter-boot
```

---

## 15. LED 状态指示（BL 模式）

| 状态 | 显示 | 触发点 |
|---|---|---|
| 等待命令 | 100 ms 翻转，约 5 Hz 快闪 | 上电窗口、空闲待机、升级完成后 |
| 接收数据 | 250 ms 翻转，约 2 Hz | `BEGIN` 擦除完成后的 `DATA` 阶段 |
| 擦除 / 编程 / 校验 | **常亮** | `BEGIN` 擦除、整块编程、`END` 尾块+CRC+写头 |
| 故障 | 亮 100 ms、灭 900 ms（每秒短促一闪） | Flash 擦写失败、整包 CRC 不匹配、写头失败 |

实现要点：

- `BL/myCode/Boot/boot_led.c` 用主循环轮询驱动，非阻塞；
- 擦除/编程是阻塞调用，**期间主循环停摆**，所以这两种状态用"常亮"，而不是靠闪烁表达；
- 状态切换在 `iap_protocol.c` 的 `BEGIN` / `DATA` 落盘 / `END` 处完成，成功回到 `WAIT`，失败进入 `ERROR`；
- App 侧仍保持 500 ms 慢闪，据此可区分"快闪=BL"与"慢闪=App"。

一次 46 KB 升级的典型观感：5 Hz → 常亮约 1 s（擦除）→ 2 Hz 约 3 s（传输）→ 常亮约 0.3 s（校验写头）→ 5 Hz。

---

## 16. 分尺寸实测（2026-12-05，460800-8-N-1）

| 镜像 | 擦除扇区 | 擦除 | 传输 | 校验+写头 | 合计 | 传输速率 |
|---|---|---|---|---|---|---|
| 46 352 B（真实 App） | 1 | 1.0 s | 1.1 s | 0.2 s | **2.3 s** | 41 KB/s |
| 64 KB | 1 | 0.97 s | 1.59 s | 0.25 s | **2.81 s** | 40.2 KB/s |
| 128 KB（整块边界） | 1 | 0.96 s | 3.64 s | 0.05 s | **4.65 s** | 35.2 KB/s |
| 132 KB（跨扇区） | 2 | 1.94 s | 3.74 s | 0.06 s | **5.74 s** | 35.3 KB/s |
| 512 KB | 4 | 3.89 s | 14.47 s | 0.18 s | **18.54 s** | 35.4 KB/s |

### 上位机侧的 3 倍差异（重要）

首版 `iap_host.py` 用 `ser.read(256)` 读应答，pyserial 会等到满 256 字节或超时才返回；ACK 只有 10 字节，于是**每帧白等一个 50 ms 超时**，实测仅 14 KB/s（512 KB 需 37.8 s）。改为按 `in_waiting` 读取后：

| 版本 | 64 KB 传输 | 512 KB 传输 | 速率 |
|---|---|---|---|
| `read(256)` + timeout 50 ms | 4.54 s | 37.78 s | 14 KB/s |
| 按 `in_waiting` 读取 + timeout 5 ms | 1.59 s | 14.47 s | 40 / 35 KB/s |

结论：**固件侧无瓶颈**，链路速率由主机读取方式与"停止等待 + 每帧 ACK"共同决定；512 KB 的 14.47 s 与理论值 12.5 s 的差额，即 4 次 128 KB 块编程的 4 × 0.41 s。


### 边界行为说明

- **128 KB（恰好一块/一扇区）**：第 128 帧触发整块编程（约 0.41 s，已计入"传输"列），`END` 时 `block_len = 0`，无需写尾块，因此"校验+写头"仅 0.05 s。
- **132 KB（跨扇区）**：擦除 2 个扇区（1.94 s ≈ 0.97 s × 2，严格线性）；传输阶段含 1 次整块编程，`END` 时再写 4 KB 尾块（128 字 ≈ 12.8 ms），故"校验+写头"为 0.06 s。
- 两例速率均为 35.2/35.3 KB/s，说明跨扇区边界未引入额外开销，仅擦除时间随扇区数线性增长。

### 测试注意

- 基准测试会写入合成镜像（内容为伪随机），测试后必须重新下载真实 App；
- 中途中断会留下"已擦除但镜像头未写"的状态，设备会驻留 BL 等待重新下载（不会变砖）。

---

## 17. 与 DAPLink（Keil 下载）对比

同一块板、同一根 DAPLink 克隆（jixin.pro CMSIS-DAP），Keil 默认下载设置：

| 镜像 | 串口 IAP | Keil 下载 | 差异 |
|---|---|---|---|
| 46 352 B（App） | **2.1–2.3 s**（41 KB/s） | 7.5 s | IAP 快约 3 倍 |
| 524 288 B（512 KB） | **18.5 s**（36 KB/s） | **≈ 49 s**（手动实测，约 10.7 KB/s） | IAP 快约 2.6 倍 |
| 固定开销 | ≈ 0.2 s（校验+写头） | ≈ 3–6 s（UV4 启动 2.9 s + 连接/复位） | — |

### 为什么 IAP 反而更快

- Keil 侧 SWD 时钟为默认值（克隆件通常被限制在 1 MHz 量级），且默认开启 **Verify**，512 KB 需要"编程 + 逐字节回读比对"两遍；
- 串口 460800 在 1024 B/帧、停止等待 + 每帧 ACK 的协议下可达 36–41 KB/s，已接近波特率上限（理论 46 KB/s）；
- IAP 的校验是**整包 CRC32**（一次遍历），比 SWD 的逐字节 verify 便宜得多。

### 使用建议

| 场景 | 推荐 |
|---|---|
| 量产后现场升级 | 串口 IAP（无需拆机、无需调试器、免维护窗口约 20 s/512 KB） |
| Boot 损坏、首次烧录、调试 | Keil + DAPLink（唯一能写入 `0x08000000` 的手段） |
| 想提高 SWD 速度 | `Debug → Settings → Max Clock` 提到 4–10 MHz，并关闭 Verify；预计可降到 5–8 s 量级 |

### 附：CLI 方式的可靠性

用 `UV4.exe -f` 批量测时遇到两类问题，记录备查：

1. `Programming Failed! RDDI-DAP Error / "Cortex-M7"` —— 512 KB 长传输在默认 SWD 时钟下会丢包；
2. 中断一次 `-f` 后，DAPLink 的 HID 句柄可能被占（`hid.device.open_path: already open`），Keil 与 pyOCD 都无法再连，**需拔插 USB**。

因此批量测速建议直接用串口 IAP；SWD 只用于救砖与首次烧录。

---

## 18. 双魔数：IAP 安装 vs 调试器直烧

`0x08020400` 的 32 B 槽位有两种合法内容，BL 启动时分别处理：

| 魔数 | 值（小端字节） | 写入方 | BL 的判据 |
|---|---|---|---|
| `IAP_HDR_MAGIC` | `49 4D 41 50`（"IMAP"） | IAP 在整包校验通过后写入 | magic + `hdr_crc` + 长度范围 + 向量表 |
| `IAP_HDR_MAGIC_KEIL` | `4B 45 49 4C`（"KEIL"） | **编译进 App 镜像**，Keil/调试器直烧时落盘 | 仅向量表（SP/RV 合法） |
| 其它（含全 `0xFF`） | — | — | 视为无镜像，驻留 IAP |

App 侧实现（`Core/Src/main.c`）：

```c
__attribute__((used, section(".ARM.__at_0x08020400")))
const uint8_t boot_hdr_reserved[32] = { 0x4B,0x45,0x49,0x4C, 0xFF ... };
```

### 关键约束：IAP 写入时不能碰头区 FlashWord

镜像里带了 `"KEIL"`，但头区只能由 `END` 最后写入一次。原因是 STM32H7 以 32 B FlashWord 为编程单位并附带 ECC，**同一 FlashWord 不擦除不能重复编程**：若首块落盘时连头区一起写（哪怕先写成 `0xFF`），随后再覆写 IMAP 头，就构成对 `0x08020400` 的二次编程，属于违规用法，可能造成 ECC 不一致。

因此 BL 的 `flash_write_block()` 在写首块（`addr == IAP_APP_BASE`）时跳过 `0x400..0x41F` 这 32 B：

```c
/* 首块：先写 [0, 0x400)，跳过 0x400..0x41F 头区，再写 [0x420, len) */
if (!Iap_Flash_Write(addr, data, IAP_HDR_OFFSET)) return false;
return Iap_Flash_Write(addr + 0x420, data + 0x420, len - 0x420);
```

头区保持擦除态 `0xFF`，直到 `END` 校验整包通过后由 `Iap_Image_WriteHeader()` **一次写入** IMAP 头。
整包 CRC 的约定本来就是"头区按 0xFF 参与"，所以主机、BL 校验、实际落盘三者仍然一致。
（不足 128 KB 的尾块同样走 `flash_write_block()`，规则一致。）

### 验证记录

| 步骤 | 结果 |
|---|---|
| Keil 直烧 App（镜像自带 "KEIL"） | 复位后**直接进入 App**，回显 `KEIL-DIRECT-BOOT` |
| `READ 0x08020400` | `4B 45 49 4C`（"KEIL"） |
| 走 IAP 重新下载同一镜像 | 2.3 s 成功，校验与写头均通过 |
| IAP 后再读头 | `49 4D 41 50 10 B5 00 00`（"IMAP"，len=0xB510=46352） |
| 复位 | App 正常运行，回显 `IAP-STILL-OK` |

### 安全边界

`"KEIL"` 路径**没有长度与整包 CRC 保护**，只验证向量表。若 Keil 烧写中途失败且已写过头区，BL 可能跳进半包镜像。缓解措施：

1. Keil 下载默认开启 Verify，失败会明确报错，此时不要复位；
2. 对可靠性要求高的场合，烧完用 IAP 再走一次（会写入 IMAP 头，获得完整 CRC 保护）；
3. 若需彻底严格，可在构建后由脚本把整包 CRC 填进头区（需 post-build 步骤，暂未做）。

---

## 19. IWDG 看门狗（BL 侧）

### 设计约束：只在"确定不跳转"时启动

IWDG 一旦启动，**除复位外无法停止**，且跳转到 App 时不会自动关闭。若在跳转前启用，App 不喂狗就会每 6 s 被复位一次。因此启动点放在启动决策**之后**：

```c
while (stay_in_boot == 0U) { ... 窗口 / 跳转判断 ... }   /* 跳转分支不返回 */
Boot_Wdg_Start();                                        /* 确定驻留才启动 */
```

### 参数与余量

| 项 | 值 |
|---|---|
| 时钟源 | LSI ≈ 32 kHz（实测需先置 `RCC->CSR.LSION` 并等 `LSIRDY`） |
| 预分频 | `PR = 4` → /64 → 500 Hz |
| 重装值 | `RLR = 3000` → 典型 6.0 s |
| LSI 偏差范围 | 17–47 kHz → 实际超时约 **11.3 – 4.1 s** |

实测读回（IAP 模式下）：`IWDG1->PR = 4`、`RLR = 0xBB8(3000)`、`SR = 0`。

### 喂狗点

| 位置 | 频次 | 依据 |
|---|---|---|
| 主循环 `while(1)` | 每轮 | 空闲待机，帧处理与 LED 轮询都在此处 |
| `Iap_Flash_EraseSectors` | 每擦完一个扇区 | 单扇区约 1 s（最长阻塞项） |
| `Iap_Flash_Write` | 每 8 KB | 128 KB 整块编程约 410 ms |

H7 的 IWDG 实例名是 `IWDG1`（双核系列还有 IWDG2），直接用 `IWDG` 会编译报未声明。

### 验证

| 测试 | 结果 |
|---|---|
| Keil 烧 BL → 复位进 App，等待 12 s | App 持续回显，未复位（证明跳转前未启动 IWDG） |
| `enter-boot` 进入 IAP，读 IWDG 寄存器 | PR=4、RLR=3000、SR=0，配置生效 |
| IAP 下载 512 KB（4 扇区擦除 + 4 次整块编程） | 17.88 s 成功，全程未复位 |
| 下载后重启进 App，等待 8 s | 持续回显，未被看门狗打断 |

### 仍待补

- App 侧目前**没有**独立看门狗（BL 跳转时不会遗留），若需要 App 自身监控，应在 App 里重新初始化 IWDG；
- 未做"卡死注入"测试（例如人为让主循环不再喂狗，观察 6 s 后是否复位）。

---

## 20. 跳转前把环境还干净（实现与一个真实事故）

### 最终顺序（`BL/myCode/Boot/boot.c`）

```
__disable_irq()
  → SysTick 三个寄存器清零
  → NVIC ICER/ICPR 全清 + ICSR 清 PendSV/PendST
  → HAL_UART_DeInit(&huart1)              // 关 BL 用的串口（含 GPIO/DMA）
  → HAL_RCC_DeInit() + HAL_DeInit()       // 时钟降到 HSI 64 MHz、PLL 关闭
  → reset_used_peripherals()              // 定向复位 USART1/DMA1/GPIOA/GPIOG
  → __HAL_RCC_CLEAR_RESET_FLAGS()
  → SCB_CleanInvalidateDCache() + SCB_InvalidateICache()
  → SCB->VTOR = 0x08020000
  → 单段汇编：msr msp / dsb / isb / cpsie i / bx
```

### 事故：全网复位导致"约 0.8 秒一次的复位循环"

第一版为了"更彻底"，把 AHB1/2/3/4、APB1L/H、APB2/3/4 的 RSTR 全部置 `0xFFFFFFFF` 再清零。结果设备进入复位循环：`uwTick` 反复归零（391→693→236→538），BL 永远走不完 800 ms 启动窗口。

原因是这类"全网复位"会把 **PWR 的电压档位**等系统级寄存器一并打回默认值；而当时 CPU 仍运行在 **480 MHz（VOS0）**，电压档位一掉即刻锁死，触发系统复位。也就是说：

> 复位外设的动作必须发生在**降频之后**；而且不要碰 PWR/RTC 这类系统域外设。

最终改为**只复位 BL 真正用过的三个外设**（USART1、DMA1、GPIOA/G），既把环境还给 App，又不波及系统级状态：

```c
RCC->APB2RSTR |= RCC_APB2RSTR_USART1RST;
RCC->AHB1RSTR |= RCC_AHB1RSTR_DMA1RST;
RCC->AHB4RSTR |= (RCC_AHB4RSTR_GPIOARST | RCC_AHB4RSTR_GPIOGRST);
__DSB();
/* 反向清除，释放复位 */
```

### 验证

| 测试 | 结果 |
|---|---|
| Keil 烧 BL → 复位 | App 正常启动，回显 `CLEAN-V2` |
| 运行 8 s 后 | 仍正常回显，无复位 |
| `enter-boot` → IAP 下载 → `--reboot` | 2.3 s 完成，App 恢复回显 `IAP-REG` |

### 排查手法（可复用）

怀疑"复位循环"时，用 pyOCD 每隔 0.3 s 读一次 `uwTick`（`0x2402267C`）：

```python
t.halt(); print(t.read32(0x2402267C)); t.resume()   # 重复几次
```

若数值反复归零，说明在复位循环而非死循环；再配合 `RCC->RSR`（`0x58024474`）与 `VTOR`（`0xE000ED08`）判断复位发生在跳转前还是跳转后。

---

## 21. 配套技能：pyocd-debug（用户级 Skill）

联调期间积累的 pyOCD 命令行调试经验已固化为技能，位于 `~/.workbuddy/skills/pyocd-debug/`：

| 资源 | 内容 |
|---|---|
| `SKILL.md` | 触发条件、8 条环境坑位、4 个常用配方 |
| `scripts/fault_dump.py` | 读 PC/LR/SP/xPSR、CFSR/HFSR/MMFAR/BFAR/VTOR 与压栈帧并解码 |
| `scripts/watch_var.py` | 运行态轮询某 RAM 变量，判定"复位循环 / 死循环 / 正常" |
| `scripts/flash_swd.py` | attach 模式 + FlashLoader 烧写，绕过克隆件的复位断言 |
| `scripts/pyocd_common.py` | 会话建立、Intel HEX 解析、CFSR/HFSR 位名 |
| `references/cortex_m_registers.md` | SCB/NVIC/SysTick/IWDG/RCC 地址与位域表 |

典型用法：

```bash
python fault_dump.py --target stm32h743xx
python watch_var.py --addr 0x2400085C --count 6 --interval 0.3
python flash_swd.py --file app.hex --base 0x08020000
```

---

## 22. 无线透传链路实测（ESP8266，COM7）

把调试串口换成 ESP8266 无线透传后跑的一次完整 IAP：

| 项目 | 有线（CH340, COM3） | 无线（ESP8266, COM7） |
|---|---|---|
| 波特率 | 460800 | 460800（透传侧必须一致） |
| `enter-boot` | 通过 | 通过 |
| 擦除 1 扇区 | 1.0 s | 1.0 s |
| 传输 46 352 B | 1.1 s | **1.8 s** |
| 校验 + 写头 | 0.2 s | 0.2 s |
| **合计** | **2.3 s** | **2.9 s** |
| 传输速率 | 41 KB/s | **25 KB/s** |
| 升级后 App 回显 | 正常 | 正常（`IAP-OVER-WIFI`） |

### 时延构成

PING 单帧往返（8 次采样）：**均值 30.9 ms，最小 26.7 ms，最大 46.2 ms**。相对有线，每帧多约 15 ms（帧本身的 22 ms 传输与 WiFi 时延部分重叠）。停止等待协议下，这部分直接体现为传输时间增加：46 帧 × 15 ms ≈ 0.7 s，与实测差值一致。

### 结论与注意

- 协议在当前 ACK 超时（1.5 s、3 次重试）下余量充足，WiFi 抖动（最大 46 ms）不会触发重传；
- 若现场 WiFi 质量差导致重传，可把每帧负载从 1024 B 降到 512 B（见 `IAP_PAYLOAD_MAX` 与主机的 `CHUNK`），用帧数换单帧成功率；
- **透传侧波特率必须与固件一致**：实测 115200/230400/921600 全部乱码，仅 460800 正常；
- 无线链路不改变固件行为，BL/App 无需任何修改。

---

## 23. 帧负载由 1 KB 改为 2 KB

### 改动点（两处，缺一不可）

```c
/* BL/myCode/Boot/iap_protocol.h */
#define IAP_PAYLOAD_MAX  2052U    /* 4 B offset + 2048 B 数据 */
#define IAP_DATA_MAX     2048U    /* 数据段上限，DATA 处理里单独判一次 */
```

```python
# tools/iap_host.py
CHUNK = 2048
```

> 坑：`IAP_DATA_MAX` 与 `IAP_PAYLOAD_MAX` 是两个独立常量。只改 payload 上限时，帧能被解析（`s_len <= IAP_PAYLOAD_MAX`），但 `handle_data` 里的 `dlen > IAP_DATA_MAX` 会立刻返回 `NAK 0x01`（参数错误），表现为"第一帧就被拒"。

其余参数无需调整：接收暂存 8 KB 仍满足"≥ 2×帧长"的余量要求；`IAP_BLOCK_SIZE` 131072 是 2048 的整数倍（64 帧/块），块边界天然对齐；应答缓冲 `buf[IAP_PAYLOAD_MAX + 16]` ≈ 2068 B，占 8 KB 栈的 25%。

### 实测（无线 ESP8266 / COM7 @460800）

| 镜像 | 帧负载 | 帧数 | 传输 | 合计 | 速率 |
|---|---|---|---|---|---|
| 46 352 B | 1 KB | 46 | 1.8 s | 2.9 s | 25.0 KB/s |
| 46 352 B | **2 KB** | 23 | **1.5 s** | **2.7 s** | 30.1 KB/s |
| 524 288 B | 1 KB（估算） | 512 | ≈ 28 s | ≈ 32 s | ≈ 18 KB/s |
| 524 288 B | **2 KB** | 256 | **19.12 s** | **23.21 s** | **26.8 KB/s** |

规律：无线链路上每帧的固定开销约 30 ms（Ping RTT 量级），所以**帧越大，每字节分摊的时延越小**——512 KB 时 1 KB 帧有 512 次往返，2 KB 帧只有 256 次，收益明显。

### 代价与边界

- 单帧重传代价从 1 KB 升到 2 KB；
- 暂存余量从 8× 降到 4×，仍安全；若继续加大到 4 KB 帧，应把 `IAP_RX_STAGE_SIZE` 提到 16 KB；
- 有线链路上收益很小（RTT≈0，瓶颈是波特率），2 KB 帧的传输时间实测 0.9 s / 46 KB ≈ 51 KB/s，已接近 460800 的理论上限 45 KB/s（含协议开销）。

---

## 24. BL 去 DMA：`.ioc` 与生成代码同步清理

BL 的接收早已改为 RXNE 中断 + 8 KB 环形缓冲，但 `BL.ioc` 里仍配着 `USART1_TX`/`USART1_RX` 两条 DMA 请求，`Core/Src/dma.c`、`usart.c` 里的 `hdma_usart1_*` 也还在。只要有人用 CubeMX 重新生成，DMA 初始化就会被灌回来，与"中断接收"的实现相互矛盾。

### 清理清单

| 对象 | 处理 |
|---|---|
| `BL.ioc` | 删除全部 `Dma.*` 行（41 行）与 `NVIC.DMA1_Stream0/1_IRQn` |
| `Core/Src/dma.c`、`Core/Inc/dma.h` | 删除文件 |
| `Core/Src/main.c` | 去掉 `#include "dma.h"`、`MX_DMA_Init()` 调用与原型 |
| `Core/Src/usart.c` | 去掉 `hdma_usart1_tx/rx` 定义与 `MspInit` 中的 DMA 初始化、`__HAL_LINKDMA` |
| `Core/Inc/usart.h` | 去掉两个 `extern DMA_HandleTypeDef` |
| `Core/Src/stm32h7xx_it.c` | 删除 `DMA1_Stream0/1_IRQHandler` 与 extern |
| `MDK-ARM/BL.uvprojx` | 移除 `dma.c` 的文件项 |

保留 `stm32h7xx_hal_dma.c`（HAL 库文件，UART 驱动编译期依赖），它只是不再被调用。

### 效果

| 指标 | 去 DMA 前 | 去 DMA 后 |
|---|---|---|
| Code | 50 342 B | **42 862 B**（−7.5 KB） |
| ZI | 154 224 B | 153 968 B |

代码变小是因为不再链接 `HAL_DMA_Init/Start/Abort` 等一整套函数。

### 回归（无线 ESP8266 / COM7，2 KB 帧）

| 步骤 | 结果 |
|---|---|
| 烧 BL → 复位 | App 正常启动，回显 `NO-DMA` |
| `enter-boot` | `BL version 1.0 tag=BL` |
| 下载 46 352 B | 擦 1.0 s + 传输 1.7 s + 校验 0.2 s = 2.8 s |
| 重启 | App 回显 `POST-NODMA` |

### 注意

`App` 工程仍有 DMA（`USART1_TX`、`DAC1_CH1`、`USART3_TX`），且 `MyCode/Hardware/uart.c` 确实调用了 `HAL_UART_Transmit_DMA`，属正常使用，未做改动。判断标准是"代码里是否真的调用了 DMA API"，而不是"`.ioc` 里有没有配"。

---

## 25. BL 工程采用工程内库副本（方案 B）

CubeMX 每次生成都会把 `Drivers/` 复制进 `BL/Drivers`，并在 `BL.uvprojx` 里按 `../Drivers/...` 登记源文件。原先工程指向仓库根的 `../../Drivers`，两者并存会产生 **20 个 HAL 源文件的重复编译**（链接时重复定义）。最终选择顺应 CubeMX：

| 项 | 决定 |
|---|---|
| 库位置 | `BL/Drivers/`（83 MB，CubeMX 生成或手动 `cp -r Drivers BL/Drivers`） |
| 工程路径 | 全部改为 `../Drivers/...`（22 处，含 include 路径） |
| 版本管理 | `BL/Drivers/` 写入 `.gitignore`，不入库 |
| 仓库根 `Drivers/` | 仍供 App 使用，同时是副本的来源 |

### 新克隆仓库后的准备

```bash
cp -r Drivers BL/Drivers        # 或者用 CubeMX 打开 BL.ioc 生成一次
```

否则 Keil 会报找不到 `../Drivers/...` 下的源文件。

### 验证

| 项目 | 结果 |
|---|---|
| 编译 | Code 40 550 B / RO 786 / RW 16 / ZI 153 968，0 Error 0 Warning（与切换前完全一致） |
| 烧录 + IAP（ESP8266, 2 KB 帧） | `enter-boot` → 46 352 B / 2.6 s → 重启 → 回显 `PLAN-B` |

### 遗留观察点

再次点击 CubeMX Generate 后，需要确认它不会为同一批源文件再追加一组 `../Drivers` 条目（同一路径重复登记）。若出现，删掉新增的那一组即可，其余保持一致。

---

## 26. 目录结构：App 与 BL 平级

原先是 App 工程占用仓库根（`Core/`、`MDK-ARM/`、`myCode/`…），BL 在其子目录，两者不对称。现调整为两个平级工程：

```
Test_ZIT6_Bootloader/
├── App/                    App 工程（CubeMX + Keil，Target: Test）
│   ├── Core/  myCode/  Drivers/  Middlewares/
│   ├── Test.ioc
│   └── MDK-ARM/Test.uvprojx
├── BL/                     Bootloader 工程（Target: BL）
│   ├── Core/  myCode/Boot/  Drivers/（副本，gitignore）
│   ├── BL.ioc
│   └── MDK-ARM/BL.uvprojx
├── tools/                  iap_host.py / iap_bench.py
├── docs/                   本文档
└── README.md
```

### 为什么搬迁不需要改工程文件

`App/MDK-ARM/Test.uvprojx` 内部的所有路径（`../Core/Inc`、`../Drivers/...`、`../myCode/...`、`../Middlewares/...`）都是**相对 `MDK-ARM/` 的上一级**。整棵子树平移后，相对关系不变，因此工程文件一个字节都不用改。同理，`startup_stm32h743xx.s` 就在 `MDK-ARM/` 内，也未受影响。

### 搬迁时遇到的锁

Keil 正打开着 `Test.uvprojx`，`mv MDK-ARM App/MDK-ARM` 报 `Device or resource busy`。此时逐个子项移动可以成功，只有目录本身被占用：

```bash
mkdir -p App/MDK-ARM
for f in MDK-ARM/*; do mv "$f" App/MDK-ARM/; done   # 逐个成功
rmdir MDK-ARM                                      # 关掉 Keil 后即可删除
```

### 同步修改

| 项 | 改动 |
|---|---|
| `.gitignore` | `MDK-ARM/Test/` → `App/MDK-ARM/Test/`；新增 `App/MDK-ARM/.vscode/`；去掉重复的 BL 段 |
| `README.md` | 目录树、`cp -r App/Drivers BL/Drivers`、下载命令路径 |
| `tools/iap_host.py` | 无需改动（端口与文件由命令行传入） |

### 验证

| 项目 | 结果 |
|---|---|
| App 在新位置编译 | `Test.axf` 0 Error 0 Warning |
| 工程完整性 | 41 个文件项、`IROM(0x8020000-0x81FFFFF)`、`VECT_TAB_OFFSET=0x00020000` 均保持不变 |
| git | 1658 个 rename，无编译产物混入 |

---

## 27. App 外设精简：从 .ioc 真正移除 DAC1 / TIM2 / TIM5 / USART3

App 的 `.ioc` 里长期挂着 DAC1、TIM2、TIM5、USART3，但 `main.c` 里只用到 USART1。之前是靠手工删 `main.c` 里的 `MX_xxx_Init()` 来"隐藏"它们，CubeMX 每次 Generate 都会重新加回来。这次在 CubeMX 里正式关闭，彻底消除这个反复。

### 依赖梳理（删除前必须确认）

| 外设 | 依赖方 | 处理 |
|---|---|---|
| `USART3` | `uart.c` 的 `Uart_HMI` 实例 → `HMI.c` 调用 | 删除 `Uart_HMI`、`extern huart3`，并清掉三个 HAL 回调里的 HMI 分支 |
| `TIM5` | `timer.c` 的 `Timer5_Start()` | 从工程移除 `timer.c` |
| `DAC1` + `TIM2` | `DAC_DMA.c`（`hdac1`/`htim2` 波形表生成） | 从工程移除 `DAC_DMA.c` |
| `HMI` | 仅被 `HMI.c` 内部使用，`HMI_Print` 无外部调用 | 从工程移除 `HMI.c` |

`uart.c` 的三处 HAL 回调（`RxCplt`/`TxCplt`/`Error`）都写了 `else if (huart == Uart_HMI.huart)` 分支，只删实例定义不够，必须一并删除，否则编译报 `use of undeclared identifier 'Uart_HMI'`。

### 结果

| 指标 | 前 | 后 |
|---|---|---|
| Code | 49 168 B | **44 520 B**（−4.6 KB） |
| RW-data | 1 240 B | **628 B** |
| ZI-data | 13 288 B | **12 732 B** |
| 工程文件项 | 41 | **34** |
| `Mcu.IP` | 11 项 | **7 项**（CORTEX_M7/DMA/MEMORYMAP/NVIC/RCC/SYS/USART1） |

CubeMX 同时删除了 `Core/Src/dac.c`、`Core/Src/tim.c`、`Core/Inc/dac.h`、`Core/Inc/tim.h`，`usart.c` 里也不再有 `huart3`。

### 保留的磁盘文件

`App/myCode/Hardware/DAC_DMA.c`、`timer.c`、`HMI.c` 三个文件仍留在磁盘（只是不再参与编译），便于日后需要时重新启用。若要彻底清理，直接删除这三个文件即可。

### 验证

| 项目 | 结果 |
|---|---|
| 编译 | 0 Error 0 Warning |
| 自定义代码 | `boot_hdr_reserved`（KEIL 标记）、`AppBootCmd_Feed`、`Uart_Debug` 初始化均保留 |
| 工程完整性 | 34 项、`IROM(0x8020000-0x81FFFFF)`、`VECT_TAB_OFFSET=0x00020000` 不变 |
| IAP 下载 | 45 368 B / 2.6 s（擦 1.0 + 传 1.5 + 校验 0.2） |
| 运行 | 回显 `CLEAN-PERIPH`，10 s 后仍正常 |
