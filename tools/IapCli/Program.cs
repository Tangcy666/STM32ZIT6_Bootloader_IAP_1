using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using IapGui.Iap;

namespace IapCli;

/// <summary>
/// STM32H743 IAP 命令行客户端。
///
/// 与 GUI（IapGui.exe）共享同一份协议层源码（IapClient / IapImage / BenchService），
/// 因此帧格式、下载时序、错误判定完全一致；区别只在于输入输出走控制台。
///
/// 面向脚本与 AI 调用：
///   - 所有命令支持 --json，stdout 只输出一个 JSON 对象，错误也是 JSON；
///   - term 支持 --send / --send-hex / --expect 的非交互批处理，不依赖终端；
///   - 退出码：0 成功；1 运行时失败；2 参数错误；3 term --expect 超时未匹配。
/// </summary>
internal static class Program
{
    private const string DefaultPort = "COM3";
    private const int DefaultBaud = 460800;
    /// <summary>常用 USB 转串口最高 12 Mbps；超出范围在参数阶段拒绝，不让 .NET 抛出英文异常。</summary>
    private const int MaxBaud = 12_000_000;
    private const string Version = "1.0.0";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static int Main(string[] args)
    {
        // GBK(936) 需要显式注册 provider；.NET 10 已把程序集并入共享框架，但仍要这一步
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        bool json = args.Contains("--json");

        try
        {
            return Run(args, json);
        }
        catch (IapException ex)
        {
            return ErrorOut(ex.Message, json, 1);
        }
        catch (Exception ex)
        {
            // 端口不存在、被占用、无权限都走这里，不必让用户看堆栈
            return ErrorOut(ex.Message, json, 1);
        }
    }

