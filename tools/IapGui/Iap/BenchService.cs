namespace IapGui.Iap;

/// <summary>单次测速结果。</summary>
public sealed class BenchRow
{
    public required string Label { get; init; }
    public int Bytes { get; init; }
    public int Sectors { get; init; }
    public double EraseSeconds { get; init; }
    public double TransferSeconds { get; init; }
    public double VerifySeconds { get; init; }
    public double TotalSeconds { get; init; }
    public double KbPerSecond => TransferSeconds <= 0 ? 0 : Bytes / 1024.0 / TransferSeconds;
}

/// <summary>
/// 分尺寸测速。与 tools/iap_bench.py 的行为一致：
/// 用合成镜像（非真实固件）跑完整下载流程，记录各阶段耗时。
/// **注意：会覆盖 App 区，测完必须重新下载真实固件。**
/// </summary>
public static class BenchService
{
    /// <summary>预设尺寸（字节, 显示标签）。</summary>
    public static readonly (int Size, string Label)[] Presets =
    {
        (16 * 1024,   "16 KB"),
        (64 * 1024,   "64 KB"),
        (128 * 1024,  "128 KB"),
        (256 * 1024,  "256 KB"),
        (512 * 1024,  "512 KB"),
        (1024 * 1024, "1 MB"),
        (1920 * 1024, "1920 KB"),
    };

    /// <summary>
    /// 生成合成镜像。内容用确定性的伪随机填充，头区置 0xFF，
    /// 保证 CRC 与 MCU 端算法对得上，同时避免全 0/全 FF 造成的不真实压缩或擦除优化。
    /// </summary>
    public static byte[] MakeImage(int size)
    {
        var img = new byte[size];
        for (int i = 0; i < size; i++)
            img[i] = (byte)((i * 7 + 0x5A) & 0xFF);

        // 头区按 0xFF 参与 CRC（与 IapImage.CrcWithBlankHeader 的处理一致）
        int end = Math.Min(size, IapProtocol.HdrOffset + IapProtocol.HdrSize);
        for (int i = IapProtocol.HdrOffset; i < end; i++)
            img[i] = 0xFF;

        return img;
    }

    /// <summary>跑一个尺寸，返回该尺寸的统计。</summary>
    public static BenchRow RunOne(IapClient dev, int size, string label,
                                  IProgress<DownloadProgress>? progress = null,
                                  CancellationToken ct = default)
    {
        byte[] img = MakeImage(size);
        var r = DownloadService.Run(dev, img, progress, ct);
        return new BenchRow
        {
            Label = label,
            Bytes = size,
            Sectors = IapImage.SectorCount(size),
            EraseSeconds = r.EraseSeconds,
            TransferSeconds = r.TransferSeconds,
            VerifySeconds = r.VerifySeconds,
            TotalSeconds = r.ElapsedSeconds,
        };
    }
}
