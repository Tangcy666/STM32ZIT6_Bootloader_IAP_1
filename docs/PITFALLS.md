# 踩坑记录

每一条都是实际踩到的，按"症状 → 正确做法"组织。改代码前建议先扫一遍。

---

## 1. Bootloader 跳转

| 坑 | 症状 | 正确做法 |
|---|---|---|
| 用 C 写法跳转 | `CFSR=0x20000`（INVSTATE）、`HFSR=0x40000000`、`PC=0` | 必须用**单段汇编**：`msr msp / dsb / isb / cpsie i / bx`。写成 `__set_MSP(); ((void(*)(void))rv)();` 时，AC6 会在 MSR MSP 之后仍从 `[sp,#4]` 取函数指针，读到 App 栈里的垃圾值（0），于是 `BLX 0` |
| 跳转前不做时钟复位 | App 重配 PLL 时进 `Error_Handler()` | 跳转前调用 `HAL_RCC_DeInit()` + `HAL_DeInit()`，把时钟树恢复复位态（HSI、PLL/PLL2 关闭） |

## 2. 外设清理

| 坑 | 症状 | 正确做法 |
|---|---|---|
| 跳转前做"全网复位" | 约 0.8 s 一次复位循环，`uwTick` 反复归零 | 只复位 BL 用过的外设，且必须在**降频到 HSI 之后**。全网复位会打回 PWR 电压档位，480 MHz 下立即锁死 |
| IWDG 在跳转前启动 | App 每 6 s 被复位一次 | IWDG 除复位外无法停止。只能在"确定驻留 Bootloader"的分支启动，跳转路径上绝不启动 |

## 3. CubeMX 协作

| 坑 | 症状 | 正确做法 |
|---|---|---|
| 手工编辑 `.ioc` | 改完一按 Generate 就变回原样 | CubeMX 用内存模型整体重写 `.ioc`。必须在 **GUI 里关外设**再生成，不能手改文件 |
| 删外设只删句柄 | `use of undeclared identifier 'Uart_HMI'` | `uart.c` 里三处 HAL 回调（`RxCplt` / `TxCplt` / `Error`）都有对应分支，要一并删除 |
| 生成后工程项重复 | 链接时 HAL 源文件重复定义 | CubeMX 会把 `Drivers/` 复制进工程并登记 `../Drivers`；若原工程还留着 `../../Drivers` 条目，同一批文件会被编译两次 |
| 批量改 `uvprojx` 用跨块正则 | 文件项从 53 项被删到 8 项 | 正则不能跨 `<File>` 块做非贪婪匹配。改完必须核对 `<FilePath>` 计数并编译 |

## 4. 协议与传输

| 坑 | 症状 | 正确做法 |
|---|---|---|
| 镜像头数组放进头文件 | 链接报 `L6200E: Symbol multiply defined` | `const` 在 C 中默认外部链接，每个包含它的 `.c` 各生成一份。定义必须放在**单个 `.c`**（如 `myCode/Software/iap_app_port.c`），头文件最多只能 `extern` 声明 |
| 只改 `IAP_PAYLOAD_MAX` | 第一帧就收到 `NAK 0x01` | `IAP_DATA_MAX` 是独立常量，必须与 `IAP_PAYLOAD_MAX`、主机端 `CHUNK` 同步改 |
| 用"读满 N 字节"的 API 读 ACK | 传输只有 14 KB/s | 按 `BytesToRead` / `in_waiting` **只读当前已到达的字节**。否则每帧白等一个超时，实测差 3 倍 |
| 单帧跨 128 KB 块边界 | `DATA` 被拒绝 | 每帧长度要按块边界裁剪：`min(CHUNK, total-off, BLOCK-(off%BLOCK))` |
| 整包 CRC 未把头区置 `0xFF` | 下载前后 CRC 对不上，`END` 失败 | 计算 CRC32 时把 `0x08020400` 的 32 B 按 `0xFF` 参与（两端一致） |
| 数据阶段先把头区写成 `0xFF`，`END` 再写 IMAP 头 | 同一 32 B FlashWord 被编程两次；STM32H7 ECC 与单次编程绑定，可能触发 DBECCERR / HardFault | 数据阶段写首块时**跳过** `0x400..0x41F`（`flash_write_block()` 分 `[0,0x400)` 与 `[0x420,len)` 两段写入），头区保持擦除态，仅在 `END` 校验通过后写一次 |
| `BEGIN` 超时按固定值 | 大镜像擦除超时 | 超时要按扇区数放大（擦 128 KB 约 0.8 s），公式：`5s + sectors × 3s` |

## 5. 工具链与环境

| 坑 | 症状 | 正确做法 |
|---|---|---|
| 中断 pyOCD 操作 | `hid.device.open_path: already open` | DAPLink 的 HID 句柄卡死，只能拔插 USB |
| CubeMX `-q` 脚本与 GUI 同时运行 | 进程挂起，需强杀 | 脚本模式下不要同时开着 GUI；用 GUI 打开 `.ioc` 点 GENERATE CODE |
| 串口打开瞬间收到乱码 | 首次 `read` 得到 `\xe0\xe0...` | ESP8266 等透传模块在端口打开瞬间会吐少量垃圾字节。开串口后 `DiscardInBuffer()`，或重试一次即可 |
| 高 DPI 下截图验证失效 | 截图看着正常，实际显示裁切 | `RenderTargetBitmap` 固定传 96 DPI 时，在 192 DPI 屏幕上渲染结果与实际不符。必须按 `CompositionTarget.TransformToDevice` 取真实 DPI |
| 运行的是旧构建 | 改了代码但界面没变 | 比对 dll 时间戳与提交时间；`dotnet publish` 后要运行 `publish/` 下的产物，不是 `bin/Release/` 根目录的 |

## 6. WPF 布局

| 坑 | 症状 | 正确做法 |
|---|---|---|
| 只设 `ComboBox.Background` | 深色背景上露出白块 | WPF 默认模板内部写死了浅色 Border，必须整体替换 `ControlTemplate` |
| 自定义 `TextBox` 模板 + `Padding` | 文字垂直裁切 | `PART_ContentHost`（ScrollViewer）与 `Padding` 冲突。改用 `Border + TextBlock` |
| `Border` 设固定 `Height` | 字体或 DPI 变化时切字 | 用 `MinHeight + Padding`，让内容自己撑开 |
| 固定列宽的 `Grid` | 窗口变窄时内容溢出右边界 | 关键列给 `MinWidth`，文字列用 `MaxWidth` + `TextTrimming` 让它们先压缩 |
