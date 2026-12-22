using System.IO.Ports;

namespace IapGui.Iap;

/// <summary>
/// 协议常量。**必须与 tools/iap_host.py 保持一致**：
/// 帧格式 AA 55 | SEQ(2,LE) | CMD(1) | LEN(2,LE) | PAYLOAD | CRC16(2,LE)，
/// CRC16-CCITT-FALSE 覆盖 SEQ..PAYLOAD。
/// 改动协议时两个客户端都要改，否则会出现"GUI 能下、脚本不能下"的分裂。
/// </summary>
public static class IapProtocol
{
    public const byte Head0 = 0xAA;
    public const byte Head1 = 0x55;
    public const byte RspFlag = 0x80;

    public const byte CmdPing = 0x01;
    public const byte CmdInfo = 0x02;
    public const byte CmdBegin = 0x10;
    public const byte CmdData = 0x11;
    public const byte CmdEnd = 0x12;
    public const byte CmdAbort = 0x13;
    public const byte CmdRead = 0x20;
    public const byte CmdReboot = 0x30;
    public const byte CmdEnterBoot = 0x40;

    public const uint AppBase = 0x08020000;
    public const int AppMaxSize = 15 * 0x20000;
    public const int HdrOffset = 0x400;
    public const int HdrSize = 32;

    /// <summary>每帧数据长度，对应固件 IAP_DATA_MAX=2048（帧总载 2052）。</summary>
    public const int Chunk = 2048;

    /// <summary>设备 READ 单帧上限（BL handle_read 校验 1..32）；客户端按此自动分片。</summary>
    public const int ReadChunk = 32;

    /// <summary>编程块，与擦除扇区等大；也是块边界对齐的单位。</summary>
    public const int Block = 0x20000;

    /// <summary>ACK 超时，需覆盖 128 KB 块编程（约 410-820 ms）。</summary>
    public const int AckTimeoutMs = 1500;
    public const double BeginTimeoutPerSector = 3.0;
    public const int Retry = 3;

    /// <summary>CRC16-CCITT-FALSE（多项式 0x1021，初值 0xFFFF）。</summary>
    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }
        }
        return crc;
    }

    /// <summary>CRC32-IEEE（反射多项式 0xEDB88320）。</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }
        return ~crc;
    }
}

public sealed class IapException : Exception
{
    public IapException(string message) : base(message) { }
}

public sealed class DeviceInfo
{
    public uint Base { get; init; }
    public uint Max { get; init; }
    public uint Length { get; init; }
    public uint Valid { get; init; }
    public bool IsValid => Valid != 0;
}

/// <summary>
/// PING 应答：版本号 + 2 字节标签。
/// BL 回 "BL"；App 端口模块回 "AP"（见 App/myCode/Software/iap_app_port.c）。
/// </summary>
public sealed class PingInfo
{
    public int Version { get; init; }
    public string Tag { get; init; } = "";

    public bool IsBootloader => Tag == "BL";
    public bool IsApp => Tag == "AP";

    public override string ToString()
    {
        string kind = Tag switch
        {
            "BL" => "BL",
            "AP" => "App",
            _ => "Device",
        };
        return $"{kind} version {Version >> 8}.{Version & 0xFF} tag={Tag}";
    }
}

/// <summary>
/// 串口 IAP 客户端。串口读写全部异步，绝不在 UI 线程阻塞。
///
/// 端口所有权有两种模式：
///   默认构造（端口名 + 波特率）自行创建并关闭端口；
///   注入构造（传入 SerialPort）不拥有端口——端口由主窗口统一管理，
///   便于与串口终端共用同一个端口实例，切换功能时无需关闭再打开。
/// </summary>
public sealed class IapClient : IDisposable
{
    private const int EchoGraceMs = 250;
    private readonly SerialPort _port;
    private readonly bool _ownsPort;
    private ushort _seq = 1;
    private readonly byte[] _rx = new byte[64 * 1024];
    private int _rxLen;

    public string PortName { get; }
    public int BaudRate { get; }
    public bool IsOpen => _port.IsOpen;

    public IapClient(string portName, int baudRate)
    {
        _port = CreatePort(portName, baudRate);
        _ownsPort = true;
        PortName = portName;
        BaudRate = baudRate;

        _port.Open();
        _port.DiscardInBuffer();
    }

    /// <summary>在调用方已打开的端口上工作，不负责关闭它。</summary>
    public IapClient(SerialPort port)
    {
        _port = port;
        _ownsPort = false;
        PortName = port.PortName;
        BaudRate = port.BaudRate;

        if (!_port.IsOpen) _port.Open();
    }

