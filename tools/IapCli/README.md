# IapCli — STM32H743 IAP 命令行客户端

与图形界面共享协议层源码（`IapGui/Iap/IapClient.cs`、`IapImage.cs`、`BenchService.cs`），
因此帧格式、下载时序、错误判定与 GUI / `iap_host.py` 完全一致，只是输入输出走控制台。

已发布版本随 GUI 一起放在 `../IapGui/dist/IapCli.exe`，无需编译。

## 用法

```bash
IapCli [--port COM3] [--baud 460800] <命令> [参数]
```

| 命令 | 说明 |
|---|---|
| `ping` | 握手，打印 Bootloader 版本 |
| `info` | 查询基址 / 容量 / 已装长度 / 镜像有效 |
| `enter-boot` | 让运行中的 App 切入 Bootloader |
| `reboot` | 重启设备 |
| `download <file> [--reboot] [--enter]` | 下载 `.hex`/`.bin`；`--enter` 先切入 Bootloader，`--reboot` 完成后重启 |
| `read <addr> <len>` | 读 Flash，地址为十六进制（如 `0x08020400`） |
| `bench [--sizes 64,128,512] [--enter]` | 分尺寸测速（会用合成镜像覆盖 App 区） |
| `ports` | 列出可用串口 |

全局选项：

| 选项 | 说明 |
|---|---|
| `--port <name>` | 串口名，默认 `COM3` |
| `--baud <rate>` | 波特率，默认 `460800` |
| `-h`, `--help` | 显示帮助 |
| `--version` | 显示版本 |

## 退出码

| 码 | 含义 |
|---|---|
| 0 | 成功 |
| 1 | 运行时失败（无响应、端口打不开、下载失败…） |
| 2 | 参数错误 |

参数校验先于打开串口：命令写错时不会去占用端口。适合在批处理或 CI 里判断退出码。

## 示例

```bash
IapCli --port COM3 ping
IapCli --port COM3 info
IapCli --port COM3 download App.hex --enter --reboot
IapCli --port COM3 bench --sizes 64,512
IapCli ports
```

## 为什么不是"同一个 exe 的命令行模式"

考虑过 WPF `AttachConsole` 方案，但 WinExe 从 cmd 启动时不会阻塞 cmd（脚本无法用 `&&` 串行执行），且输出重定向/管道拿不到。独立控制台 exe 的同步等待、退出码、重定向都正常，更适合脚本调用。

## 构建与发布

```bash
dotnet build
../IapGui/publish.sh     # 与 GUI 一起发布到 ../IapGui/dist/
```
