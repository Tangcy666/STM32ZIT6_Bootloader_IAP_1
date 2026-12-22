using System.IO;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using IapGui.Iap;
using IapGui.Settings;
using IapGui.Terminal;
using Microsoft.Win32;

namespace IapGui;

/// <summary>
/// 主窗口逻辑。所有耗时操作都在 Task.Run 里执行，
/// UI 更新统一通过 Progress / Dispatcher 回到主线程。
///
/// 串口所有权：<see cref="_port"/> 由本窗口创建并关闭。
/// 两种功能页只是在该端口上换用不同的读取模型：
///   Download 用 <see cref="IapClient"/>（同步请求-应答，发帧前清空接收缓冲）；
///   Terminal 用 <see cref="SerialTerminal"/>（轮询读取，不丢字节）。
/// 切换时只停/启读循环，**端口始终打开**，因此不会出现"断开-重连"。
/// </summary>
public partial class MainWindow : Window
{
    private enum Mode { Download, Terminal }

    private SerialPort? _port;
    private IapClient? _dev;
    private SerialTerminal? _term;
    private CancellationTokenSource? _cts;
    private byte[]? _image;
    private string? _imagePath;
    private bool _busy;
    private Mode _mode = Mode.Download;

    /// <summary>界面偏好。构造时读取，切换与关闭时写回。</summary>
    private readonly AppSettings _settings = AppSettings.Load();

    /// <summary>快捷指令编辑的防抖保存：每敲一个字符都写盘没有必要。</summary>
    private readonly DispatcherTimer _quickSaveTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private static readonly Brush BgDim = new SolidColorBrush(Color.FromRgb(0x96, 0x9B, 0xA3));
    private static readonly Brush BgOk = new SolidColorBrush(Color.FromRgb(0x4E, 0xBE, 0x78));
    private static readonly Brush BgWarn = new SolidColorBrush(Color.FromRgb(0xE6, 0xA8, 0x3C));
    private static readonly Brush BgErr = new SolidColorBrush(Color.FromRgb(0xE2, 0x5C, 0x5C));
    private static readonly Brush BgAccent = new SolidColorBrush(Color.FromRgb(0x4A, 0x90, 0xE2));
    private static readonly Brush BgText = new SolidColorBrush(Color.FromRgb(0xE4, 0xE6, 0xEA));

