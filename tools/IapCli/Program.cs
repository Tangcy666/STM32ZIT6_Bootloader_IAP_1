using IapGui.Iap;

namespace IapCli;

/// <summary>
/// STM32H743 IAP 命令行客户端。
///
/// 与 GUI（IapGui.exe）共享同一份协议层源码（IapClient / IapImage / BenchService），
/// 因此帧格式、下载时序、错误判定完全一致；区别只在于输入输出走控制台。
///
/// 退出码：0 成功；1 运行时失败（无响应、下载失败等）；2 参数错误。
/// </summary>
internal static class Program
{
    private const string DefaultPort = "COM3";
    private const int DefaultBaud = 460800;
    private const string Version = "1.0.0";

    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (IapException ex)
        {
            Console.Error.WriteLine($"错误：{ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            // 端口不存在、被占用、无权限都走这里，不必让用户看堆栈
            Console.Error.WriteLine($"错误：{ex.Message}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        string port = DefaultPort;
        int baud = DefaultBaud;
        bool reboot = false;
        bool enter = false;
        string? sizes = null;
        var pos = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "-h":
                case "--help":
                case "help":
                    PrintHelp();
                    return 0;

                case "--version":
                    Console.WriteLine($"IapCli {Version}");
                    return 0;

                case "--port":
                    if (++i >= args.Length) return Fail("--port 缺少参数");
                    port = args[i];
                    break;

                case "--baud":
                    if (++i >= args.Length) return Fail("--baud 缺少参数");
                    if (!int.TryParse(args[i], out baud) || baud <= 0)
                        return Fail("--baud 必须是正整数");
                    break;

                case "--reboot":
                    reboot = true;
                    break;

                case "--enter":
                    enter = true;
                    break;

                case "--sizes":
                    if (++i >= args.Length) return Fail("--sizes 缺少参数");
                    sizes = args[i];
                    break;

                default:
                    pos.Add(a);
                    break;
            }
        }

        if (pos.Count == 0)
        {
            PrintHelp();
            return 2;
        }

        string cmd = pos[0].ToLowerInvariant();

        if (cmd == "ports")
        {
            ListPorts();
            return 0;
        }

        // 先把参数校验完，再打开串口：参数写错不该去占用端口
        List<(int Size, string Label)>? benchSizes = null;
        uint readAddr = 0;
        int readLen = 0;
        switch (cmd)
        {
            case "ping":
            case "info":
            case "enter-boot":
            case "reboot":
                if (pos.Count > 1) return Fail($"{cmd} 不接受额外参数");
                break;
            case "download":
                if (pos.Count < 2) return Fail("用法：IapCli download <file.hex|file.bin> [--reboot] [--enter]");
                if (!File.Exists(pos[1])) return Fail($"文件不存在：{pos[1]}");
                break;
            case "read":
                if (pos.Count < 3) return Fail("用法：IapCli read <addr> <len>");
                if (!TryParseAddr(pos[1], out readAddr))
                    return Fail($"地址格式无效：{pos[1]}（十六进制，如 0x08020400）");
                if (!int.TryParse(pos[2], out readLen) || readLen <= 0 || readLen > 4096)
                    return Fail("长度须为 1..4096 的整数");
                break;
            case "bench":
                if (!TryBuildBenchSizes(sizes, out benchSizes, out string sizeErr))
                    return Fail(sizeErr);
                break;
            default:
                return Fail($"未知命令：{pos[0]}（用 --help 查看用法）");
        }

        IapClient dev;
        try
        {
            dev = new IapClient(port, baud);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"错误：无法打开串口 {port} @ {baud}：{ex.Message}");
            return 1;
        }

