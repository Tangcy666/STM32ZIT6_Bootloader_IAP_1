using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace IapGui.Terminal;

/// <summary>
/// 普通串口终端。只负责界面与编解码，串口读写由 <see cref="SerialTerminal"/> 承担。
///
/// 数据路径（关键设计）：
///   读线程 → ConcurrentQueue&lt;byte[]&gt; → 50 ms 定时器批量取出 → 一次性 AppendText。
/// 不在读线程里碰 UI，也不逐包 AppendText：460800 满速下每包都刷新会让界面线程饱和。
///
/// 生命周期：Attach() 绑定通道并启动刷新，Detach() 解绑并停止。
/// 同一时刻只绑定一个通道；串口切换由主窗口负责关闭旧对象、新建新对象。
/// </summary>
public partial class TerminalView : UserControl
{
    /// <summary>接收区字符上限。超出后裁掉前 1/4，避免 TextBox 越用越卡。</summary>
    private const int MaxChars = 200_000;

    /// <summary>原始字节缓存上限，用于切换视图/编码时重渲染。</summary>
    private const int RawKeep = 64 * 1024;

    private const int FlushIntervalMs = 50;

    /// <summary>快捷指令槽位数。固定 8 个，空槽也照样显示，填上即用。</summary>
    private const int QuickSlots = 8;

    private readonly ConcurrentQueue<(byte[] Data, DateTime At)> _rxQueue = new();
    private readonly List<byte> _raw = new(RawKeep);
    private readonly ObservableCollection<QuickCommand> _quick = new();
    private readonly DispatcherTimer _flushTimer;
    private readonly DispatcherTimer _errTimer;
    private readonly DispatcherTimer _wheelTimer;

    /// <summary>接收区内部的 ScrollViewer，用于像素级滚动与跟随状态判断。</summary>
    private ScrollViewer? _rxScroll;

    /// <summary>滚轮缓动的目标偏移。</summary>
    private double _wheelTarget;

    /// <summary>是否跟随末尾。用户手动向上滚动后置 false，滚回底部自动恢复。</summary>
    private bool _followTail = true;

    private SerialTerminal? _term;
    private Encoding _enc = new UTF8Encoding(false);
    private Decoder _dec;
    private bool _hexView;
    private bool _trimNotified;
    private bool _atLineStart = true;   // 光标是否在行首，决定本地回显要不要先补换行
    private bool _quickMode;
    private bool _suppressQuickNotify;  // 载入配置期间不要回写配置
    private int _hexCol;            // HEX 视图的行内列号，用于跨批次保持 16 字节对齐
    private int _shownChars;        // 已显示的字符数，避免频繁读 TextBox.Text
    private long _rxBytes;
    private long _txBytes;

    /// <summary>快捷指令内容变化。主窗口据此做防抖保存，避免每次按键都写盘。</summary>
    public event Action? QuickCommandsChanged;

    public TerminalView()
    {
        InitializeComponent();
        _dec = _enc.GetDecoder();

        CmbEncoding.ItemsSource = new[] { "UTF-8", "GBK", "ASCII" };
        CmbEncoding.SelectedIndex = 0;

        CmbEol.ItemsSource = new[] { "无", "CRLF (\\r\\n)", "LF (\\n)", "CR (\\r)" };
        CmbEol.SelectedIndex = 1;

        // 固定槽位：建满 8 个，空槽也占位，填上即是一键发送项
        LstQuick.ItemsSource = _quick;
        for (int i = 1; i <= QuickSlots; i++)
        {
            var cmd = new QuickCommand(i);
            cmd.PropertyChanged += (_, _) =>
            {
                if (!_suppressQuickNotify) QuickCommandsChanged?.Invoke();
            };
            _quick.Add(cmd);
        }

        _flushTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(FlushIntervalMs),
        };
        _flushTimer.Tick += OnFlushTick;

        _errTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _errTimer.Tick += (_, _) => { TxtSendError.Text = ""; _errTimer.Stop(); };

        // 滚轮缓动：16 ms 一帧，逐帧逼近目标偏移
        _wheelTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _wheelTimer.Tick += OnWheelTick;

        Loaded += OnLoaded;