    /// <summary>串口参数集中在一处定义，端口无论由谁创建都保持一致。</summary>
    private static SerialPort CreatePort(string portName, int baudRate) =>
        new(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 50,
            WriteTimeout = 1000,
            DtrEnable = false,
            RtsEnable = false,
        };

    public void Dispose()
    {
        // 只关闭自己创建的端口。注入的端口由持有方关闭，
        // 否则切换到终端功能后端口会被这里误关。
        if (!_ownsPort) return;

        try
        {
            if (_port.IsOpen) _port.Close();
        }
        catch { /* 关闭失败不影响退出 */ }
        _port.Dispose();
    }

    // ---------------------------------------------------------------- 帧收发

    private ushort SendFrame(byte cmd, ReadOnlySpan<byte> payload)
    {
        ushort seq = _seq;
        _seq = (ushort)((_seq + 1) & 0xFFFF);

        int total = 2 + 5 + payload.Length + 2;
        byte[] frame = new byte[total];
        frame[0] = IapProtocol.Head0;
        frame[1] = IapProtocol.Head1;
        frame[2] = (byte)(seq & 0xFF);
        frame[3] = (byte)(seq >> 8);
        frame[4] = cmd;
        frame[5] = (byte)(payload.Length & 0xFF);
        frame[6] = (byte)(payload.Length >> 8);
        payload.CopyTo(frame.AsSpan(7));

        ushort crc = IapProtocol.Crc16(frame.AsSpan(2, 5 + payload.Length));
        frame[total - 2] = (byte)(crc & 0xFF);
        frame[total - 1] = (byte)(crc >> 8);

        _port.DiscardInBuffer();
        _rxLen = 0;
        _port.Write(frame, 0, total);
        return seq;
    }

    /// <summary>按需读取，返回一帧（seq, cmd, payload）；超时返回 null。</summary>
    private (ushort Seq, byte Cmd, byte[] Payload)? ReadFrame(int timeoutMs, CancellationToken ct)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();

            // 先看内部缓冲：同一批到达的数据里可能已有多帧
            // （App 会先回显请求帧再发应答），不依赖串口里还有新字节
            if (TryExtract(out var buffered)) return buffered;

