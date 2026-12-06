using System.IO;
using System.Text.Json;

namespace IapGui.Settings;

/// <summary>
/// 用户偏好，持久化到 %LOCALAPPDATA%\IapGui\settings.json。
///
/// 设计原则：**只保存可重建的界面状态，不保存任何设备侧信息**。
/// 读写失败一律静默降级为默认值——配置损坏不应阻止程序启动。
/// </summary>
public sealed class AppSettings
{
    /// <summary>上次使用的功能页，取值 "Download" 或 "Terminal"。</summary>
    public string LastMode { get; set; } = "Download";

    /// <summary>上次使用的串口名，如 "COM3"。空串表示交由自动选择。</summary>
    public string Port { get; set; } = string.Empty;

    /// <summary>上次使用的波特率。与下载共用同一个下拉列表。</summary>
    public int Baud { get; set; } = 460800;

    /// <summary>串口终端发送后是否清空输入框。默认清空，便于连续输入。</summary>
    public bool ClearInputAfterSend { get; set; } = true;

    /// <summary>串口终端发送行尾：0 无 / 1 CRLF / 2 LF / 3 CR。默认 CRLF。</summary>
    public int EolIndex { get; set; } = 1;

    /// <summary>接收区是否在每批数据前标注到达时间。默认关闭。</summary>
    public bool ShowTimestamp { get; set; }

    /// <summary>接收区字体大小（pt）。范围 8–24，默认 12。</summary>
    public double ReceiveFontSize { get; set; } = 12;

    /// <summary>发送区是否默认显示快捷指令面板。默认关闭（单条输入）。</summary>
    public bool SendModeQuick { get; set; }

    /// <summary>快捷指令内容。数量不足时由界面补齐空槽。</summary>
    public List<QuickCommandData> QuickCommands { get; set; } = new();

    /// <summary>配置缺失时的补全：解析为 null 时给空列表，避免上层判空。</summary>
    public void Normalize()
    {
        QuickCommands ??= new List<QuickCommandData>();
        foreach (QuickCommandData q in QuickCommands)
        {
            q.Text ??= string.Empty;
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IapGui");

    public static string FilePath => Path.Combine(Dir, "settings.json");

    /// <summary>读取配置。文件缺失、损坏、字段非法均返回默认值，不抛异常。</summary>
    public static AppSettings Load()
    {
        AppSettings s;
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath))
                ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }

        // 规范化：非法取值回落到默认，避免上层到处判空
        if (s.LastMode is not ("Download" or "Terminal")) s.LastMode = "Download";
        if (s.Baud <= 0) s.Baud = 460800;
        if (s.EolIndex is < 0 or > 3) s.EolIndex = 1;
        if (s.ReceiveFontSize is < 8 or > 24) s.ReceiveFontSize = 12;
        s.Port ??= string.Empty;
        s.Normalize();
        return s;
    }

    /// <summary>写回配置。失败时静默忽略（例如目录只读），不影响使用。</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { /* 配置写不进去不该打断用户操作 */ }
    }
}

/// <summary>
/// 快捷指令的持久化形态。与界面模型 <see cref="Terminal.QuickCommand"/> 分开，
/// 避免把 INotifyPropertyChanged 这类界面关注点带进配置层。
/// </summary>
public sealed class QuickCommandData
{
    public string Text { get; set; } = string.Empty;
    public bool Hex { get; set; }
}
