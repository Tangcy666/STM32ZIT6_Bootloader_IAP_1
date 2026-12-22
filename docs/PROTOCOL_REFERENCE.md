# 协议与常量参考

改协议、移植客户端、或排查通信问题时先看这一页。
**表中的值在两个客户端（`tools/iap_host.py`、`tools/IapGui/`）和固件里必须一致。**

---

## 1. 分区与镜像头

| 常量 | 值 | 定义位置 |
|---|---|---|
| Boot 区 | `0x08000000` – `0x0801FFFF`（128 KB） | `BL/myCode/Boot/iap_flash.h` |
| App 区 | `0x08020000` – `0x081FFFFF`（1920 KB，15 扇区） | 同上 |
| 镜像头 | `0x08020400`（32 B） | `BL/myCode/Boot/iap_image.h` |
| `IMAP` 魔数 | `0x50414D49` | IAP 安装成功后才写入 |
| `KEIL` 魔数 | `0x4C49454B` | 编译进镜像，供调试器直烧时识别；`App/Core/Src/main.c` |

镜像头结构（32 B）：`magic(4) | length(4) | crc32(4) | reserved(20)`。
整包 CRC32 计算时，这 32 B 按 `0xFF` 参与（两端一致），否则下载前后 CRC 对不上。

---

## 2. 通信参数

| 项 | 值 |
|---|---|
| 串口 | USART1，PA9(TX) / PA10(RX) |
| 格式 | **460800-8-N-1** |
| 启动窗口 | 复位后 **800 ms** 内收到合法帧才驻留 Bootloader（`BOOT_WINDOW_MS`） |
| 进 Boot 请求 | RAM 地址 `0x2001FFF0`，魔数 `0xB00710AD`，命令 `0x40`（`App/myCode/Software/iap_app_port.h`） |
| IWDG | LSI + `IWDG1`，PR=4（/64），RLR=3000 → 超时 6 s（`BL/myCode/Boot/boot_wdg.c`） |

> 透传模块（如 ESP8266）的波特率也必须设成 460800，否则握手无响应。

---

## 3. 帧格式

```
AA 55 | SEQ(2,LE) | CMD(1) | LEN(2,LE) | PAYLOAD(LEN) | CRC16(2,LE)
```

- `CRC16` 为 **CCITT-FALSE**（多项式 `0x1021`，初值 `0xFFFF`），覆盖 `SEQ..PAYLOAD`
- 应答帧的 `CMD` 最高位置 1（`cmd | 0x80`）
- 校验失败或帧头不匹配时丢弃并重新同步，不重传

### 命令字

| 命令 | 值 | 说明 |
|---|---|---|
| `PING` | `0x01` | 返回版本与 tag：Bootloader 回 `"BL"`，App 端口模块回 `"AP"`（均 4 字节负载） |
| `INFO` | `0x02` | 返回 `base / max / length / valid` |
| `BEGIN` | `0x10` | 参数 `total(4) + crc32(4)`，返回擦除扇区数 |
| `DATA` | `0x11` | 参数 `offset(4) + 数据`，返回已确认偏移 |
| `END` | `0x12` | 参数 `crc32(4)`，校验整包并写镜像头 |
| `ABORT` | `0x13` | 中止 |
| `READ` | `0x20` | 参数 `addr(4) + len(2)`，`len` 1..32（单帧上限）；只校验长度、不校验地址，返回该地址原始内存 |
| `REBOOT` | `0x30` | 回 ACK 后软复位；Bootloader（复位后经启动窗口回到 App）与 App（直接复位回 App）均支持 |
| `ENTER_BOOT` | `0x40` | 无应答；App 侧写请求标志后软复位，Bootloader 据此驻留升级模式 |

> App 运行时会先原样回显串口数据，再执行 `AppBootCmd_Feed()` 的命令处理：
> 因此主机可能先解析到自己的请求帧（`seq` 相同、`CMD` 无应答位、负载相同）。
> 上位机跳过回显并给 250 ms 宽限继续读：App 实现了应答的命令（PING / REBOOT）会收到真实应答；
> 其余命令（INFO / BEGIN / DATA / END / READ）App 静默忽略，仅剩回显时才报「设备未处于 Bootloader」。
> `READ` 的应答是原始内存字节，长度恰为 5 且首字节为 `0x01` 时与 NAK 同形，客户端按请求长度区分。
> `REBOOT` 后 BL 有 800 ms 启动窗口，主机发送后等待约 1 s 再发下一条命令，确保设备已回到 App。

### 分块参数

| 项 | 值 | 说明 |
|---|---|---|
| 单帧数据 | **2048 B** | 帧总载 2052 B（4 B offset + 2048） |
| 单帧读 | **32 B** | `READ` 的 `len` 为 1..32，超限回 `NAK err=0x01(参数错误) extra=32`；主机端自动分片 |
| 编程块 | **128 KB** | 与擦除扇区等大；单帧不跨块边界 |
| ACK 超时 | 1.5 s | 需覆盖 128 KB 块编程（约 410–820 ms） |
| 重试 | 3 次 | |