    /// <summary>统一错误出口：json 模式输出 JSON 对象，普通模式写 stderr。</summary>
    private static int ErrorOut(string msg, bool json, int code)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = msg }, JsonOpts));
        }
        else
        {
            Console.Error.WriteLine($"错误：{msg}");
        }
        return code;
    }

    private static void JsonOut(object payload) =>
        Console.WriteLine(JsonSerializer.Serialize(payload, JsonOpts));

    private static int Run(string[] args, bool json)
    {
        int Fail(string msg) => ErrorOut(msg, json, 2);

        string port = DefaultPort;
        int baud = DefaultBaud;
        bool reboot = false;
        bool enter = false;
        string? sizes = null;
        string? eolArg = null;
        string encArg = "utf8";
        bool hexMode = false;
        bool tsMode = false;
        bool noecho = false;
        int? duration = null;
        var sends = new List<string>();
        var sendHexes = new List<byte[]>();
        string? expect = null;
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
                    if (json) JsonOut(new { ok = true, command = "version", result = Version });
                    else Console.WriteLine($"IapCli {Version}");
                    return 0;

                case "--json":
                    break;      // 已在 Main 预扫描；这里吞掉，避免被当成位置参数

                case "--port":
                    if (++i >= args.Length) return Fail("--port 缺少参数");
                    port = args[i];
                    break;

                case "--baud":
                    if (++i >= args.Length) return Fail("--baud 缺少参数");
                    if (!int.TryParse(args[i], out baud) || baud <= 0 || baud > MaxBaud)
                        return Fail($"波特率须为 1..{MaxBaud} 的整数（常用 115200 / 460800）");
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

                case "--eol":
                    if (++i >= args.Length) return Fail("--eol 缺少参数");
                    eolArg = args[i];
                    break;

                case "--enc":
                    if (++i >= args.Length) return Fail("--enc 缺少参数");
                    encArg = args[i];
                    break;

                case "--hex":
                    hexMode = true;
                    break;

                case "--ts":
                    tsMode = true;
                    break;

                case "--noecho":
                    noecho = true;
                    break;

                case "--duration":
                    if (++i >= args.Length) return Fail("--duration 缺少参数");
                    if (!int.TryParse(args[i], out int secs) || secs <= 0)
                        return Fail("--duration 须为正整数（秒）");
                    duration = secs;
                    break;

                case "--send":
                    if (++i >= args.Length) return Fail("--send 缺少参数");
                    sends.Add(args[i]);
                    break;

                case "--send-hex":
                    if (++i >= args.Length) return Fail("--send-hex 缺少参数");
                    if (!TryParseHexBytes(args[i], out byte[] hexBytes))
                        return Fail($"--send-hex 格式无效：{args[i]}（十六进制，空格可选，如 \"AA 55 00\"）");
                    sendHexes.Add(hexBytes);
                    break;

                case "--expect":
                    if (++i >= args.Length) return Fail("--expect 缺少参数");
                    expect = args[i];
                    break;

                default:
                    if (a.StartsWith('-') && a != "-")
                        return Fail($"未知选项：{a}（用 --help 查看用法）");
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
            string[] ports = IapClient.ListPorts();
            if (json)
            {
                JsonOut(new { ok = true, command = "ports", result = ports });
            }
            else if (ports.Length == 0)
            {
                Console.WriteLine("未发现串口");
            }
            else
            {
                foreach (string p in ports) Console.WriteLine(p);
            }
            return 0;
        }

        // 普通串口终端：不涉及 IAP 协议，直接开裸串口
        if (cmd is "term" or "terminal")
        {
            if (pos.Count > 1) return Fail("term 不接受额外参数");

            string eol = (eolArg ?? "").ToLowerInvariant();
            if (eolArg is not null && eol is not ("none" or "crlf" or "lf" or "cr"))
                return Fail($"--eol 无效：{eolArg}（可选 none/crlf/lf/cr）");

            string enc = encArg.ToLowerInvariant();
            if (enc is not ("utf8" or "gbk" or "ascii"))
                return Fail($"--enc 无效：{encArg}（可选 utf8/gbk/ascii）");

            return Term(new TermArgs
            {
                PortName = port,
                Baud = baud,
                EolArg = eolArg,
                EncName = enc,
                Hex = hexMode,
                Ts = tsMode,
                NoEcho = noecho,
                Json = json,
                Duration = duration,
                Sends = sends,
                SendHexes = sendHexes,
                Expect = expect,
            });
        }

        // 先把参数校验完，再打开串口：参数写错不该去占用端口
        List<(int Size, string Label)>? benchSizes = null;
        uint readAddr = 0;
        int readLen = 0;
        byte[]? downloadImg = null;
        switch (cmd)
        {
            case "ping":
            case "info":
            case "enter-boot":
            case "reboot":
                if (pos.Count > 1) return Fail($"{cmd} 不接受额外参数");
                break;
            case "download":
            {
                if (pos.Count < 2) return Fail("用法：IapCli download <file.hex|file.bin> [--reboot] [--enter]");
                if (pos.Count > 2) return Fail("download 只接受一个固件文件参数");
                string file = pos[1];
                if (!File.Exists(file)) return Fail($"文件不存在：{file}");
                if (!IapImage.IsSupported(file))
                {
                    string ext = Path.GetExtension(file);
                    return Fail($"不支持的文件类型 {(ext.Length == 0 ? "（无扩展名）" : ext)}" +
                                "（仅支持 .hex / .bin；若确为原始二进制，请把扩展名改为 .bin）");
                }
                try
                {
                    downloadImg = IapImage.Load(file);
                }
                catch (IapException ex)
                {
                    return Fail($"固件加载失败：{ex.Message}");
                }
                if (downloadImg.Length > IapProtocol.AppMaxSize)
                    return Fail($"镜像 {downloadImg.Length} B 超过上限 {IapProtocol.AppMaxSize} B");
                break;
            }
            case "read":
                if (pos.Count < 3) return Fail("用法：IapCli read <addr> <len>");
                if (!TryParseAddr(pos[1], out readAddr))
                    return Fail($"地址格式无效：{pos[1]}（十六进制，如 0x08020400）");
                if (!int.TryParse(pos[2], out readLen) || readLen <= 0 || readLen > 4096)
                    return Fail("长度须为 1..4096 的整数（设备单帧上限 32 B，CLI 自动分片）");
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
            return ErrorOut($"无法打开串口 {port} @ {baud}：{ex.Message}", json, 1);
        }

        using (dev)
        {
            // --enter 对只读类 IAP 命令同样生效：设备在跑 App 时先切入 Bootloader
            if (enter && cmd is "ping" or "info" or "read")
            {
                if (!EnsureBootloader(dev, json)) return 1;
            }

            switch (cmd)
            {
                case "ping":
                {
                    string ver = dev.Ping();
                    if (json) JsonOut(new { ok = true, command = "ping", result = ver });
                    else Console.WriteLine(ver);
                    return 0;
                }

                case "info":
                {
                    DeviceInfo info = dev.Info();
                    if (json)
                    {
                        JsonOut(new
                        {
                            ok = true,
                            command = "info",
                            result = new
                            {
                                @base = $"0x{info.Base:X8}",
                                max = info.Max,
                                max_kb = info.Max / 1024,
                                length = info.Length,
                                valid = info.IsValid,
                            },
                        });
                    }
                    else
                    {
                        Console.WriteLine($"base   = 0x{info.Base:X8}");
                        Console.WriteLine($"max    = 0x{info.Max:X8} ({info.Max / 1024} KB)");
                        Console.WriteLine($"length = 0x{info.Length:X8} ({info.Length} B)");
                        Console.WriteLine($"valid  = {(info.IsValid ? 1 : 0)}");
                    }
                    return 0;
                }

                case "enter-boot":
                {
                    if (json)
                    {
                        if (!dev.EnterBoot()) return ErrorOut("未能进入 Bootloader（请确认串口/波特率，或手动复位后在 800 ms 窗口内重试）", true, 1);
                        string? ver = null;
                        try { ver = dev.Ping(); } catch (IapException) { }
                        JsonOut(new { ok = true, command = "enter-boot", result = new { entered = true, version = ver } });
                    }
                    else
                    {
                        if (!dev.EnterBoot(m => Console.WriteLine(m)))
                        {
                            Console.Error.WriteLine("未能进入 Bootloader：请确认串口/波特率，或手动复位后在 800 ms 窗口内重试");
                            return 1;
                        }
                    }
                    return 0;
                }

                case "reboot":
                    dev.Reboot();
                    if (json) JsonOut(new { ok = true, command = "reboot", result = "reboot sent" });
                    else Console.WriteLine("reboot sent");
                    return 0;

                case "read":
                {
                    byte[] data = dev.Read(readAddr, readLen);
                    string hex = string.Join(" ", data.Select(b => b.ToString("X2")));
                    if (json)
                        JsonOut(new { ok = true, command = "read", result = new { addr = $"0x{readAddr:X8}", length = data.Length, hex } });
                    else
                        Console.WriteLine(hex);
                    return 0;
                }

                case "download":
                    return Download(dev, pos[1], downloadImg!, reboot, enter, json);

                case "bench":
                    return Bench(dev, benchSizes!, enter, json);
            }
        }

        return 0;
    }

    // ---------------------------------------------------------------- 普通串口终端

    private sealed class TermArgs
    {
        public required string PortName { get; init; }
        public required int Baud { get; init; }
        public string? EolArg { get; init; }
        public required string EncName { get; init; }
        public bool Hex { get; init; }
        public bool Ts { get; init; }
        public bool NoEcho { get; init; }
        public bool Json { get; init; }
        public int? Duration { get; init; }
        public required List<string> Sends { get; init; }
        public required List<byte[]> SendHexes { get; init; }
        public string? Expect { get; init; }
    }

    /// <summary>
    /// 普通串口终端：stdin ↔ 串口 直通，不解析任何协议。
    ///
    /// 三种形态，按参数自动选择：
    ///   批处理（面向脚本/AI）——给出 --send / --send-hex / --expect / --duration / --json 之一，
    ///       或 stdin 被重定向。发送指定内容，接收直到匹配 --expect 或超时，输出结果后退出，不读键盘。
    ///   交互（TTY）——无上述参数时，按键即发，串口数据实时打印，Ctrl+C 退出。
    ///   管道——stdin 重定向且无 --send：把 stdin 原样字节发出，再按 --duration（默认 1 秒）接收。
    /// </summary>
    private static int Term(TermArgs a)
    {
        bool stdinRedirected = Console.IsInputRedirected;
        bool hasSends = a.Sends.Count > 0 || a.SendHexes.Count > 0;
        bool batch = hasSends || a.Expect is not null || a.Duration is not null || a.Json || stdinRedirected;

        // 行尾默认：交互与 --send 用 CRLF；纯管道不追加（--eol 显式指定则一律服从）
        string eolName = a.EolArg ?? (batch && !hasSends ? "none" : "crlf");
        byte[] eol = eolName switch
        {
            "crlf" => new byte[] { 0x0D, 0x0A },
            "lf" => new byte[] { 0x0A },
            "cr" => new byte[] { 0x0D },
            _ => Array.Empty<byte>(),
        };

        Encoding enc = a.EncName switch
        {
            "gbk" => Encoding.GetEncoding(936),
            "ascii" => Encoding.ASCII,
            _ => new UTF8Encoding(false),
        };

        SerialPort sp;
        try
        {
            sp = new SerialPort(a.PortName, a.Baud, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 100,
                WriteTimeout = 1000,
                DtrEnable = false,      // 与 GUI 一致：不拉 DTR，避免打开端口时复位开发板
                RtsEnable = false,
            };
            sp.Open();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ErrorOut($"无法打开串口 {a.PortName} @ {a.Baud}：{ex.Message}", a.Json, 1);
        }

        using (sp)
        {
            using var cts = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                e.Cancel = true;     // 不让进程被直接终止，走正常清理
                cts.Cancel();
            };
            Console.CancelKeyPress += onCancel;

            try
            {
                Decoder dec = enc.GetDecoder();
                bool atLineStart = true;
                int hexCol = 0;

                // 显示收到的一批字节（仅非 JSON 路径使用）
                void DisplayRx(byte[] data)
                {
                    if (a.Ts)
                    {
                        if (!atLineStart)
                        {
                            Console.WriteLine();
                            hexCol = 0;
                            atLineStart = true;
                        }
                        Console.Write($"[{DateTime.Now:HH:mm:ss.fff}] ");
                        atLineStart = false;
                    }

                    if (a.Hex)
                    {
                        foreach (byte b in data)
                        {
                            Console.Write($"{b:X2} ");
                            hexCol++;
                            if (hexCol >= 16)
                            {
                                Console.WriteLine();
                                hexCol = 0;
                                atLineStart = true;
                            }
                        }
                    }
                    else
                    {
                        char[] chars = new char[data.Length + 2];
                        int n = dec.GetChars(data, 0, data.Length, chars, 0);
                        if (n > 0)
                        {
                            string s = new string(chars, 0, n);
                            Console.Write(s);
                            atLineStart = s[^1] == '\n';
                        }
                    }
                }

                return batch
                    ? RunBatch(sp, a, enc, eol, stdinRedirected, cts.Token, DisplayRx)
                    : RunInteractive(sp, a, enc, eol, cts.Token, DisplayRx);
            }
            catch (Exception ex)
            {
                return ErrorOut(ex.Message, a.Json, 1);
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
    }

    /// <summary>交互模式：键盘 ↔ 串口，Ctrl+C 退出。</summary>
    private static int RunInteractive(SerialPort sp, TermArgs a, Encoding enc, byte[] eol,
                                      CancellationToken ct, Action<byte[]> displayRx)
    {
        Console.Error.WriteLine($"已打开 {a.PortName} @ {a.Baud}，按 Ctrl+C 退出");

        byte[] buf = new byte[4096];
        while (!ct.IsCancellationRequested)
        {
            while (Console.KeyAvailable)
            {
                ConsoleKeyInfo k = Console.ReadKey(intercept: a.NoEcho);
                byte[] toSend = MapKey(k, eol, enc);
                if (toSend.Length > 0) sp.Write(toSend, 0, toSend.Length);
            }

            int avail = sp.BytesToRead;
            if (avail > 0)
            {
                int n = sp.Read(buf, 0, Math.Min(avail, buf.Length));
                if (n > 0) displayRx(buf.AsSpan(0, n).ToArray());
            }
            else
            {
                Thread.Sleep(5);
            }
        }

        return 0;
    }

    /// <summary>
    /// 批处理模式（面向脚本 / AI）：发送指定内容，接收直到 --expect 匹配或超时，然后返回。
    /// 不读键盘，可在无终端环境（CI、agent 工具调用）中运行。
    /// 退出码：0 正常；3 --expect 超时未匹配。
    /// </summary>
    private static int RunBatch(SerialPort sp, TermArgs a, Encoding enc, byte[] eol,
                                bool stdinRedirected, CancellationToken ct, Action<byte[]> displayRx)
    {
        int sent = 0;

        try
        {
            // 1) stdin 重定向：原样字节发出（不做文本解码，避免改动字节）
            if (stdinRedirected)
            {
                using Stream stdin = Console.OpenStandardInput();
                using var ms = new MemoryStream();
                stdin.CopyTo(ms);
                byte[] payload = ms.ToArray();
                if (payload.Length > 0)
                {
                    byte[] send = AppendEol(payload, eol);
                    sp.Write(send, 0, send.Length);
                    sent += send.Length;
                }
            }

            // 2) --send 文本：按编码转为字节并追加行尾
            foreach (string text in a.Sends)
            {
                byte[] send = AppendEol(enc.GetBytes(text), eol);
                sp.Write(send, 0, send.Length);
                sent += send.Length;
            }

            // 3) --send-hex 原始字节：不追加行尾
            foreach (byte[] raw in a.SendHexes)
            {
                sp.Write(raw, 0, raw.Length);
                sent += raw.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            return ErrorOut($"写入串口失败：{ex.Message}", a.Json, 1);
        }

        // 等待上限：--duration 优先；有 --expect 默认 3 秒，否则 1 秒
        double limit = a.Duration ?? (a.Expect is not null ? 3 : 1);

        var sw = Stopwatch.StartNew();
        byte[] buf = new byte[4096];
        using var rx = new MemoryStream();
        bool matched = false;

        // --expect 是"等到收到包含该文本为止"，边收边判，命中立即返回
        while (true)
        {
            if (ct.IsCancellationRequested) break;
            if (sw.Elapsed.TotalSeconds >= limit) break;

            int avail = sp.BytesToRead;
            if (avail > 0)
            {
                int n = sp.Read(buf, 0, Math.Min(avail, buf.Length));
                if (n > 0)
                {
                    rx.Write(buf, 0, n);

                    if (a.Expect is not null && enc.GetString(rx.ToArray()).Contains(a.Expect, StringComparison.Ordinal))
                    {
                        matched = true;
                        break;
                    }

                    if (rx.Length > 1_000_000) break;      // 接收上限保护
                }
            }
            else
            {
                Thread.Sleep(5);
            }
        }

        sw.Stop();

        byte[] received = rx.ToArray();
        string receivedText = enc.GetString(received);
        string receivedHex = BitConverter.ToString(received).Replace("-", " ");

        bool expectOk = a.Expect is null || matched;

        if (a.Json)
        {
            var result = new Dictionary<string, object?>
            {
                ["sent"] = sent,
                ["received"] = receivedText,
                ["received_hex"] = receivedHex,
                ["elapsed_ms"] = (int)sw.Elapsed.TotalMilliseconds,
            };
            if (a.Expect is not null) result["matched"] = matched;

            var payload = new Dictionary<string, object?>
            {
                ["ok"] = expectOk,
                ["command"] = "term",
                ["result"] = result,
            };
            if (!expectOk) payload["error"] = $"超时未匹配 expect：{a.Expect}";
            JsonOut(payload);
        }
        else
        {
            if (received.Length > 0) displayRx(received);
            if (!expectOk)
                Console.Error.WriteLine($"超时未匹配 expect：{a.Expect}（等待 {sw.Elapsed.TotalSeconds:F1}s）");
        }

        return expectOk ? 0 : 3;
    }

    private static byte[] AppendEol(byte[] payload, byte[] eol)
    {
        if (eol.Length == 0) return payload;
        byte[] result = new byte[payload.Length + eol.Length];
        Buffer.BlockCopy(payload, 0, result, 0, payload.Length);
        Buffer.BlockCopy(eol, 0, result, payload.Length, eol.Length);
        return result;
    }

    /// <summary>把一次按键映射为要发出的字节。功能键（方向键等，KeyChar 为 NUL）忽略。</summary>
    private static byte[] MapKey(ConsoleKeyInfo k, byte[] eol, Encoding enc)
    {
        if (k.Key == ConsoleKey.Enter) return eol;
        if (k.Key == ConsoleKey.Backspace) return new byte[] { 0x08 };
        if (k.KeyChar == '\0') return Array.Empty<byte>();
        return enc.GetBytes(new[] { k.KeyChar });
    }

    // ---------------------------------------------------------------- 命令实现

    private static int Download(IapClient dev, string file, byte[] img, bool reboot, bool enter, bool json)
    {
        // 固件已在打开串口前完成解析与校验：坏文件不会切入 Bootloader，也不会占用串口
        if (enter && !EnsureBootloader(dev, json)) return 1;

        uint crc = IapImage.CrcWithBlankHeader(img);
        int sectors = IapImage.SectorCount(img.Length);

        if (!json)
            Console.WriteLine($"image {img.Length} B, crc32=0x{crc:X8}, erase {sectors} sector(s)");

        DownloadResult r = DownloadService.Run(dev, img, json ? null : new ConsoleProgress());

        bool rebooted = false;
        if (reboot)
        {
            dev.Reboot();
            rebooted = true;
        }

        if (json)
        {
            JsonOut(new
            {
                ok = true,
                command = "download",
                result = new
                {
                    file,
                    bytes = r.Total,
                    crc32 = $"0x{r.Crc:X8}",
                    erase_s = Math.Round(r.EraseSeconds, 2),
                    transfer_s = Math.Round(r.TransferSeconds, 2),
                    verify_s = Math.Round(r.VerifySeconds, 2),
                    total_s = Math.Round(r.ElapsedSeconds, 2),
                    kb_per_s = Math.Round(r.KbPerSecond, 1),
                    rebooted,
                },
            });
        }
        else
        {
            Console.WriteLine($"完成：合计 {r.ElapsedSeconds:F1}s"
                            + $"（擦除 {r.EraseSeconds:F1}s，传输 {r.TransferSeconds:F1}s，校验 {r.VerifySeconds:F1}s），"
                            + $"{r.KbPerSecond:F1} KB/s");
            if (rebooted) Console.WriteLine("reboot sent");
        }

        return 0;
    }

    private static int Bench(IapClient dev, List<(int Size, string Label)> chosen, bool enter, bool json)
    {
        if (enter && !EnsureBootloader(dev, json)) return 1;

        if (!json)
        {
            Console.WriteLine("注意：测速会用合成镜像覆盖 App 区，结束后请重新下载真实固件。");
            Console.WriteLine();
            // 表头用英文：中文在等宽终端里占两列，按字符补齐会错位
            Console.WriteLine($"{"Size",-10}{"Sectors",8}{"Erase(s)",10}{"Transfer(s)",12}{"Verify(s)",10}{"Total(s)",10}{"KB/s",10}");
        }

        var rows = new List<object>();
        foreach (var (size, label) in chosen)
        {
            BenchRow row = BenchService.RunOne(dev, size, label);

            if (json)
            {
                rows.Add(new
                {
                    label = row.Label,
                    bytes = row.Bytes,
                    sectors = row.Sectors,
                    erase_s = Math.Round(row.EraseSeconds, 2),
                    transfer_s = Math.Round(row.TransferSeconds, 2),
                    verify_s = Math.Round(row.VerifySeconds, 2),
                    total_s = Math.Round(row.TotalSeconds, 2),
                    kb_per_s = Math.Round(row.KbPerSecond, 1),
                });
            }
            else
            {
                Console.WriteLine($"{row.Label,-10}{row.Sectors,8}{row.EraseSeconds,10:F2}"
                                + $"{row.TransferSeconds,12:F2}{row.VerifySeconds,10:F2}"
                                + $"{row.TotalSeconds,10:F2}{row.KbPerSecond,10:F1}");
            }
        }

        if (json) JsonOut(new { ok = true, command = "bench", result = rows });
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

    /// <summary>确认设备在 Bootloader；若在 App（PING 回 tag=AP）或未响应，发 CMD 0x40 切入。</summary>
    private static bool EnsureBootloader(IapClient dev, bool json = false)
    {
        try
        {
            if (dev.PingInfo().IsBootloader) return true;
            // App 直接应答了 PING（tag=AP）：需要切入 Bootloader
        }
        catch (IapException)
        {
            // 无响应或仅回显，继续尝试切入
        }

        if (!json) Console.WriteLine("设备不在 Bootloader，正在切入…");
        if (dev.EnterBoot(json ? null : m => Console.WriteLine(m))) return true;

        ErrorOut("无法进入 Bootloader：请确认串口/波特率，或手动复位后在 800 ms 窗口内重试", json, 1);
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
        return uint.TryParse(t, NumberStyles.HexNumber, null, out addr);
    }

    /// <summary>解析 --send-hex：允许空格/逗号/连字符分隔与 0x 前缀，单字节必须两位。</summary>
    private static bool TryParseHexBytes(string text, out byte[] data)
    {
        data = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(text)) return false;

        var bytes = new List<byte>();
        foreach (string tok in text.Split(new[] { ' ', '\t', ',', ';', ':', '-' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string t = tok.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? tok[2..] : tok;
            if (t.Length == 0 || t.Length % 2 != 0) return false;

            for (int i = 0; i < t.Length; i += 2)
            {
                if (!byte.TryParse(t.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                    return false;
                bytes.Add(b);
            }
        }

        if (bytes.Count == 0) return false;
        data = bytes.ToArray();
        return true;
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"""
            IapCli {Version} — STM32H743 IAP 命令行客户端

            用法：
              IapCli [--port COM3] [--baud 460800] [--json] <命令> [参数]

            IAP 命令（设备须在 Bootloader 或配合 --enter）：
              ping [--enter]                握手：BL 回 "BL version .. tag=BL"，
                                            App 回 "App version .. tag=AP"（App 直接响应）
              info [--enter]                查询设备信息（基址 / 容量 / 已装长度 / 镜像有效）
              enter-boot                    让运行中的 App 切入 Bootloader
              reboot                        重启设备（等待约 1 s 回到 App，若镜像有效）
              download <file> [--reboot] [--enter]
                                            下载 .hex / .bin；--enter 先切入 Bootloader，
                                            --reboot 完成后重启
              read <addr> <len> [--enter]   读内存/Flash，addr 为十六进制（如 0x08020400）；
                                            len 1..4096，自动按设备上限 32 B/帧分片
              bench [--sizes 64,128,512] [--enter]
                                            分尺寸测速（会用合成镜像覆盖 App 区）

            普通串口终端：
              term [选项]                   裸串口收发，不解析协议
                --send <text>               发送一行文本（默认追加 CRLF，可重复）
                --send-hex <hex>            发送原始字节，如 "AA 55 00"（不追加行尾，可重复）
                --expect <text>             等到收到包含该文本为止；超时退出码 3
                --duration <sec>            最长等待秒数（默认：有 --expect 时 3，否则 1）
                --eol none|crlf|lf|cr       行尾（默认：交互/--send 为 crlf，纯管道为 none）
                --enc utf8|gbk|ascii        编码（默认 utf8）
                --hex                       接收以十六进制显示
                --ts                        接收标注时间戳
                --noecho                    交互模式下不本地回显按键（由设备回显）
                无上述参数且 stdin 为终端时进入交互模式（Ctrl+C 退出）；
                stdin 被重定向时把 stdin 字节发出再接收。

            其他：
              ports                         列出可用串口
              -h, --help                    显示本帮助
              --version                     显示版本

            全局选项：
              --port <name>   串口名，默认 {DefaultPort}
              --baud <rate>   波特率，默认 {DefaultBaud}（1..{MaxBaud}）
              --enter         设备在跑 App 时先切入 Bootloader（ping/info/read/download/bench 可用）
              --json          输出单个 JSON 对象到 stdout（错误也是 JSON），便于机器解析

            行为说明：
              - 设备在跑 App 时：PING / REBOOT / ENTER_BOOT 由 App 直接响应，因此 ping 返回
                "App version 1.0 tag=AP"，reboot 直接重启回 App；info/read/download/bench 仍需
                Bootloader（App 仅回显请求帧，CLI 会提示未处于 Bootloader），加 --enter 自动切入。
              - --enter 对 ping/info/read/download/bench 生效：App 应答 tag=AP 时会先切入 Bootloader。
              - download 仅支持 .hex（含 .ihx/.ihex）与 .bin；其他扩展名按参数错误拒绝，
                不再默认按 raw bin 烧写。固件在打开串口前完成解析，坏文件不会切入 Bootloader。
              - READ 只校验长度、不校验地址：未编程 Flash 读回 0xFF；读未映射地址可能令设备无响应。

            退出码：0 成功；1 运行时失败；2 参数错误（含未知选项、不支持的文件类型、固件解析失败）；
                    3 term --expect 超时未匹配

            示例：
              IapCli --port COM3 ping
              IapCli --port COM3 --json ping
              IapCli --port COM3 reboot
              IapCli --port COM3 download App.hex --enter --reboot
              IapCli --port COM3 bench --sizes 64,512 --json
              IapCli --port COM3 term --send "AT+RST" --expect OK --duration 5 --json
              IapCli --port COM3 term --send-hex "AA 55 00 00 40 00 00 A1 0C" --duration 1
              IapCli --port COM3 term                    (交互模式)
            """);
    }

    /// <summary>下载进度：交互终端用 \r 原地刷新，重定向时按 25% 档跨越打印。</summary>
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
