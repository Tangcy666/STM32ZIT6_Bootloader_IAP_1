using System.IO;
using System.Globalization;

namespace IapGui.Iap;

/// <summary>
/// 镜像加载与整包 CRC。**与 tools/iap_host.py 的 load_image/crc_with_blank_header 对齐**。
/// </summary>
public static class IapImage
{
    /// <summary>读取 .hex 或 .bin，返回从 AppBase 起的镜像（空洞填 0xFF）。</summary>
    public static byte[] Load(string path)
    {
        return path.EndsWith(".hex", StringComparison.OrdinalIgnoreCase)
            ? LoadHex(path)
            : File.ReadAllBytes(path);
    }

    private static byte[] LoadHex(string path)
    {
        var mem = new SortedDictionary<uint, byte>();
        uint baseAddr = 0;

        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] != ':') continue;

            byte[] rec;
            try { rec = Convert.FromHexString(line.Substring(1)); }
            catch (FormatException) { continue; }

            if (rec.Length < 5) continue;
            int count = rec[0];
            uint addr = (uint)((rec[1] << 8) | rec[2]);
            byte type = rec[3];
            if (rec.Length < 4 + count) continue;

            switch (type)
            {
                case 0x00:  // 数据
                    for (int i = 0; i < count; i++)
                        mem[baseAddr + addr + (uint)i] = rec[4 + i];
                    break;
                case 0x02:  // 扩展段地址
                    baseAddr = (uint)(((rec[4] << 8) | rec[5]) << 4);
                    break;
                case 0x04:  // 扩展线性地址
                    baseAddr = (uint)(((rec[4] << 8) | rec[5]) << 16);
                    break;
            }
        }

        if (mem.Count == 0)
            throw new IapException("hex 中没有数据记录");

        uint lo = mem.Keys.First();
        uint hi = mem.Keys.Last();

        if (lo != IapProtocol.AppBase)
            throw new IapException(
                $"镜像起始 0x{lo:X8} 不是 App 基址 0x{IapProtocol.AppBase:X8}，请检查链接地址");

        var img = new byte[hi - lo + 1];
        Array.Fill(img, (byte)0xFF);
        foreach (var kv in mem)
            img[kv.Key - lo] = kv.Value;
        return img;
    }

    /// <summary>整包 CRC32：镜像头 32 B 按 0xFF 参与（与 MCU 端一致）。</summary>
    public static uint CrcWithBlankHeader(byte[] img)
    {
        if (img.Length <= IapProtocol.HdrOffset + IapProtocol.HdrSize)
            return IapProtocol.Crc32(img);

        var buf = (byte[])img.Clone();
        Array.Fill(buf, (byte)0xFF, IapProtocol.HdrOffset, IapProtocol.HdrSize);
        return IapProtocol.Crc32(buf);
    }

    public static int SectorCount(int total) =>
        Math.Max(1, (total + 0x1FFFF) / 0x20000);

    public static string HumanSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / 1024.0 / 1024.0:F2} MB";
    }
}

public sealed class DownloadProgress
{
    /// <summary>erase | transfer | verify | done</summary>
    public string Phase { get; init; } = "";
    public long Done { get; init; }
    public long Total { get; init; }
    public double ElapsedSeconds { get; init; }
    public string Message { get; init; } = "";

    public double Percent => Total <= 0 ? 0 : Math.Clamp(Done * 100.0 / Total, 0, 100);
}

public sealed class DownloadResult
{
    public int Total { get; init; }
    public uint Crc { get; init; }
    public double EraseSeconds { get; init; }
    public double TransferSeconds { get; init; }
    public double VerifySeconds { get; init; }
    public double ElapsedSeconds { get; init; }
    public double KbPerSecond => TransferSeconds <= 0 ? 0 : Total / 1024.0 / TransferSeconds;
}

/// <summary>
/// 下载流程：擦除 → 逐帧传输 → 整包校验并写头。
/// 与 iap_host.download() 的步骤和时序统计一一对应。
/// </summary>
public static class DownloadService
{
    public static DownloadResult Run(IapClient dev, byte[] img,
                                     IProgress<DownloadProgress>? progress = null,
                                     CancellationToken ct = default)
    {
        int total = img.Length;
        if (total > IapProtocol.AppMaxSize)
            throw new IapException($"镜像 {total} 字节超过上限 {IapProtocol.AppMaxSize}");

        uint crc = IapImage.CrcWithBlankHeader(img);
        int sectors = IapImage.SectorCount(total);

        progress?.Report(new DownloadProgress
        {
            Phase = "erase", Total = total,
            Message = $"擦除 {sectors} 个扇区…",
        });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        uint erased = dev.Begin((uint)total, crc, sectors, ct);
        double eraseSec = sw.Elapsed.TotalSeconds;

        progress?.Report(new DownloadProgress
        {
            Phase = "erase", Total = total, Done = 0, ElapsedSeconds = eraseSec,
            Message = $"擦除完成（{eraseSec:F1}s，{erased} 扇区）",
        });

        int off = 0;
        sw.Restart();
        int lastReported = -1;

        while (off < total)
        {
            ct.ThrowIfCancellationRequested();

            // 单帧不跨 128 KB 块边界
            int n = Math.Min(IapProtocol.Chunk, total - off);
            n = Math.Min(n, IapProtocol.Block - (off % IapProtocol.Block));

            uint acked = dev.Data((uint)off, img.AsSpan(off, n), ct);
            off = acked != 0 ? (int)acked : off + n;

            int pct = off * 100 / total;
            if (pct != lastReported)
            {
                lastReported = pct;
                progress?.Report(new DownloadProgress
                {
                    Phase = "transfer", Done = off, Total = total,
                    ElapsedSeconds = sw.Elapsed.TotalSeconds,
                    Message = $"传输 {pct}%",
                });
            }
        }
        double transferSec = sw.Elapsed.TotalSeconds;

        progress?.Report(new DownloadProgress
        {
            Phase = "verify", Done = total, Total = total, ElapsedSeconds = transferSec,
            Message = "校验整包 CRC32 并写入镜像头…",
        });

        sw.Restart();
        dev.End(crc, ct);
        double verifySec = sw.Elapsed.TotalSeconds;

        var result = new DownloadResult
        {
            Total = total,
            Crc = crc,
            EraseSeconds = eraseSec,
            TransferSeconds = transferSec,
            VerifySeconds = verifySec,
            ElapsedSeconds = eraseSec + transferSec + verifySec,
        };

        progress?.Report(new DownloadProgress
        {
            Phase = "done", Done = total, Total = total, ElapsedSeconds = result.ElapsedSeconds,
            Message = $"完成：传输 {transferSec:F1}s，校验 {verifySec:F1}s，合计 {result.ElapsedSeconds:F1}s",
        });

        return result;
    }
}