            // 关键：先读"当前已到达"的字节。若用 Read(buf, 0, N) 等满 N 字节，
            // 每帧都要白等一个 ReadTimeout（Python 版实测差 3 倍）。
            int avail = _port.BytesToRead;
            if (avail > 0)
            {
                if (_rxLen + avail > _rx.Length) _rxLen = 0;   // 溢出保护
                int n = _port.Read(_rx, _rxLen, Math.Min(avail, _rx.Length - _rxLen));
                _rxLen += n;

                if (TryExtract(out var frame)) return frame;
            }
            else
            {
                Thread.Sleep(2);
            }
        }
        return null;
    }

    private bool TryExtract(out (ushort Seq, byte Cmd, byte[] Payload) result)
    {
        result = default;
        while (_rxLen >= 7)
        {
            // 找帧头
            if (_rx[0] != IapProtocol.Head0 || _rx[1] != IapProtocol.Head1)
            {
                int shift = 1;
                while (shift < _rxLen &&
                       !(_rx[shift] == IapProtocol.Head0 &&
                         shift + 1 < _rxLen && _rx[shift + 1] == IapProtocol.Head1))
                {
                    shift++;
                }
                Buffer.BlockCopy(_rx, shift, _rx, 0, _rxLen - shift);
                _rxLen -= shift;
                continue;
            }

            int len = _rx[5] | (_rx[6] << 8);
            int total = 2 + 5 + len + 2;
            if (_rxLen < total) return false;      // 等更多数据

            ushort crcRx = (ushort)(_rx[7 + len] | (_rx[8 + len] << 8));
            ushort crcCalc = IapProtocol.Crc16(_rx.AsSpan(2, 5 + len));

            ushort seq = (ushort)(_rx[2] | (_rx[3] << 8));
            byte cmd = _rx[4];
            byte[] payload = new byte[len];
            Buffer.BlockCopy(_rx, 7, payload, 0, len);

            Buffer.BlockCopy(_rx, total, _rx, 0, _rxLen - total);
            _rxLen -= total;

            if (crcCalc != crcRx) continue;        // 校验失败，丢弃继续找
            result = (seq, cmd, payload);
            return true;
        }
        return false;
    }

    /// <summary>发命令并等应答；NAK 抛 IapException。</summary>
    public byte[] Request(byte cmd, byte[]? payload = null, int timeoutMs = IapProtocol.AckTimeoutMs,
                          CancellationToken ct = default)
    {
        payload ??= Array.Empty<byte>();
        string lastErr = "无响应";

        for (int attempt = 0; attempt < IapProtocol.Retry; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            ushort seq = SendFrame(cmd, payload);

            // App 运行时会原样回显串口收到的字节，所以可能先解析到主机自己的请求帧
            // （seq 相同、cmd 无应答位、负载相同）。若 App 同时实现了协议应答（PING/REBOOT），
            // 真实应答紧跟回显到达：跳过回显继续读。只有宽限期内仍无真实应答，
            // 才判定为"仅在回显的 App"，给出可操作提示而不是误报帧不匹配。
            bool sawEcho = false;
            (ushort Seq, byte Cmd, byte[] Payload)? got = null;
            while (true)
            {
                var frame = ReadFrame(sawEcho ? EchoGraceMs : timeoutMs, ct);
                if (frame is null) break;

                var (fseq, fcmd, fpl) = frame.Value;
                if (fseq == seq && fcmd == cmd && fpl.AsSpan().SequenceEqual(payload))
                {
                    sawEcho = true;
                    continue;
                }
                got = frame;
                break;
            }

            if (got is null)
            {
                if (sawEcho)
                {
                    throw new IapException(
                        "设备未处于 Bootloader：收到请求帧回显（App 正在运行）。" +
                        "请先执行 enter-boot，或对命令加 --enter");
                }
                lastErr = "无响应";
                continue;
            }

            var (rseq, rcmd, rpl) = got.Value;

            if (rseq != seq || rcmd != (byte)(cmd | IapProtocol.RspFlag))
            {
                lastErr = $"帧不匹配：期望 seq={seq} cmd=0x{(byte)(cmd | IapProtocol.RspFlag):X2}，" +
                          $"收到 seq={rseq} cmd=0x{rcmd:X2}";
                continue;
            }

            // NAK：长度 5（err + extra(4)）。PING/INFO 的正常应答长度固定（4/16）；
            // READ 的成功应答是原始数据，可能恰好 5 B，故由 ReadOnce 按长度判定。
            // 其余命令的正常应答不会是 5 B，因此不依赖 err 字节即可识别所有错误码。
            if (rpl.Length == 5 && cmd != IapProtocol.CmdPing
                && cmd != IapProtocol.CmdInfo && cmd != IapProtocol.CmdRead)
            {
                throw NackException(cmd, rpl);
            }
            return rpl;
        }

        if (lastErr == "无响应")
        {
            throw new IapException(
                $"命令 0x{cmd:X2} 失败：无响应（设备可能未在 Bootloader，或串口/波特率不正确；" +
                "请先执行 enter-boot 或加 --enter）");
        }
        throw new IapException($"命令 0x{cmd:X2} 失败：{lastErr}");
    }

    /// <summary>把设备的 5 字节 NAK（err + extra(4)）转成可读异常。</summary>
    private static IapException NackException(byte cmd, byte[] rpl)
    {
        byte err = rpl[0];
        uint extra = BitConverter.ToUInt32(rpl, 1);
        string name = err switch
        {
            0x01 => "参数错误",
            0x02 => "状态错误",
            0x03 => "CRC 校验失败",
            0x04 => "Flash 操作失败",
            0x05 => "偏移不连续",
            _ => "未知错误",
        };
        string hint = cmd == IapProtocol.CmdRead ? "；READ 单帧长度须为 1..32 字节" : "";
        return new IapException($"NAK err=0x{err:X2}（{name}） extra=0x{extra:X8}{hint}");
    }

    // ---------------------------------------------------------------- 命令

    public PingInfo PingInfo()
    {
        byte[] pl = Request(IapProtocol.CmdPing);
        if (pl.Length != 4)
        {
            if (pl.Length == 5) throw NackException(IapProtocol.CmdPing, pl);
            throw new IapException($"PING 应答长度异常：期望 4 B，收到 {pl.Length} B");
        }
        return new PingInfo
        {
            Version = (pl[0] << 8) | pl[1],
            Tag = System.Text.Encoding.ASCII.GetString(pl, 2, 2),
        };
    }

    /// <summary>PING 并格式化为可读字符串：BL 返回 "BL version .. tag=BL"，App 返回 "App version .. tag=AP"。</summary>
    public string Ping() => PingInfo().ToString();

    public DeviceInfo Info()
    {
        byte[] pl = Request(IapProtocol.CmdInfo);
        if (pl.Length != 16)
        {
            if (pl.Length == 5) throw NackException(IapProtocol.CmdInfo, pl);
            throw new IapException($"INFO 应答长度异常：期望 16 B，收到 {pl.Length} B");
        }
        return new DeviceInfo
        {
            Base = BitConverter.ToUInt32(pl, 0),
            Max = BitConverter.ToUInt32(pl, 4),
            Length = BitConverter.ToUInt32(pl, 8),
            Valid = BitConverter.ToUInt32(pl, 12),
        };
    }

    public uint Begin(uint total, uint crc, int sectors, CancellationToken ct)
    {
        var payload = new byte[8];
        BitConverter.GetBytes(total).CopyTo(payload, 0);
        BitConverter.GetBytes(crc).CopyTo(payload, 4);
        int timeout = (int)(5000 + sectors * IapProtocol.BeginTimeoutPerSector * 1000);
        byte[] pl = Request(IapProtocol.CmdBegin, payload, timeout, ct);
        return BitConverter.ToUInt32(pl, 0);
    }

    public uint Data(uint offset, ReadOnlySpan<byte> chunk, CancellationToken ct)
    {
        byte[] payload = new byte[4 + chunk.Length];
        BitConverter.GetBytes(offset).CopyTo(payload, 0);
        chunk.CopyTo(payload.AsSpan(4));
        byte[] pl = Request(IapProtocol.CmdData, payload, IapProtocol.AckTimeoutMs, ct);
        return BitConverter.ToUInt32(pl, 0);
    }

    public void End(uint crc, CancellationToken ct)
    {
        byte[] payload = new byte[4];
        BitConverter.GetBytes(crc).CopyTo(payload, 0);
        Request(IapProtocol.CmdEnd, payload, 10000, ct);
    }

    /// <summary>
    /// 读内存/Flash。设备单帧上限 32 B，这里自动按 32 B 分片并拼接，调用方可一次读任意长度。
    /// 设备只校验长度、不校验地址：未编程 Flash 读回 0xFF，读未映射地址可能令设备无响应。
    /// </summary>
    public byte[] Read(uint addr, int len)
    {
        if (len <= 0) throw new IapException("读长度须为正整数");

        byte[] result = new byte[len];
        int done = 0;
        while (done < len)
        {
            int n = Math.Min(IapProtocol.ReadChunk, len - done);
            byte[] pl = ReadOnce((uint)(addr + (uint)done), n);
            Buffer.BlockCopy(pl, 0, result, done, n);
            done += n;
        }
        return result;
    }

    /// <summary>单个 READ 请求（len 须为 1..32）。</summary>
    private byte[] ReadOnce(uint addr, int len)
    {
        byte[] payload = new byte[6];
        BitConverter.GetBytes(addr).CopyTo(payload, 0);
        BitConverter.GetBytes((ushort)len).CopyTo(payload, 4);
        byte[] rpl = Request(IapProtocol.CmdRead, payload);

        if (rpl.Length != len)
        {
            // 正常 1..32 的请求不会收到 NAK；走到这里说明设备返回了异常应答
            if (rpl.Length == 5) throw NackException(IapProtocol.CmdRead, rpl);
            throw new IapException($"读应答长度不符：请求 {len} B，收到 {rpl.Length} B");
        }
        return rpl;
    }

    /// <summary>
    /// 重启：发命令后等待 BL 启动窗口（800 ms）结束，使设备复位后自动回到 App（若镜像有效）。
    /// 否则紧跟着的下一条命令可能落进 Bootloader 启动窗口而把设备留在升级模式。
    /// </summary>
    public void Reboot()
    {
        SendFrame(IapProtocol.CmdReboot, ReadOnlySpan<byte>.Empty);
        Thread.Sleep(1000);
    }

    /// <summary>请求 App 切到 Bootloader（无应答），随后轮询 PING 确认标签为 BL。</summary>
    public bool EnterBoot(Action<string>? log = null, CancellationToken ct = default)
    {
        SendFrame(IapProtocol.CmdEnterBoot, ReadOnlySpan<byte>.Empty);
        Thread.Sleep(900);
        for (int i = 0; i < 8; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                PingInfo p = PingInfo();
                if (!p.IsBootloader)
                {
                    // 仍由 App 应答（tag=AP）：复位尚未完成，继续等
                    Thread.Sleep(250);
                    continue;
                }
                log?.Invoke($"已进入 Bootloader: {p}");
                return true;
            }
            catch (IapException)
            {
                Thread.Sleep(250);
            }
        }
        return false;
    }

    public static string[] ListPorts() =>
        SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
}