        using (dev)
        {
            switch (cmd)
            {
                case "ping":
                    Console.WriteLine(dev.Ping());
                    return 0;

                case "info":
                {
                    DeviceInfo info = dev.Info();
                    Console.WriteLine($"base   = 0x{info.Base:X8}");
                    Console.WriteLine($"max    = 0x{info.Max:X8} ({info.Max / 1024} KB)");
                    Console.WriteLine($"length = 0x{info.Length:X8} ({info.Length} B)");
                    Console.WriteLine($"valid  = {(info.IsValid ? 1 : 0)}");
                    return 0;
                }

                case "enter-boot":
                    if (!dev.EnterBoot(m => Console.WriteLine(m)))
                    {
                        Console.Error.WriteLine("未能进入 Bootloader：请确认串口/波特率，或手动复位后在 800 ms 窗口内重试");
                        return 1;
                    }
                    return 0;

                case "reboot":
                    dev.Reboot();
                    Console.WriteLine("reboot sent");
                    return 0;

                case "read":
                {
                    byte[] data = dev.Read(readAddr, (ushort)readLen);
                    Console.WriteLine(string.Join(" ", data.Select(b => b.ToString("X2"))));
                    return 0;
                }

                case "download":
                    return Download(dev, pos[1], reboot, enter);

                case "bench":
                    return Bench(dev, benchSizes!, enter);
            }
        }

