using System.Collections.Concurrent;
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

    private readonly ConcurrentQueue<byte[]> _rxQueue = new();
    private readonly List<byte> _raw = new(RawKeep);
    private readonly DispatcherTimer _flushTimer;
    private readonly DispatcherTimer _errTimer;

    private SerialTerminal? _term;
    private Encoding _enc = new UTF8Encoding(false);
    private Decoder _dec;
    private bool _hexView;
    private bool _trimNotified;
    private int _hexCol;            // HEX 视图的行内列号，用于跨批次保持 16 字节对齐
    private int _shownChars;        // 已显示的字符数，避免频繁读 TextBox.Text
    private long _rxBytes;
    private long _txBytes;

    public TerminalView()
    {
        InitializeComponent();
        _dec = _enc.GetDecoder();

        CmbEncoding.ItemsSource = new[] { "UTF-8", "GBK", "ASCII" };
        CmbEncoding.SelectedIndex = 0;

        CmbEol.ItemsSource = new[] { "无", "CRLF (\\r\\n)", "LF (\\n)", "CR (\\r)" };
        CmbEol.SelectedIndex = 1;

        _flushTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(FlushIntervalMs),
        };
        _flushTimer.Tick += OnFlushTick;

        _errTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _errTimer.Tick += (_, _) => { TxtSendError.Text = ""; _errTimer.Stop(); };

        UpdateCounts();
    }

    // ---------------------------------------------------------------- 通道绑定

    /// <summary>绑定一个已打开的串口通道。</summary>
    public void Attach(SerialTerminal term)
    {
        Detach();

        _term = term;
        term.DataReceived += OnData;
        _flushTimer.Start();

        TxtTx.IsEnabled = true;
        BtnSend.IsEnabled = true;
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

        TxtTx.IsEnabled = false;
        BtnSend.IsEnabled = false;
        TxtHint.Text = "Enter 发送，Shift+Enter 换行";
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
        _rxBytes = 0;
        _trimNotified = false;
        TxtTrimHint.Visibility = Visibility.Collapsed;
        UpdateCounts();
    }

    /// <summary>读线程回调，只入队。</summary>
    private void OnData(byte[] data) => _rxQueue.Enqueue(data);

    // ---------------------------------------------------------------- 刷新

    private void OnFlushTick(object? sender, EventArgs e)
    {
        if (_rxQueue.IsEmpty) return;

        var sb = new StringBuilder(4096);
        while (_rxQueue.TryDequeue(out var chunk))
        {
            _rxBytes += chunk.Length;
            RememberRaw(chunk);
            AppendTo(sb, chunk);
        }

        if (sb.Length == 0) return;

        TxtRx.AppendText(sb.ToString());
        _shownChars += sb.Length;

        EnforceCap();
        if (ChkAutoScroll.IsChecked == true) TxtRx.ScrollToEnd();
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

        byte[] all = _raw.ToArray();
        if (all.Length == 0) return;

        var sb = new StringBuilder(all.Length * 2);
        AppendTo(sb, all);
        TxtRx.AppendText(sb.ToString());
        _shownChars = sb.Length;

        if (ChkAutoScroll.IsChecked == true) TxtRx.ScrollToEnd();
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
        if (_term is null || !_term.IsOpen) return;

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

        byte[] eol = CmbEol.SelectedIndex switch
        {
            1 => new byte[] { 0x0D, 0x0A },
            2 => new byte[] { 0x0A },
            3 => new byte[] { 0x0D },
            _ => Array.Empty<byte>(),
        };

        byte[] frame = new byte[payload.Length + eol.Length];
        Buffer.BlockCopy(payload, 0, frame, 0, payload.Length);
        Buffer.BlockCopy(eol, 0, frame, payload.Length, eol.Length);
        if (frame.Length == 0) return;

        try
        {
            _term.Send(frame);
            _txBytes += frame.Length;
            UpdateCounts();
            ShowSendError(string.Empty);
        }
        catch (Exception ex)
        {
            ShowSendError($"发送失败：{ex.Message}");
        }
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

    /// <summary>切换编码下拉项，返回切换后的编码名（用于确认 GBK provider 已注册）。</summary>
    internal string DebugSetEncoding(int index)
    {
        CmbEncoding.SelectedIndex = index;
        return _enc.WebName;
    }
}
