# IapCli — STM32H743 IAP 命令行客户端

与图形界面共享协议层源码（`IapGui/Iap/IapClient.cs`、`IapImage.cs`、`BenchService.cs`），
因此帧格式、下载时序、错误判定与 GUI / `iap_host.py` 完全一致，只是输入输出走控制台。

已发布版本随 GUI 一起放在 `../IapGui/dist/IapCli.exe`，无需编译。

## 用法

```bash
IapCli [--port COM3] [--baud 460800] [--json] <命令> [参数]
```

### IAP 命令（设备须在 Bootloader，或配合 `--enter`）

| 命令 | 说明 |
|---|---|
| `ping [--enter]` | 握手：Bootloader 回 `BL version 1.0 tag=BL`，App 回 `App version 1.0 tag=AP`（App 直接应答） |
| `info [--enter]` | 查询基址 / 容量 / 已装长度 / 镜像有效（需在 Bootloader） |
| `enter-boot` | 让运行中的 App 切入 Bootloader |
| `reboot` | 重启设备；BL 与 App 均直接响应，主机等待约 1 s 越过启动窗口后设备回到 App |
| `download <file> [--reboot] [--enter]` | 下载固件：`.hex`（含 `.ihx`/`.ihex`）按 Intel HEX 解析，`.bin` 按原始二进制；其他扩展名直接拒绝。`--enter` 先切入 Bootloader，`--reboot` 完成后重启 |
| `read <addr> <len> [--enter]` | 读内存/Flash，地址为十六进制（如 `0x08020400`）；`len` 1..4096，自动按设备上限 32 B/帧分片 |
| `bench [--sizes 64,128,512] [--enter]` | 分尺寸测速（会用合成镜像覆盖 App 区） |

**什么时候用哪个**

| 想做的事 | 用哪个 |
|---|---|
| 看电脑上有哪些串口 | `ports` |
| 确认设备在线 / 判断当前在 Bootloader 还是 App | `ping`（看 `tag=BL` 还是 `tag=AP`）；需要进入升级模式时加 `--enter` |
| 看当前镜像大小与是否有效 | `info`（App 在跑时加 `--enter`） |
| 设备在跑 App，要它进升级模式 | `enter-boot`，或直接 `download --enter` |
| 升级固件 | `download <file> --enter --reboot` |
| 核对镜像头 / 写入结果 | `read 0x08020400 32`（App 在跑时加 `--enter`） |
| 比较不同尺寸的擦写速度（会覆盖 App 区） | `bench --sizes 64,128,512` |
| 重启设备 | `reboot` |
| 发指令等应答（AT / 设备命令行） | `term --send "..." --expect "..." --duration N` |
| 把文件 / 管道输出发给设备 | `some-cmd \| IapCli term` |
| 人工实时收发 | `IapCli term` |

### 普通串口终端 `term`

裸串口收发，不解析协议：

| 选项 | 说明 |
|---|---|
| `--send <text>` | 发送一行文本（默认追加 CRLF，可重复） |
| `--send-hex <hex>` | 发送原始字节，如 `"AA 55 00"`（不追加行尾，可重复） |
| `--expect <text>` | 等到收到包含该文本为止，超时退出码 3 |
| `--duration <sec>` | 最长等待秒数（默认：有 `--expect` 时 3，否则 1） |
| `--eol none\|crlf\|lf\|cr` | 行尾（默认：交互 / `--send` 为 crlf，纯管道为 none） |
| `--enc utf8\|gbk\|ascii` | 编码（默认 utf8） |
| `--hex` | 接收以十六进制显示 |
| `--ts` | 接收标注时间戳 |
| `--noecho` | 交互模式下不本地回显按键（由设备回显） |

三种形态自动选择：

- **批处理**（面向脚本 / AI）：给出 `--send` / `--send-hex` / `--expect` / `--duration` / `--json` 之一，或 stdin 被重定向。发送指定内容，接收直到匹配或超时，输出结果后退出，**不读键盘**。
- **交互**（TTY，且无上述参数）：按键即发，串口数据实时打印，Ctrl+C 退出。
- **管道**（stdin 重定向且无 `--send`）：把 stdin 原样字节发出，再接收 `--duration`（默认 1 秒）。

### 全局选项

| 选项 | 说明 |
|---|---|
| `--port <name>` | 串口名，默认 `COM3` |
| `--baud <rate>` | 波特率，默认 `460800`，范围 `1..12000000`（超出范围报参数错误） |
| `--enter` | 设备在跑 App 时先切入 Bootloader（`ping` / `info` / `read` / `download` / `bench` 可用） |
| `--json` | stdout 只输出**一个 JSON 对象**（错误也是 JSON），便于机器解析 |
| `-h`, `--help` | 显示帮助 |
| `--version` | 显示版本 |

## 行为说明与常见问题

- **固件文件类型**：`download` 只接受 `.hex`（含 `.ihx` / `.ihex`，按 Intel HEX 解析）与 `.bin`
  （按原始二进制读取），扩展名不区分大小写。其他扩展名（如 `.txt`、`.md`、无扩展名）直接按参数错误拒绝
  （退出码 2），**不再默认当作 raw bin 烧写**；若文件确为原始二进制，请把扩展名改为 `.bin`。
- **先校验后动作**：参数、文件类型、Intel HEX 解析、镜像大小检查都在打开串口与 `--enter` 之前完成。
  `download bad.hex --enter` 若文件无法解析，会直接报 `固件加载失败：…`（退出码 2），
  不会先把设备切进 Bootloader，也不会占用串口。