        return 0;
    }

    // ---------------------------------------------------------------- 命令实现

    private static int Download(IapClient dev, string file, bool reboot, bool enter)
    {
        if (enter && !EnsureBootloader(dev)) return 1;

        byte[] img = IapImage.Load(file);
        if (img.Length > IapProtocol.AppMaxSize)
            return Fail($"镜像 {img.Length} B 超过上限 {IapProtocol.AppMaxSize} B");

        uint crc = IapImage.CrcWithBlankHeader(img);
        int sectors = IapImage.SectorCount(img.Length);
        Console.WriteLine($"image {img.Length} B, crc32=0x{crc:X8}, erase {sectors} sector(s)");

        DownloadResult r = DownloadService.Run(dev, img, new ConsoleProgress());
        Console.WriteLine($"完成：合计 {r.ElapsedSeconds:F1}s"
                        + $"（擦除 {r.EraseSeconds:F1}s，传输 {r.TransferSeconds:F1}s，校验 {r.VerifySeconds:F1}s），"
                        + $"{r.KbPerSecond:F1} KB/s");

        if (reboot)
        {
            dev.Reboot();
            Console.WriteLine("reboot sent");
        }

        return 0;
    }

    private static int Bench(IapClient dev, List<(int Size, string Label)> chosen, bool enter)
    {
        if (enter && !EnsureBootloader(dev)) return 1;

        Console.WriteLine("注意：测速会用合成镜像覆盖 App 区，结束后请重新下载真实固件。");
        Console.WriteLine();
        // 表头用英文：中文在等宽终端里占两列，按字符补齐会错位
        Console.WriteLine($"{"Size",-10}{"Sectors",8}{"Erase(s)",10}{"Transfer(s)",12}{"Verify(s)",10}{"Total(s)",10}{"KB/s",10}");

        foreach (var (size, label) in chosen)
        {
            BenchRow row = BenchService.RunOne(dev, size, label);
            Console.WriteLine($"{row.Label,-10}{row.Sectors,8}{row.EraseSeconds,10:F2}"
                            + $"{row.TransferSeconds,12:F2}{row.VerifySeconds,10:F2}"
                            + $"{row.TotalSeconds,10:F2}{row.KbPerSecond,10:F1}");
        }

        return 0;
    }

    /// <summary>解析 --sizes（逗号分隔的 KB 数）；留空则用 BenchService 的全部预设。</summary>
    private static bool TryBuildBenchSizes(string? sizes,
                                           out List<(int Size, string Label)> list,
                                           out string error)
    {
        list = new List<(int Size, string Label)>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(sizes))
        {
            list.AddRange(BenchService.Presets);
            return true;
        }

        foreach (string part in sizes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, out int kb) || kb <= 0)
            {
                error = $"尺寸无效：{part}";
                return false;
            }

            int bytes = kb * 1024;
            if (bytes > IapProtocol.AppMaxSize)
            {
                error = $"{kb} KB 超过上限 {IapProtocol.AppMaxSize / 1024} KB";
                return false;
            }

            list.Add((bytes, $"{kb} KB"));
        }

        if (list.Count == 0)
        {
            error = "--sizes 不能为空";
            return false;
        }

        return true;
    }

    /// <summary>确认设备在 Bootloader；不在则发 CMD 0x40 切入。</summary>
    private static bool EnsureBootloader(IapClient dev)
    {
        try
        {
            dev.Ping();
            return true;
        }
        catch (IapException)
        {
            // 不在 BL，继续尝试切入
        }

        Console.WriteLine("设备不在 Bootloader，正在切入…");
        if (dev.EnterBoot(m => Console.WriteLine(m))) return true;

        Console.Error.WriteLine("无法进入 Bootloader：请确认串口/波特率，或手动复位后在 800 ms 窗口内重试");
        return false;
    }

    private static void ListPorts()
    {
        string[] ports = IapClient.ListPorts();
        if (ports.Length == 0)
        {
            Console.WriteLine("未发现串口");
            return;
        }
        foreach (string p in ports) Console.WriteLine(p);
    }

    private static bool TryParseAddr(string text, out uint addr)
    {
        string t = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        return uint.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out addr);
    }

    private static int Fail(string msg)
    {
        Console.Error.WriteLine($"错误：{msg}");
        return 2;
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"""
            IapCli {Version} — STM32H743 IAP 命令行客户端

            用法：
              IapCli [--port COM3] [--baud 460800] <命令> [参数]

            命令：
              ping                          握手，打印 Bootloader 版本
              info                          查询设备信息（基址 / 容量 / 已装长度 / 镜像有效）
              enter-boot                    让运行中的 App 切入 Bootloader
              reboot                        重启设备
              download <file> [--reboot] [--enter]
                                            下载 .hex / .bin；--enter 先切入 Bootloader，
                                            --reboot 完成后重启
              read <addr> <len>             读 Flash，addr 为十六进制（如 0x08020400）
              bench [--sizes 64,128,512] [--enter]
                                            分尺寸测速（会用合成镜像覆盖 App 区）
              ports                         列出可用串口

            全局选项：
              --port <name>   串口名，默认 {DefaultPort}
              --baud <rate>   波特率，默认 {DefaultBaud}
              -h, --help      显示本帮助
              --version       显示版本

            退出码：0 成功；1 运行时失败；2 参数错误

            示例：
              IapCli --port COM3 ping
              IapCli --port COM3 download App.hex --enter --reboot
              IapCli --port COM3 bench --sizes 64,512
            """);
    }

    /// <summary>下载进度：交互终端用 \r 原地刷新，重定向时只在里程碑各打一行。</summary>
    private sealed class ConsoleProgress : IProgress<DownloadProgress>
    {
        private int _lastPct = -1;
        private int _lastBucket = -1;
        private bool _inline;

        public void Report(DownloadProgress p)
        {
            switch (p.Phase)
            {
                case "erase":
                    Console.WriteLine(p.Message);
                    break;

                case "transfer":
                    int pct = (int)p.Percent;
                    if (pct == _lastPct) break;
                    _lastPct = pct;

                    if (Console.IsOutputRedirected)
                    {
                        // 按 25% 一档判断"跨档"，不能要求 pct 恰好等于 25/50/75：
                        // 每帧约 4~5%，常常直接跳过整点
                        int bucket = pct / 25;
                        if (bucket != _lastBucket)
                        {
                            _lastBucket = bucket;
                            Console.WriteLine($"  {p.Done}/{p.Total} B ({pct}%)");
                        }
                    }
                    else
                    {
                        Console.Write($"\r  {p.Done}/{p.Total} B ({pct}%)");
                        _inline = true;
                    }
                    break;

                case "verify":
                    if (_inline)
                    {
                        Console.WriteLine();
                        _inline = false;
                    }
                    Console.WriteLine("校验整包 CRC32 并写入镜像头…");
                    break;
            }
        }
    }
}