    public MainWindow()
    {
        InitializeComponent();
        BgDim.Freeze(); BgOk.Freeze(); BgWarn.Freeze(); BgErr.Freeze();
        BgAccent.Freeze(); BgText.Freeze();

        // 波特率两功能共用。默认 460800，与固件下载所用速率一致。
        string[] bauds = { "460800", "115200", "230400", "921600", "57600", "9600" };
        CmbBaud.ItemsSource = bauds;
        int baudIdx = Array.IndexOf(bauds, _settings.Baud.ToString());
        CmbBaud.SelectedIndex = baudIdx >= 0 ? baudIdx : 0;

        CaptureIfRequested();
        RefreshPorts(_settings.Port);

        // 快捷指令边改边存：2 秒内不再变化才落盘一次
        _quickSaveTimer.Tick += (_, _) => { _quickSaveTimer.Stop(); SaveSettings(); };
        TermView.QuickCommandsChanged += () => { _quickSaveTimer.Stop(); _quickSaveTimer.Start(); };

        TermView.ApplySettings(_settings);
        ApplyMode(_settings.LastMode == "Terminal" ? Mode.Terminal : Mode.Download);
        SetConnected(false);      // 记住配置但不自动连接，避免启动即占用串口
        Log("就绪。选择串口后点击「连接」。", BgDim);

        // 支持把 .hex/.bin 拖到 exe 图标上，或作为命令行参数传入
        foreach (string arg in Environment.GetCommandLineArgs().Skip(1))
        {
            if (File.Exists(arg) && IapImage.IsSupported(arg))
            {
                LoadImage(arg);
                break;
            }
        }

        // 无人值守自检：IAPGUI_AUTOTEST=<port>，结果写入 IAPGUI_AUTOTEST_OUT
        string? testPort = Environment.GetEnvironmentVariable("IAPGUI_AUTOTEST");
        if (!string.IsNullOrEmpty(testPort))
        {
            Dispatcher.BeginInvoke(new Action(() => _ = RunAutoTestAsync(testPort)),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        // 串口终端自检：IAPGUI_TERMTEST=<port>，结果写入 IAPGUI_TERMTEST_OUT
        string? termPort = Environment.GetEnvironmentVariable("IAPGUI_TERMTEST");
        if (!string.IsNullOrEmpty(termPort))
        {
            Dispatcher.BeginInvoke(new Action(() => _ = RunTerminalAutoTestAsync(termPort)),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        // 接收区滚动自检：IAPGUI_SCROLLTEST=1，结果写入 IAPGUI_SCROLLTEST_OUT
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("IAPGUI_SCROLLTEST")))
        {
            Dispatcher.BeginInvoke(new Action(() => _ = RunScrollAutoTestAsync()),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>自检：连接 → 下载 → 重启，结论落盘后退出。用于验证 GUI 的真实代码路径。</summary>
    private async Task RunAutoTestAsync(string port)
    {
        var lines = new List<string>();
        try
        {
            // 自检走下载路径。若上次停在终端页，先切回；直接改状态而不 SaveSettings，
            // 避免自动化跑一遍就把用户的功能选择改掉。
            if (_mode != Mode.Download)
            {
                if (IsConnected()) Disconnect();
                ApplyMode(Mode.Download);
            }

            var ports = (CmbPort.ItemsSource as string[])?.ToList() ?? new List<string>();
            int idx = ports.IndexOf(port);
            if (idx < 0) throw new Exception($"端口 {port} 不在列表 {string.Join(",", ports)}");
            CmbPort.SelectedIndex = idx;

            OnToggleConnect(this, new RoutedEventArgs());
            await Task.Delay(1500);
            lines.Add($"connected={_dev is not null}");
            if (_dev is null) throw new Exception("连接失败");

            if (_image is null) throw new Exception("未加载镜像");
            lines.Add($"image={_image.Length}B");

            await DownloadAsync();
            lines.Add($"phase={TxtPhase.Text}");
            lines.Add($"percent={TxtPercent.Text}");
            lines.Add($"rate={TxtRate.Text}");
            lines.Add("result=OK");
        }
        catch (Exception ex)
        {
            lines.Add($"result=FAIL {ex.Message}");
        }
        finally
        {
            string outPath = Environment.GetEnvironmentVariable("IAPGUI_AUTOTEST_OUT")
                             ?? Path.Combine(Path.GetTempPath(), "iapgui_autotest.txt");
            try { File.WriteAllLines(outPath, lines); } catch { }
            await Task.Delay(300);
            Application.Current.Shutdown();
        }
    }

    /// <summary>
    /// 串口终端自检：切到终端页 → 连接 → 文本收发 → HEX 发送 → 视图切换 → 结论落盘。
    /// 依赖目标设备把收到的字节原样回显（本仓库 App 的 main.c 即如此）。
    /// </summary>
    private async Task RunTerminalAutoTestAsync(string port)
    {
        var lines = new List<string>();
        Mode originMode = _mode;

        try
        {
            if (_mode != Mode.Terminal)
            {
                if (IsConnected()) Disconnect();
                ApplyMode(Mode.Terminal);
            }

            var ports = (CmbPort.ItemsSource as string[])?.ToList() ?? new List<string>();
            int idx = ports.IndexOf(port);
            if (idx < 0) throw new Exception($"端口 {port} 不在列表 {string.Join(",", ports)}");
            CmbPort.SelectedIndex = idx;
            CmbBaud.SelectedItem = "460800";

            OnToggleConnect(this, new RoutedEventArgs());
            await Task.Delay(600);
            lines.Add($"connected={_term is not null}");
            if (_term is null) throw new Exception("连接失败");

            // 1) 文本发送 + 回显
            TermView.DebugSend("TERM-TEST");           // 行尾默认 CRLF
            await Task.Delay(900);
            string rx1 = TermView.DebugReceived;
            lines.Add($"text_ok={rx1.Contains("TERM-TEST")}");
            lines.Add($"rx_text={Escape(rx1)}");

            // 2) HEX 发送：41 42 43 无行尾，设备回显 ABC
            TermView.DebugSend("41 42 43", hex: true, eolIndex: 0);
            await Task.Delay(900);

            // 3) 切 HEX 视图：缓存字节应重渲染为十六进制
            TermView.DebugSetHexView(true);
            await Task.Delay(200);
            string rxHex = TermView.DebugReceived;
            lines.Add($"hex_ok={rxHex.Contains("41 42 43")}");

            // 4) 切回文本视图：同一批缓存应重新解码
            TermView.DebugSetHexView(false);
            await Task.Delay(200);
            string rxText = TermView.DebugReceived;
            lines.Add($"rerender_ok={rxText.Contains("ABC") && rxText.Contains("TERM-TEST")}");

            // 5) GBK：确认 CodePages provider 在发布配置下已注册
            string gbkName = TermView.DebugSetEncoding(1);
            lines.Add($"gbk_ok={gbkName.StartsWith("gb", StringComparison.OrdinalIgnoreCase)} ({gbkName})");
            TermView.DebugSetEncoding(0);

            lines.Add("mode=" + (_mode == Mode.Terminal ? "Terminal" : "Download"));
            lines.Add("result=OK");
        }
        catch (Exception ex)
        {
            lines.Add($"result=FAIL {ex.Message}");
        }
        finally
        {
            // 恢复原模式再退出：OnClosed 会无条件保存设置，
            // 不恢复就等于自检把用户的功能选择改掉了。
            try
            {
                if (IsConnected()) Disconnect();
                ApplyMode(originMode);
            }
            catch { }

            string outPath = Environment.GetEnvironmentVariable("IAPGUI_TERMTEST_OUT")
                             ?? Path.Combine(Path.GetTempPath(), "iapgui_termtest.txt");
            try { File.WriteAllLines(outPath, lines); } catch { }
            await Task.Delay(300);
            Application.Current.Shutdown();
        }
    }

    private static string Escape(string s) =>
        s.Replace("\r", "\\r").Replace("\n", "\\n");

    /// <summary>
    /// 接收区滚动自检（离线，不占用串口）：
    /// 注入数据填满 → 采样一次滚轮的偏移序列（验证是逐帧缓动）→ 验证手动翻看后不被拉回 → 验证滚回底部后恢复跟随。
    /// </summary>
    private async Task RunScrollAutoTestAsync()
    {
        var lines = new List<string>();
        try
        {
            if (_mode != Mode.Terminal) ApplyMode(Mode.Terminal);
            await Task.Delay(300);

            // 1) 灌 40 行，使接收区可滚动
            for (int i = 0; i < 40; i++)
            {
                TermView.DebugFeed(System.Text.Encoding.UTF8.GetBytes(
                    $"LINE-{i:00} 0123456789 abcdefghij\r\n"));
                await Task.Delay(30);
            }
            await Task.Delay(400);

            lines.Add($"scrollable = {TermView.DebugScrollableHeight:F1}");
            lines.Add($"text_len = {TermView.DebugReceived.Length}");
            lines.Add($"at_bottom = {(Math.Abs(TermView.DebugScrollableHeight - TermView.DebugVerticalOffset) <= 2)}");

            // 2) 一次滚轮，采样偏移序列
            double before = TermView.DebugVerticalOffset;
            TermView.DebugWheel(-1);

            var samples = new List<double>();
            for (int i = 0; i < 12; i++)
            {
                samples.Add(Math.Round(before - TermView.DebugVerticalOffset, 1));
                await Task.Delay(16);
            }
            lines.Add("wheel_deltas = " + string.Join(", ", samples));

            int distinct = samples.Distinct().Count();
            lines.Add($"distinct_steps = {distinct} (>2 表示逐帧缓动)");

            // 3) 向上多滚几格，再喂新数据，位置应保持
            TermView.DebugWheel(-6);
            await Task.Delay(400);
            double mid = TermView.DebugVerticalOffset;
            lines.Add($"follow_tail_after_scroll_up = {TermView.DebugFollowTail}");

            TermView.DebugFeed(System.Text.Encoding.UTF8.GetBytes("AFTER-SCROLL\r\n"));
            await Task.Delay(500);
            lines.Add($"offset_kept = {(Math.Abs(TermView.DebugVerticalOffset - mid) < 3)}");

            // 4) 滚回底部，恢复跟随
            TermView.DebugWheel(+60);
            await Task.Delay(600);
            lines.Add($"back_to_bottom = {(Math.Abs(TermView.DebugScrollableHeight - TermView.DebugVerticalOffset) <= 2)}");
            lines.Add($"follow_tail_restored = {TermView.DebugFollowTail}");

            TermView.DebugFeed(System.Text.Encoding.UTF8.GetBytes("TAIL-FOLLOW\r\n"));
            await Task.Delay(400);
            lines.Add($"follows_new_data = {(Math.Abs(TermView.DebugScrollableHeight - TermView.DebugVerticalOffset) <= 2)}");

            lines.Add("result=OK");
        }
        catch (Exception ex)
        {
            lines.Add($"result=FAIL {ex.Message}");
        }
        finally
        {
            string outPath = Environment.GetEnvironmentVariable("IAPGUI_SCROLLTEST_OUT")
                             ?? Path.Combine(Path.GetTempPath(), "iapgui_scrolltest.txt");
            try { File.WriteAllLines(outPath, lines); } catch { }
            await Task.Delay(300);
            Application.Current.Shutdown();
        }
    }


    /// <summary>
    /// 调试用：把窗口渲染成 PNG。用于在无人值守环境核对布局，
    /// 避免屏幕截图被其它窗口遮挡。参数由环境变量传入，正常使用不触发。
    /// </summary>
    private void CaptureIfRequested()
    {
        string? outPath = Environment.GetEnvironmentVariable("IAPGUI_CAPTURE");
        if (string.IsNullOrEmpty(outPath)) return;

        string? widthText = Environment.GetEnvironmentVariable("IAPGUI_CAPTURE_WIDTH");
        if (int.TryParse(widthText, out int w) && w > 300)
        {
            Width = w;
            UpdateLayout();
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                // 必须按系统 DPI 渲染：固定 96 DPI 会让截图与实际显示不一致
                // （本机为 192 DPI / 200% 缩放，96 DPI 渲染看不出高 DPI 下的裁切）
                var source = PresentationSource.FromVisual(this);
                double dpiX = 96, dpiY = 96;
                if (source?.CompositionTarget is not null)
                {
                    dpiX = 96.0 * source.CompositionTarget.TransformToDevice.M11;
                    dpiY = 96.0 * source.CompositionTarget.TransformToDevice.M22;
                }

                int cw = (int)Math.Ceiling(ActualWidth * dpiX / 96.0);
                int ch = (int)Math.Ceiling(ActualHeight * dpiY / 96.0);

                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    cw, ch, dpiX, dpiY, PixelFormats.Pbgra32);
                rtb.Render(this);

                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var fs = File.Create(outPath);
                encoder.Save(fs);
                Log($"已渲染截图：{outPath}（{cw}x{ch} @ {dpiX:F0} DPI）", BgDim);
            }
            catch (Exception ex)
            {
                Log($"截图失败：{ex.Message}", BgErr);
            }
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    // ---------------------------------------------------------------- 串口

    /// <param name="preferred">
    /// 优先选中的端口。仅启动时传入上次使用的端口；手动点「刷新」时传 null，
    /// 以当前选中项为准——否则用户刚改的端口会被配置里的旧值顶回去。
    /// </param>
    private void RefreshPorts(string? preferred = null)
    {
        string? keep = preferred ?? CmbPort.SelectedItem as string;
        string[] ports = IapClient.ListPorts();
        CmbPort.ItemsSource = ports;

        if (ports.Length == 0)
        {
            Log("未发现串口", BgWarn);
            return;
        }

        int idx = keep is not null ? Array.IndexOf(ports, keep) : -1;
        if (idx < 0)
        {
            idx = Array.FindIndex(ports, p => p is "COM3" or "COM7");
            if (idx < 0) idx = 0;
        }
        CmbPort.SelectedIndex = idx;
        Log($"可用串口: {string.Join(", ", ports)}", BgDim);
    }

    private void OnRefreshPorts(object sender, RoutedEventArgs e) => RefreshPorts();

    private void OnToggleConnect(object sender, RoutedEventArgs e)
    {
        if (IsConnected()) { Disconnect(); return; }

        if (CmbPort.SelectedItem is not string port)
        {
            MessageBox.Show(this, "请选择串口", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        int baud = int.Parse((string)CmbBaud.SelectedItem);

        try
        {
            OpenPort(port, baud);
            AttachReader();
            SetConnected(true);
            Log($"已打开 {port} @ {baud}"
                + (_mode == Mode.Terminal ? "（串口终端）" : ""), BgOk);
            SaveSettings();
        }
        catch (Exception ex)
        {
            DetachReader();
            ClosePort();
            ShowError($"打开 {port} 失败：{ex.Message}");
        }
    }

    private async Task ProbeAsync()
    {
        try
        {
            PingInfo p = await Task.Run(() => _dev!.PingInfo());
            TxtVersion.Text = p.ToString();
            if (p.IsBootloader)
            {
                Log($"PING: {p}", BgOk);
                var info = await Task.Run(() => _dev!.Info());
                UpdateInfo(info);
            }
            else
            {
                Log($"PING: {p}（App 模式；下载时会自动切入 Bootloader）", BgWarn);
                SetStatus("已连接（App 模式）", BgWarn);
            }
        }
        catch (Exception ex)
        {
            Log($"设备不在 Bootloader（{ex.Message}）；下载时会自动切入。", BgWarn);
            SetStatus("已连接（App 模式）", BgWarn);
        }
    }

    // ---------------------------------------------------------------- 端口与读取模型

    /// <summary>连接状态由端口决定，与当前用哪种读取模型无关。</summary>
    private bool IsConnected() => _port is { IsOpen: true };

    private void Disconnect()
    {
        DetachReader();
        ClosePort();
        SetConnected(false);
        Log("已断开", BgDim);
    }

    /// <summary>打开端口。已打开且参数一致时直接复用，避免无谓的关闭重开。</summary>
    private void OpenPort(string port, int baud)
    {
        if (_port is { IsOpen: true } &&
            string.Equals(_port.PortName, port, StringComparison.OrdinalIgnoreCase) &&
            _port.BaudRate == baud)
        {
            return;
        }

        ClosePort();

        var sp = new SerialPort(port, baud, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 100,
            WriteTimeout = 1000,
            DtrEnable = false,      // 拉高 DTR 会复位部分开发板
            RtsEnable = false,
        };
        sp.Open();
        sp.DiscardInBuffer();
        _port = sp;
    }

    private void ClosePort()
    {
        if (_port is null) return;
        try { if (_port.IsOpen) _port.Close(); } catch { }
        _port.Dispose();
        _port = null;
    }

    /// <summary>按当前模式建立读取模型，复用已打开的端口。</summary>
    private void AttachReader()
    {
        if (_port is null) return;

        if (_mode == Mode.Download)
        {
            _dev = new IapClient(_port);
            _ = ProbeAsync();     // App 运行时不在 BL 模式，失败属正常
        }
        else
        {
            var term = new SerialTerminal(_port);
            _term = term;
            TermView.Attach(term);   // 终端模式不探测设备，发任何帧都会打断用户数据
        }
    }

    /// <summary>停止当前读取模型，**端口保持打开**。切换功能时调用。</summary>
    private void DetachReader()
    {
        if (_term is not null)
        {
            TermView.Detach();
            _term.Dispose();      // 只停读循环，不关端口
            _term = null;
        }

        _dev?.Dispose();          // 注入端口时 Dispose 不会关闭 _port
        _dev = null;

        // 丢弃上一模式遗留的半帧/半行，避免切过去先看到乱码
        try { _port?.DiscardInBuffer(); } catch { }
    }

    private void SetConnected(bool on)
    {
        bool download = _mode == Mode.Download;

        BtnConnect.Content = on ? "断开" : "连接";
        CmbPort.IsEnabled = !on;
        CmbBaud.IsEnabled = !on;

        if (download)
        {
            SetActionsEnabled(on);
            BtnDownload.IsEnabled = on && _image is not null;
        }
        else
        {
            BtnDownload.IsEnabled = false;
        }

        if (!on)
        {
            SetStatus("未连接", BgErr);
            TxtVersion.Text = "—";
            ValBase.Text = ValMax.Text = ValLen.Text = ValValid.Text = "—";
            ValValid.Foreground = BgText;
        }
        else if (!download)
        {
            SetStatus("已连接（终端）", BgOk);
        }
        else
        {
            // ProbeAsync 随后会细化成"App 模式 / Bootloader"，这里先给出即时反馈
            SetStatus("已连接", BgOk);
        }
    }

    // ---------------------------------------------------------------- 功能切换

    // ToggleButton 被点击时会自行翻转 IsChecked，点击已选中项会变成"未选中"。
    // 因此在同一模式下的点击只重刷界面状态，把视觉纠正回来。
    private void OnModeDownload(object sender, RoutedEventArgs e)
    {
        if (_mode == Mode.Download) { ApplyMode(Mode.Download); return; }
        SwitchMode(Mode.Download);
    }

    private void OnModeTerminal(object sender, RoutedEventArgs e)
    {
        if (_mode == Mode.Terminal) { ApplyMode(Mode.Terminal); return; }
        SwitchMode(Mode.Terminal);
    }

    /// <summary>
    /// 切换功能页。**端口保持打开**，只停掉旧读取模型、建立新模型，
    /// 因此不会再出现"断开—重连"的过程，状态也一直是已连接。
    /// </summary>
    private void SwitchMode(Mode target)
    {
        if (_busy)
        {
            ApplyMode(_mode);       // 把按钮状态纠正回来
            MessageBox.Show(this, "下载进行中，无法切换功能。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool connected = IsConnected();

        DetachReader();             // 停读循环、清残留，端口不动
        ApplyMode(target);          // 只切界面
        SaveSettings();

        if (connected)
        {
            try
            {
                AttachReader();
            }
            catch (Exception ex)
            {
                ShowError($"切换功能失败：{ex.Message}");
            }
        }

        SetConnected(IsConnected());

        string name = target == Mode.Download ? "下载功能" : "串口终端";
        Log(connected ? $"已切换到{name}，串口保持连接" : $"已切换到{name}", BgDim);
    }

    /// <summary>按模式刷新面板可见性与提示。不建立连接，也不改连接状态。</summary>
    private void ApplyMode(Mode mode)
    {
        _mode = mode;
        bool download = mode == Mode.Download;

        BtnModeDownload.IsChecked = download;
        BtnModeTerminal.IsChecked = !download;
        PanelDownload.Visibility = download ? Visibility.Visible : Visibility.Collapsed;
        PanelTerminal.Visibility = download ? Visibility.Collapsed : Visibility.Visible;

        TxtModeHint.Text = download
            ? "下载与测速需连接串口；设备在 App 模式时会自动切入 Bootloader"
            : "连接后直接收发原始字节；不发送任何协议帧";
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            // 改动通过回调即时应用到接收区；关闭窗口时统一落盘
            var win = new SettingsWindow(TermView.ReceiveFontSize, TermView.ApplyReceiveFontSize)
            {
                Owner = this,
            };
            win.ShowDialog();
            SaveSettings();
        }
        catch (Exception ex)
        {
            Log($"设置窗口失败：{ex.GetType().Name} {ex.Message}", BgErr);
        }
    }

    private void SaveSettings()
    {
        _settings.LastMode = _mode == Mode.Download ? "Download" : "Terminal";
        _settings.Port = CmbPort.SelectedItem as string ?? string.Empty;
        _settings.Baud = CmbBaud.SelectedItem is string s && int.TryParse(s, out int b)
            ? b : 460800;
        _settings.ClearInputAfterSend = TermView.ClearInputAfterSend;
        _settings.EolIndex = TermView.EolIndex;
        _settings.ShowTimestamp = TermView.ShowTimestamp;
        _settings.SendModeQuick = TermView.IsQuickMode;
        _settings.QuickCommands = TermView.GetQuickCommands();
        _settings.ReceiveFontSize = TermView.ReceiveFontSize;
        _settings.Save();
    }

    private void SetActionsEnabled(bool on)
    {
        BtnPing.IsEnabled = on;
        BtnInfo.IsEnabled = on;
        BtnEnterBoot.IsEnabled = on;
        BtnReboot.IsEnabled = on;
        BtnBench.IsEnabled = on;
        BtnBrowse.IsEnabled = !_busy;
    }

    // ---------------------------------------------------------------- 文件

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择固件镜像",
            Filter = "固件镜像 (*.hex;*.bin)|*.hex;*.bin|HEX (*.hex;*.ihx;*.ihex)|*.hex;*.ihx;*.ihex|BIN (*.bin)|*.bin|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true)
            LoadImage(dlg.FileName);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            LoadImage(files[0]);
    }

    private void LoadImage(string path)
    {
        try
        {
            byte[] img = IapImage.Load(path);
            if (img.Length > IapProtocol.AppMaxSize)
            {
                ShowError($"镜像 {img.Length} B 超过上限 {IapProtocol.AppMaxSize} B");
                return;
            }
            _image = img;
            _imagePath = path;
            TxtFile.Text = path;
            TxtFile.Foreground = BgText;
            BtnDownload.IsEnabled = _mode == Mode.Download && _dev is not null;
            PrgBar.Value = 0;
            TxtPercent.Text = "0%";
            TxtPhase.Text = "";
            TxtRate.Text = "";
            Log($"已加载 {Path.GetFileName(path)}，{img.Length} B（{IapImage.HumanSize(img.Length)}）", BgOk);
        }
        catch (Exception ex)
        {
            _image = null;
            _imagePath = null;
            TxtFile.Text = "拖入 .hex / .bin 或点击「浏览…」";
            TxtFile.Foreground = BgDim;
            BtnDownload.IsEnabled = false;
            ShowError($"加载失败：{ex.Message}");
        }
    }

    // ---------------------------------------------------------------- 下载

    private async void OnDownload(object sender, RoutedEventArgs e)
        => await DownloadAsync();

    /// <summary>下载主流程。抽成独立方法，便于自动化验证走同一条代码路径。</summary>
    internal async Task DownloadAsync()
    {
        if (_dev is null || _image is null || _busy) return;

        _busy = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        BtnDownload.Visibility = Visibility.Collapsed;
        BtnCancel.Visibility = Visibility.Visible;
        SetActionsEnabled(false);
        BtnConnect.IsEnabled = false;
        PrgBar.Value = 0;
        TxtPercent.Text = "0%";
        TxtPhase.Foreground = BgAccent;
        TxtPhase.Text = "准备…";
        TxtRate.Text = "";
        SetStatus("下载中…", BgAccent);

        var progress = new Progress<DownloadProgress>(p =>
        {
            PrgBar.Value = p.Percent;
            TxtPercent.Text = $"{p.Percent:F0}%";
            TxtPhase.Text = p.Message;
            TxtPhase.Foreground = p.Phase switch
            {
                "done" => BgOk,
                "verify" => BgWarn,
                _ => BgAccent,
            };

            if (p.Phase == "transfer" && p.ElapsedSeconds > 0.05)
            {
                double kbps = p.Done / 1024.0 / p.ElapsedSeconds;
                double remain = kbps > 0 ? (p.Total - p.Done) / 1024.0 / kbps : 0;
                TxtRate.Text = $"{kbps:F1} KB/s   剩余 {remain:F1}s";
            }
            else if (p.Phase is "erase" or "verify")
            {
                TxtRate.Text = "";
            }
        });

        byte[] img = _image;
        string name = Path.GetFileName(_imagePath ?? "image");

        try
        {
            var result = await Task.Run(() =>
            {
                bool inBoot;
                try
                {
                    inBoot = _dev.PingInfo().IsBootloader;
                    if (inBoot) Log("已在 Bootloader，直接下载", BgDim);
                    else Log("设备在 App，正在切入 Bootloader…", BgWarn);
                }
                catch (IapException)
                {
                    Log("设备不在 Bootloader，正在切入…", BgWarn);
                    inBoot = false;
                }

                if (!inBoot)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!_dev.EnterBoot(m => Log(m, BgOk), ct))
                        throw new IapException("无法进入 Bootloader：请确认串口/波特率，"
                                             + "或手动复位后在 800 ms 窗口内重试");
                }

                Log($"开始下载 {name}（{img.Length} B）", BgText);
                return DownloadService.Run(_dev, img, progress, ct);
            }, ct);

            Log($"下载完成：合计 {result.ElapsedSeconds:F1}s"
              + $"（擦除 {result.EraseSeconds:F1}s，传输 {result.TransferSeconds:F1}s，"
              + $"校验 {result.VerifySeconds:F1}s），{result.KbPerSecond:F1} KB/s", BgOk);
            Log($"CRC32 = 0x{result.Crc:X8}", BgDim);

            TxtPhase.Text = "重启并等待 App 启动…";
            await Task.Run(() => _dev.Reboot());     // 内部等待启动窗口结束，回到 App

            try
            {
                PingInfo p = await Task.Run(() => _dev.PingInfo());
                Log($"重启完成，设备响应：{p}", BgOk);
            }
            catch (Exception ex)
            {
                Log($"重启完成，但探测失败：{ex.Message}", BgWarn);
            }

            SetStatus("下载完成", BgOk);
        }
        catch (OperationCanceledException)
        {
            Log("下载已取消（设备可能处于不完整状态，重新下载即可恢复）", BgWarn);
            SetStatus("已取消", BgWarn);
            TxtPhase.Text = "已取消";
            TxtPhase.Foreground = BgWarn;
        }
        catch (Exception ex)
        {
            ShowError($"下载失败：{ex.Message}");
            TxtPhase.Text = "下载失败";
            TxtPhase.Foreground = BgErr;
            SetStatus("下载失败", BgErr);
        }
        finally
        {
            _busy = false;
            _cts?.Dispose();
            _cts = null;
            BtnDownload.Visibility = Visibility.Visible;
            BtnCancel.Visibility = Visibility.Collapsed;
            BtnConnect.IsEnabled = true;
            SetActionsEnabled(_dev is not null);
            BtnDownload.IsEnabled = _dev is not null && _image is not null;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ---------------------------------------------------------------- 操作

    private async void OnPing(object sender, RoutedEventArgs e)
    {
        if (_dev is null) return;
        await RunAsync("握手", () =>
        {
            string ver = _dev!.Ping();
            Dispatcher.Invoke(() => TxtVersion.Text = ver);
            return ver;
        });
    }

    private async void OnInfo(object sender, RoutedEventArgs e)
    {
        if (_dev is null) return;
        await RunAsync("查询", () =>
        {
            var info = _dev!.Info();
            Dispatcher.Invoke(() => UpdateInfo(info));
            return $"基址 0x{info.Base:X8}，容量 0x{info.Max:X8}，"
                 + $"已装 {info.Length} B，有效 {info.IsValid}";
        });
    }

    private async void OnEnterBoot(object sender, RoutedEventArgs e)
    {
        if (_dev is null) return;
        await RunAsync("进入升级模式", () =>
        {
            bool ok = _dev!.EnterBoot(m => Dispatcher.Invoke(() => Log(m, BgOk)));
            return ok ? "已进入 Bootloader" : "进入失败，请手动复位";
        });
    }

    private async void OnReboot(object sender, RoutedEventArgs e)
    {
        if (_dev is null) return;
        await Task.Run(() => _dev.Reboot());
        Log("已发送重启命令", BgDim);
    }

    private void OnClearLog(object sender, RoutedEventArgs e) => TxtLog.Document.Blocks.Clear();

    private void OnBench(object sender, RoutedEventArgs e)
    {
        if (_mode != Mode.Download) return;   // 测速依赖 IapClient，仅下载功能页可用

        if (_dev is null)
        {
            MessageBox.Show(this, "请先连接串口", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 设备可能正在运行 App，测速前先确认处于 Bootloader（PingInfo 区分 tag=BL / AP）
        bool inBoot;
        try
        {
            inBoot = _dev.PingInfo().IsBootloader;
        }
        catch (IapException)
        {
            inBoot = false;
        }

        if (!inBoot)
        {
            var r = MessageBox.Show(this,
                "设备当前不在 Bootloader 模式。\n测速需要进入升级模式，是否现在切入？",
                "确认", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;

            try
            {
                if (!_dev.EnterBoot(m => Log(m, BgOk)))
                {
                    ShowError("无法进入 Bootloader，请检查串口与波特率");
                    return;
                }
            }
            catch (Exception ex)
            {
                ShowError($"切入失败：{ex.Message}");
                return;
            }
        }

        var win = new BenchWindow(_dev) { Owner = this };
        win.ShowDialog();

        // 测速覆盖了 App 区，提示需要重新下载
        Log("测速结束：App 区已被合成镜像覆盖，请重新下载真实固件。", BgWarn);
        TxtPhase.Text = "测速结束，请重新下载真实固件";
        TxtPhase.Foreground = BgWarn;
    }

    private async Task RunAsync(string label, Func<string> action)
    {
        SetActionsEnabled(false);
        try
        {
            string msg = await Task.Run(action);
            Log($"{label}：{msg}", BgOk);
        }
        catch (Exception ex)
        {
            ShowError($"{label}失败：{ex.Message}");
        }
        finally
        {
            SetActionsEnabled(_dev is not null);
        }
    }

    // ---------------------------------------------------------------- 辅助

    private void UpdateInfo(DeviceInfo info)
    {
        ValBase.Text = $"0x{info.Base:X8}";
        ValMax.Text = $"{info.Max / 1024} KB";
        ValLen.Text = $"{info.Length} B（{IapImage.HumanSize(info.Length)}）";
        ValValid.Text = info.IsValid ? "是" : "否";
        ValValid.Foreground = info.IsValid ? BgOk : BgErr;
        SetStatus("已连接（Bootloader）", BgOk);
    }

    private void SetStatus(string text, Brush color)
    {
        TxtStatus.Text = text;
        DotStatus.Fill = color;
    }

    private void Log(string msg, Brush color)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => Log(msg, color));
            return;
        }

        var para = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };

        para.Inlines.Add(new Run($"{DateTime.Now:HH:mm:ss}  ") { Foreground = BgDim });
        para.Inlines.Add(new Run(msg) { Foreground = color });

        TxtLog.Document.Blocks.Add(para);
        TxtLog.ScrollToEnd();
    }

    private void ShowError(string msg)
    {
        Log(msg, BgErr);
        MessageBox.Show(this, msg, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    protected override void OnClosed(EventArgs e)
    {
        _cts?.Cancel();

        // 先保存再释放：端口可能在关闭过程中被拔掉，不影响已选状态的写入
        SaveSettings();

        TermView.Detach();
        _term?.Dispose();
        _dev?.Dispose();
        ClosePort();

        base.OnClosed(e);
    }
}