- **未知选项**：`--bogus` 这类不认识的选项报 `未知选项：--bogus`（退出码 2），与 `未知命令：foo` 区分。
- **波特率**：`--baud` 须为 `1..12000000` 的整数；越界在参数阶段用中文报错（退出码 2），
  不会透出 .NET 的英文异常。
- **设备在跑 App**：新版 App 的串口端口模块会直接响应 `PING`（返回 `App version 1.0 tag=AP`）与
  `REBOOT`，因此 `ping` 成功并显示 `App`、`reboot` 直接重启回 App；`info/read/download/bench`
  仍需 Bootloader，App 会先回显串口收到的请求帧再静默忽略这些命令，此时 CLI 报
  `设备未处于 Bootloader：收到请求帧回显（App 正在运行）`，加 `--enter` 或先 `enter-boot` 即可。
  主机请求时会跳过回显帧并在 250 ms 宽限内等待真实应答，因此「回显 + 应答」连续到达也能正确解析。
  （若 App 未实现 `PING` 应答，`ping` 同样落到该提示，不会误报帧不匹配。）
- **`read` 的长度上限**：设备 `READ` 单帧只接受 1..32 字节，超限返回 `NAK err=0x01 extra=0x00000020`。
  CLI / 库已按 32 B 自动分片，`read <addr> <len>` 的 `len` 为 1..4096；超过 4096 属于参数错误（退出码 2）。
- **`read` 的地址范围**：设备只校验长度、**不校验地址**，直接按给定地址读内存。
  未编程的 Flash 读回 `0xFF`（如只装了 45 KB 时读 `0x08100000`）；读取未映射地址
  （外设 / 保留区）可能触发总线错误并令设备无响应，请只读有效内存地址。
  信息查询给出的 App 区为 `base = 0x08020000`、`max = 0x001E0000`，即 `0x08020000`–`0x081FFFFF`。

## 退出码

| 码 | 含义 |
|---|---|
| 0 | 成功 |
| 1 | 运行时失败（无响应、端口打不开、下载中断…） |
| 2 | 参数错误（含未知选项、不支持的文件类型、固件解析失败、波特率越界） |
| 3 | `term --expect` 超时未匹配 |

参数校验先于打开串口：命令写错时不会去占用端口。适合在批处理或 CI 里判断退出码。

## 面向 AI / 脚本的用法

`--json` + 非交互 `term` 组合后，一次调用即可"发命令、等结果、拿结构化输出"：

```bash
# 发送一行并等待关键字，命中立即返回（通常几毫秒）
IapCli --port COM3 term --send "AT+RST" --expect "ready" --duration 5 --json
```

```json
{"ok":true,"command":"term","result":{"sent":8,"received":"AT+RST\r\nready\r\n","received_hex":"41 54 2B 52 53 54 0D 0A 72 65 61 64 79 0D 0A","elapsed_ms":42,"matched":true}}
```

未匹配时返回 `ok:false` 与 `"matched":false`，退出码 3：

```json
{"ok":false,"command":"term","result":{"sent":7,"received":"...","received_hex":"...","elapsed_ms":1014,"matched":false},"error":"超时未匹配 expect：NOPE"}
```

其余命令的 JSON（设备运行 App 时 `ping` 的 `result` 为 `"App version 1.0 tag=AP"`）：

```json
{"ok":true,"command":"ping","result":"BL version 1.0 tag=BL"}
{"ok":true,"command":"info","result":{"base":"0x08020000","max":1966080,"max_kb":1920,"length":45432,"valid":true}}
{"ok":true,"command":"read","result":{"addr":"0x08020400","length":16,"hex":"49 4D 41 50 ..."}}
{"ok":true,"command":"download","result":{"file":"...","bytes":45432,"crc32":"0x47D90233","erase_s":0.96,"transfer_s":1.15,"verify_s":0.19,"total_s":2.3,"kb_per_s":38.7,"rebooted":true}}
{"ok":true,"command":"bench","result":[{"label":"64 KB","bytes":65536,"sectors":1,"erase_s":0.97,"transfer_s":1.58,"verify_s":0.25,"total_s":2.81,"kb_per_s":40.5}]}
{"ok":true,"command":"ports","result":["COM3"]}
{"ok":false,"error":"..."}
```

要点：

- 数据只走 stdout，提示信息走 stderr（`--json` 时连 stderr 也基本为空）；
- 无交互等待、无分页、无颜色控制符；
- `--json` 时下载进度条自动静默；
- 所有参数显式给出，不读取任何隐藏配置。

## 示例

```bash
IapCli --port COM3 ping
IapCli --port COM3 --json ping --enter        # 设备在跑 App 时自动切入
IapCli --port COM3 --json info --enter
IapCli --port COM3 read 0x08020000 64         # 自动分 2 帧（每帧 32 B）
IapCli --port COM3 download App.hex --enter --reboot
IapCli --port COM3 bench --sizes 64,512 --json
IapCli --port COM3 term --send-hex "AA 55 00 00 40 00 00 A1 0C" --duration 1
IapCli --port COM3 term                       # 交互模式，Ctrl+C 退出
printf 'PING\r\n' | IapCli --port COM3 term --duration 1 --json
```

## 为什么不是"同一个 exe 的命令行模式"

考虑过 WPF `AttachConsole` 方案，但 WinExe 从 cmd 启动时不会阻塞 cmd（脚本无法用 `&&` 串行执行），且输出重定向 / 管道拿不到。独立控制台 exe 的同步等待、退出码、重定向都正常，更适合脚本与 AI 调用。

## 构建与发布

```bash
dotnet build
../IapGui/publish.sh     # 与 GUI 一起发布到 ../IapGui/dist/
```