> 改帧长时必须**同时**改固件的 `IAP_DATA_MAX` 与 `IAP_PAYLOAD_MAX`，以及主机端的 `CHUNK`。
> 只改其中一个会在第一帧就收到 `NAK 0x01`。

---

## 4. 下载时序

```
BEGIN(total, crc)  →  擦除 N 个扇区，返回实际扇区数
  ↓
DATA(offset, chunk) × M  →  逐帧 ACK，返回已确认偏移
  ↓
END(crc32)  →  回读整包计算 CRC32，比对通过才写镜像头
  ↓
REBOOT
```

**掉电安全**：镜像头最后写。任何时刻断电，头都不存在或无效，下次上电会驻留升级模式，可重传。
代价是没有回滚能力（单槽设计）。

**头区只编程一次**：STM32H7 的 32 B FlashWord 带 ECC，不擦除不可重复编程。数据阶段写首块时，
BL 跳过 `0x400..0x41F`（`flash_write_block()` 分成 `[0,0x400)` 与 `[0x420,len)` 两段写入），
头区保持擦除态 `0xFF`；`END` 整包校验通过后由 `Iap_Image_WriteHeader()` 写入 IMAP 头一次完成，
不会对同一 FlashWord 二次编程。

---

## 5. 两端实现对照

| 功能 | Python（`tools/iap_host.py`） | C#（`tools/IapGui/Iap/`） |
|---|---|---|
| 帧编解码 | `BL._send` / `BL._read_frame` | `IapClient.SendFrame` / `ReadFrame` |
| CRC | `crc16_ccitt` / `crc32_ieee` | `IapProtocol.Crc16` / `Crc32` |
| 镜像解析 | `load_image` | `IapImage.Load` |
| 整包 CRC | `crc_with_blank_header` | `IapImage.CrcWithBlankHeader` |
| 下载流程 | `download` | `DownloadService.Run` |

**改协议时两侧都要改。** 验证方法：用同一镜像算出的 `len` 与 `crc32` 必须完全相同。

本仓库实测（镜像 45 368 B）：两侧均为 `crc32 = 0xE065B7E4`。

---

## 6. App 侧接入（三个步骤）

全部接入代码为一个模块：`iap_app_port.c` + `iap_app_port.h`。

1. 把 `App/myCode/Software/iap_app_port.c` 与 `iap_app_port.h` 复制进工程，`.c` 加入 Keil；
2. 在串口收包路径调用一次 `AppBootCmd_Feed(rx_buf, rx_len);`
3. Keil `Options for Target → Target`：IROM1 Start `0x08020000`，Size `0x1E0000`。

模块内部四部分各自解决一个问题：

| 部分 | 职责 | 实现 |
|---|---|---|
| 镜像头槽位 | 在 `0x08020400` 放置 32 B `"KEIL"`，供 Bootloader 识别调试器直烧的镜像 | `__attribute__((used, section(".ARM.__at_0x08020400")))` 的 32 B 数组 |
| 向量表基址 | 在 `main()` 之前把 `SCB->VTOR` 指向 App 区，替代 `VECT_TAB_OFFSET` 宏 | `__attribute__((constructor))` |
| 命令监听 | 监听 IAP 帧并直接响应：`PING(0x01)` 回版本 + `"AP"`；`REBOOT(0x30)` 回 ACK 后软复位回 App；`ENTER_BOOT(0x40)` 写标志并软复位驻留 BL；其余命令静默忽略 | `AppBootCmd_Feed()` 有状态增量投喂 / `AppBootCmd_Check()` 无状态只看开头，均自带 CRC16 校验 |
| 应答发送 | 把应答帧经 `Uart_Debug` 阻塞发出；移植工程时只改 `app_tx()` | `Uart_Send_Data(&Uart_Debug, ...)` |

> App 的回显仍由应用主循环负责，位于 `AppBootCmd_Feed()` 之前，因此主机收到的是「回显 +（若有）应答」两帧；
> 上位机已能跳过回显并在 250 ms 宽限内等待真实应答。

> `const` 在 C 中默认是外部链接，因此镜像头数组**不可**放在头文件里被多个 `.c` 包含，
> 否则链接报 `L6200E: Symbol multiply defined`（已实测）。

两个命令监听函数的长度参数都必须显式给出，**不可用 `strlen()`**：帧内第 3、4、6、7 字节为 `0x00`，
`strlen()` 会在第 2 字节处截断，实际只传入 2 字节，永远无法命中。

---

## 7. 移植到其它客户端的检查点

1. CRC16 必须用 CCITT-FALSE，注意是 `0x1021` 且初值 `0xFFFF`（不是 XMODEM 的 `0x0000`）；
2. CRC32 是标准 IEEE（反射多项式 `0xEDB88320`，初值 `0xFFFFFFFF`，结果取反）；
3. 读取应答时**只读当前已到达的字节**（如 `BytesToRead` / `in_waiting`）。
   若用「读满 N 字节」的 API，每帧都要白等一个超时，实测慢 3 倍；
4. 单帧不能跨 128 KB 块边界，否则 `DATA` 会被拒绝；
5. `BEGIN` 的超时要按扇区数放大（擦除 128 KB 约 0.8 s）。