        UpdateCounts();
    }

    /// <summary>模板加载后才能取到内部的 ScrollViewer，因此在这里挂滚动相关事件。</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _rxScroll = TxtRx.Template.FindName("PART_ContentHost", TxtRx) as ScrollViewer;
        if (_rxScroll is null) return;

        TxtRx.PreviewMouseWheel += OnRxMouseWheel;
        _rxScroll.ScrollChanged += OnRxScrollChanged;
    }

    // ---------------------------------------------------------------- 通道绑定

    /// <summary>绑定一个已打开的串口通道。</summary>
    public void Attach(SerialTerminal term)
    {
        Detach();

        _term = term;
        term.DataReceived += OnData;
        _flushTimer.Start();

        TxtHint.Text = $"Enter 发送，Shift+Enter 换行    {term.PortName} @ {term.BaudRate}";
        TxtTx.Focus();
    }

    /// <summary>解绑通道。已显示的内容保留，未处理的队列丢弃，避免下次连接混入旧数据。</summary>
    public void Detach()
    {
        if (_term is not null)
        {
            _term.DataReceived -= OnData;
            _term = null;
        }

        _flushTimer.Stop();
        while (_rxQueue.TryDequeue(out _)) { }

        TxtHint.Text = "Enter 发送，Shift+Enter 换行（未连接串口）";
    }

    /// <summary>清空接收区与统计。</summary>
    public void Clear()
    {
        _rxQueue.Clear();
        _raw.Clear();
        TxtRx.Clear();
        _dec.Reset();
        _hexCol = 0;
        _shownChars = 0;
        _atLineStart = true;
        _rxBytes = 0;
        _trimNotified = false;
        TxtTrimHint.Visibility = Visibility.Collapsed;
        _followTail = true;
        _wheelTarget = 0;
        _wheelTimer.Stop();
        UpdateCounts();
    }

    /// <summary>读线程回调，只入队。时间在到达时记录，刷新时再取就失去意义。</summary>
    private void OnData(byte[] data) => _rxQueue.Enqueue((data, DateTime.Now));

    // ---------------------------------------------------------------- 刷新

    private void OnFlushTick(object? sender, EventArgs e)
    {
        if (_rxQueue.IsEmpty) return;

        var sb = new StringBuilder(4096);
        while (_rxQueue.TryDequeue(out var item))
        {
            _rxBytes += item.Data.Length;
            RememberRaw(item.Data);

            if (ChkTimestamp.IsChecked == true)
            {
                // 时间戳另起一行：否则流式数据（无换行、或 HEX 未满 16 字节）里
                // 时间戳会夹在两条记录中间，既读不清时间也读不清数据
                if (!_atLineStart)
                {
                    sb.Append('\n');
                    _hexCol = 0;
                }
                sb.Append('[').Append(item.At.ToString("HH:mm:ss.fff")).Append("] ");
            }

            AppendTo(sb, item.Data);
        }

        if (sb.Length == 0) return;

        TxtRx.AppendText(sb.ToString());
        _shownChars += sb.Length;
        _atLineStart = sb[^1] == '\n';

        EnforceCap();
        if (ChkAutoScroll.IsChecked == true && _followTail) ScrollToTail();
        UpdateCounts();
    }

    private void AppendTo(StringBuilder sb, byte[] data)
    {
        if (_hexView) AppendHex(sb, data);
        else sb.Append(DecodeText(data));
    }

    /// <summary>
    /// 用同一个 Decoder 实例解码。解码器保留跨包状态，
    /// 否则一个 3 字节的 UTF-8 汉字被拆到两个读批次时会显示成两个 �。
    /// </summary>
    private string DecodeText(byte[] data)
    {
        // UTF-8/GBK 下每个字节最多产出 1 个 char，多留 2 个位置给代理对
        char[] chars = new char[data.Length + 2];
        int n = _dec.GetChars(data, 0, data.Length, chars, 0);
        return n == 0 ? string.Empty : new string(chars, 0, n);
    }

    private void AppendHex(StringBuilder sb, byte[] data)
    {
        foreach (byte b in data)
        {
            sb.Append(b.ToString("X2"));
            _hexCol++;
            if (_hexCol >= 16) { sb.Append('\n'); _hexCol = 0; }
            else sb.Append(' ');
        }
    }

    private void RememberRaw(byte[] data)
    {
        _raw.AddRange(data);
        int extra = _raw.Count - RawKeep;
        if (extra > 0) _raw.RemoveRange(0, extra);
    }

    /// <summary>超出字符上限时裁掉前 1/4，尽量切在换行处。</summary>
    private void EnforceCap()
    {
        if (_shownChars <= MaxChars) return;

        string t = TxtRx.Text;
        int cut = t.Length / 4;
        int nl = t.IndexOf('\n', cut);
        if (nl >= 0 && nl - cut < 200) cut = nl + 1;

        TxtRx.Text = t[cut..];
        _shownChars = TxtRx.Text.Length;
        _atLineStart = t[^1] == '\n';

        if (!_trimNotified)
        {
            _trimNotified = true;
            TxtTrimHint.Visibility = Visibility.Visible;
        }
    }

    // ---------------------------------------------------------------- 视图与编码

    private void OnViewText(object sender, RoutedEventArgs e) => SetHexView(false);

    private void OnViewHex(object sender, RoutedEventArgs e) => SetHexView(true);

    private void SetHexView(bool hex)
    {
        _hexView = hex;
        BtnViewText.IsChecked = !hex;
        BtnViewHex.IsChecked = hex;
        Rerender();
    }

    private void OnEncodingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TxtRx is null) return;   // 构造期间 ItemsSource 赋值也会触发一次

        Encoding enc;
        try
        {
            enc = (CmbEncoding.SelectedIndex) switch
            {
                1 => Encoding.GetEncoding(936),                 // GBK，需在 App 启动时注册 CodePages provider
                2 => Encoding.ASCII,
                _ => new UTF8Encoding(false),
            };
        }
        catch
        {
            enc = new UTF8Encoding(false);
        }

        _enc = enc;
        _dec = enc.GetDecoder();
        Rerender();   // 历史内容按新编码重解释，避免同一区域混用两种编码
    }

    /// <summary>按当前视图与编码，用缓存字节重建接收区。</summary>
    private void Rerender()
    {
        TxtRx.Clear();
        _dec.Reset();
        _hexCol = 0;
        _shownChars = 0;
        _atLineStart = true;

        byte[] all = _raw.ToArray();
        if (all.Length == 0) return;

        var sb = new StringBuilder(all.Length * 2);
        AppendTo(sb, all);
        TxtRx.AppendText(sb.ToString());
        _shownChars = sb.Length;
        _atLineStart = sb[^1] == '\n';

        if (ChkAutoScroll.IsChecked == true && _followTail) ScrollToTail();
    }

    // ---------------------------------------------------------------- 发送

    private void OnSend(object sender, RoutedEventArgs e) => SendCurrent();

    private void OnTxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;   // Shift+Enter 换行
        e.Handled = true;
        SendCurrent();
    }

    private void SendCurrent()
    {
        byte[] payload;
        if (ChkHexSend.IsChecked == true)
        {
            if (!TryParseHex(TxtTx.Text, out payload, out string err))
            {
                ShowSendError(err);
                return;
            }
        }
        else
        {
            payload = _enc.GetBytes(TxtTx.Text);
        }

        SendBytes(payload, clearInput: true);
    }

    /// <summary>快捷槽位一键发送：按该条自己的 HEX 标记解析，行尾沿用共用设置。</summary>
    private void OnQuickSend(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: QuickCommand cmd }) return;

        if (string.IsNullOrWhiteSpace(cmd.Text))
        {
            ShowSendError($"指令 {cmd.Number} 为空");
            return;
        }

        byte[] payload;
        if (cmd.Hex)
        {
            if (!TryParseHex(cmd.Text, out payload, out string err))
            {
                ShowSendError($"指令 {cmd.Number}：{err}");
                return;
            }
        }
        else
        {
            payload = _enc.GetBytes(cmd.Text);
        }

        SendBytes(payload, clearInput: false);   // 快捷槽的内容要保持，便于重复点击
    }

    /// <summary>
    /// 发送字节的唯一出口：追加行尾、写端口、计数、本地回显。
    /// 单条与快捷两种模式都走这里，避免两条路径的反馈行为不一致。
    /// </summary>
    private void SendBytes(byte[] payload, bool clearInput)
    {
        // 不要静默返回：发送没反应时必须说清原因，否则用户会以为程序坏了
        if (_term is null || !_term.IsOpen)
        {
            ShowSendError("未连接串口，请先点「连接」");
            return;
        }

        byte[] eol = EolBytes();
        byte[] frame = new byte[payload.Length + eol.Length];
        Buffer.BlockCopy(payload, 0, frame, 0, payload.Length);
        Buffer.BlockCopy(eol, 0, frame, payload.Length, eol.Length);

        if (frame.Length == 0)
        {
            ShowSendError("没有内容可发送（内容为空且行尾为「无」）");
            return;
        }

        try
        {
            _term.Send(frame);
            _txBytes += frame.Length;
            UpdateCounts();
            ShowSendError(string.Empty);
            AppendLocalEcho(frame);

            // 清空输入框：否则按 Enter 后框里内容不变，用户会以为没发出去
            if (clearInput && ChkClearAfterSend.IsChecked == true) TxtTx.Clear();
        }
        catch (Exception ex)
        {
            ShowSendError($"发送失败：{ex.Message}");
        }
    }

    private byte[] EolBytes() => CmbEol.SelectedIndex switch
    {
        1 => new byte[] { 0x0D, 0x0A },
        2 => new byte[] { 0x0A },
        3 => new byte[] { 0x0D },
        _ => Array.Empty<byte>(),
    };

    // ---------------------------------------------------------------- 发送模式

    private void OnModeSingle(object sender, RoutedEventArgs e) => SetSendMode(false);

    private void OnModeQuick(object sender, RoutedEventArgs e) => SetSendMode(true);

    /// <summary>发送区是否处于快捷指令模式。</summary>
    public bool IsQuickMode => _quickMode;

    public void SetSendMode(bool quick)
    {
        _quickMode = quick;
        BtnModeSingle.IsChecked = !quick;
        BtnModeQuick.IsChecked = quick;
        PanelSingle.Visibility = quick ? Visibility.Collapsed : Visibility.Visible;
        PanelQuick.Visibility = quick ? Visibility.Visible : Visibility.Collapsed;

        if (!quick && IsLoaded) TxtTx.Focus();
    }

    // ---------------------------------------------------------------- 快捷指令存取

    public void LoadQuickCommands(IReadOnlyList<IapGui.Settings.QuickCommandData> items)
    {
        _suppressQuickNotify = true;
        try
        {
            for (int i = 0; i < _quick.Count; i++)
            {
                _quick[i].Text = i < items.Count ? items[i].Text : string.Empty;
                _quick[i].Hex = i < items.Count && items[i].Hex;
            }
        }
        finally
        {
            _suppressQuickNotify = false;
        }
    }

    public List<IapGui.Settings.QuickCommandData> GetQuickCommands() =>
        _quick.Select(q => new IapGui.Settings.QuickCommandData
        {
            Text = q.Text,
            Hex = q.Hex,
        }).ToList();

    /// <summary>
    /// 在接收区追加一行本地回显，用 → 标出，便于确认数据确实写给了端口。
    /// **不写入 _raw 缓存**：它不是接收数据，切换视图时不该被重新渲染成对端数据。
    /// </summary>
    private void AppendLocalEcho(byte[] data)
    {
        if (ChkShowTx.IsChecked != true) return;

        var sb = new StringBuilder();

        // 另起一行：接收数据未必以换行结尾（文本流无换行、HEX 行未凑满 16 字节时尤其明显），
        // 不补换行就会接在上一行末尾，把两条记录粘成一条。
        if (!_atLineStart)
        {
            sb.Append('\n');
            _hexCol = 0;      // 视觉上已换行，HEX 的 16 字节对齐从新行重新计
        }

        sb.Append("→ ");

        if (_hexView)
        {
            for (int i = 0; i < data.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(data[i].ToString("X2"));
            }
        }
        else
        {
            // 独立解码，不能借用接收流的 Decoder，否则会打乱它跨包保留的字节状态
            sb.Append(_enc.GetString(data)
                          .Replace("\r\n", "\\r\\n")
                          .Replace("\r", "\\r")
                          .Replace("\n", "\\n")
                          .Replace("\0", "\\0"));
        }

        sb.Append('\n');
        _atLineStart = true;

        TxtRx.AppendText(sb.ToString());
        _shownChars += sb.Length;
        EnforceCap();
        if (ChkAutoScroll.IsChecked == true && _followTail) ScrollToTail();
    }

    /// <summary>
    /// 宽松解析 HEX 文本：允许空格、逗号、分号、冒号、连字符分隔，允许 0x 前缀，
    /// 也允许不加分隔的连续串（如 414243）。任一字节非法即整体拒绝，不发送半截数据。
    /// </summary>
    private static bool TryParseHex(string text, out byte[] data, out string error)
    {
        data = Array.Empty<byte>();
        error = string.Empty;

        string[] tokens = text.Split(
            new[] { ' ', '\t', '\r', '\n', ',', ';', ':', '-' },
            StringSplitOptions.RemoveEmptyEntries);

        var bytes = new List<byte>(tokens.Length);
        foreach (string token in tokens)
        {
            string t = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? token[2..] : token;
            if (t.Length == 0) continue;

            if (t.Length % 2 != 0)
            {
                error = $"「{token}」位数为奇数";
                return false;
            }

            for (int i = 0; i < t.Length; i += 2)
            {
                if (!byte.TryParse(t.AsSpan(i, 2), NumberStyles.HexNumber,
                                   CultureInfo.InvariantCulture, out byte b))
                {
                    error = $"「{token}」不是合法十六进制";
                    return false;
                }
                bytes.Add(b);
            }
        }

        if (bytes.Count == 0)
        {
            error = "没有可发送的字节";
            return false;
        }

        data = bytes.ToArray();
        return true;
    }

    private void ShowSendError(string msg)
    {
        TxtSendError.Text = msg;
        _errTimer.Stop();
        if (msg.Length > 0) _errTimer.Start();
    }

    // ---------------------------------------------------------------- 平滑滚动

    private void OnRxMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_rxScroll is null) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;   // Shift 留给横向滚动

        e.Handled = true;                    // 接管默认的"一次跳几行"

        // 每格约 2 行高度，并随字号缩放；默认步进是 3 行，字号大时跳变更明显
        double step = Math.Max(28, TxtRx.FontSize * 2.4);
        double target = _rxScroll.VerticalOffset - e.Delta / 120.0 * step;
        _wheelTarget = Math.Clamp(target, 0, Math.Max(0, _rxScroll.ScrollableHeight));

        if (!_wheelTimer.IsEnabled) _wheelTimer.Start();
    }

    private void OnWheelTick(object? sender, EventArgs e)
    {
        if (_rxScroll is null)
        {
            _wheelTimer.Stop();
            return;
        }

        double diff = _wheelTarget - _rxScroll.VerticalOffset;
        if (Math.Abs(diff) <= 0.5)
        {
            _rxScroll.ScrollToVerticalOffset(_wheelTarget);
            _wheelTimer.Stop();
            return;
        }

        // 指数逼近：每帧吃掉剩余距离的 35%，约 6 帧（100 ms）到位。
        // 这样滚轮是连续位移，而不是一帧跳一个固定距离。
        _rxScroll.ScrollToVerticalOffset(_rxScroll.VerticalOffset + diff * 0.35);
    }

    private void OnRxScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_rxScroll is null) return;

        // 距底部 2 px 内视为"贴在末尾"，新数据到达时继续自动跟随；
        // 用户向上翻看历史后停在那里，不再被新数据拽回底部。
        _followTail = _rxScroll.ScrollableHeight - _rxScroll.VerticalOffset <= 2;
    }

    /// <summary>
    /// 滚到末尾。物理滚动模式下必须操作内部 ScrollViewer：
    /// TextBox.ScrollToEnd() 是按行/字符定位的，在像素模式下不跟手。
    /// </summary>
    private void ScrollToTail()
    {
        if (_rxScroll is not null)
        {
            _rxScroll.ScrollToEnd();
            _wheelTarget = _rxScroll.ScrollableHeight;
        }
        else
        {
            TxtRx.ScrollToEnd();
        }
    }

    // ---------------------------------------------------------------- 接收区操作

    private void OnClearRx(object sender, RoutedEventArgs e) => Clear();

    private void OnSaveRx(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "保存接收内容",
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            FileName = $"serial_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
            DefaultExt = ".txt",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            // 固定写 UTF-8 带 BOM：记事本与 Excel 都能正确识别中文
            File.WriteAllText(dlg.FileName, TxtRx.Text, new UTF8Encoding(true));
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this)!, $"保存失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateCounts()
    {
        TxtRxCount.Text = "RX " + Human(_rxBytes);
        TxtTxCount.Text = "TX " + Human(_txBytes);
    }

    private static string Human(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => $"{n / 1024.0:F1} KB",
        _ => $"{n / 1048576.0:F2} MB",
    };

    /// <summary>发送后是否清空输入框。由主窗口在保存设置时读取。</summary>
    public bool ClearInputAfterSend => ChkClearAfterSend.IsChecked == true;

    /// <summary>当前行尾选择：0 无 / 1 CRLF / 2 LF / 3 CR。</summary>
    public int EolIndex => CmbEol.SelectedIndex >= 0 ? CmbEol.SelectedIndex : 1;

    /// <summary>接收区是否标注到达时间。</summary>
    public bool ShowTimestamp => ChkTimestamp.IsChecked == true;

    /// <summary>接收区当前字体大小（pt）。</summary>
    public double ReceiveFontSize => TxtRx.FontSize;

    /// <summary>设置接收区字体大小。越界值回落到默认，避免配置文件被手改后界面异常。</summary>
    public void ApplyReceiveFontSize(double size)
    {
        TxtRx.FontSize = size is < 8 or > 24 ? 12 : size;
    }

    /// <summary>把持久化的界面偏好应用到控件。</summary>
    public void ApplySettings(IapGui.Settings.AppSettings s)
    {
        ChkClearAfterSend.IsChecked = s.ClearInputAfterSend;
        CmbEol.SelectedIndex = s.EolIndex is >= 0 and <= 3 ? s.EolIndex : 1;
        ChkTimestamp.IsChecked = s.ShowTimestamp;
        ApplyReceiveFontSize(s.ReceiveFontSize);
        LoadQuickCommands(s.QuickCommands);
        SetSendMode(s.SendModeQuick);
    }

    // ---------------------------------------------------------------- 自动化验证入口

    // 与 MainWindow 的 IAPGUI_CAPTURE / IAPGUI_AUTOTEST 同一套路：
    // 仅供无人值守自检使用，正常交互不经过这些成员。

    /// <summary>接收区当前文本。</summary>
    internal string DebugReceived => TxtRx.Text;

    /// <summary>按指定方式发送一段内容，走与按钮点击完全相同的代码路径。</summary>
    internal void DebugSend(string text, bool hex = false, int eolIndex = 1)
    {
        TxtTx.Text = text;
        ChkHexSend.IsChecked = hex;
        CmbEol.SelectedIndex = eolIndex;
        SendCurrent();
    }

    internal void DebugSetHexView(bool on) => SetHexView(on);

    /// <summary>直接注入接收数据，绕过串口，用于离线验证界面行为。</summary>
    internal void DebugFeed(byte[] data)
    {
        _rxQueue.Enqueue((data, DateTime.Now));

        // 离线自检没有串口连接，Attach 不会被调用，刷新定时器需要在这里兜起来
        if (!_flushTimer.IsEnabled) _flushTimer.Start();
    }

    /// <summary>模拟滚轮：正数向下、负数向上，走与真实滚轮相同的缓动路径。</summary>
    internal void DebugWheel(int notches)
    {
        if (_rxScroll is null) return;

        double step = Math.Max(28, TxtRx.FontSize * 2.4);
        _wheelTarget = Math.Clamp(_rxScroll.VerticalOffset + notches * step,
                                  0, Math.Max(0, _rxScroll.ScrollableHeight));
        if (!_wheelTimer.IsEnabled) _wheelTimer.Start();
    }

    internal double DebugVerticalOffset => _rxScroll?.VerticalOffset ?? -1;
    internal double DebugScrollableHeight => _rxScroll?.ScrollableHeight ?? -1;
    internal bool DebugFollowTail => _followTail;

    /// <summary>切换编码下拉项，返回切换后的编码名（用于确认 GBK provider 已注册）。</summary>
    internal string DebugSetEncoding(int index)
    {
        CmbEncoding.SelectedIndex = index;
        return _enc.WebName;
    }
}
