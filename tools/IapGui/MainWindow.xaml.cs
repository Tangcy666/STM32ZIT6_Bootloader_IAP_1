using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using IapGui.Iap;
using Microsoft.Win32;

namespace IapGui;

/// <summary>
/// 主窗口逻辑。所有耗时操作都在 Task.Run 里执行，
/// UI 更新统一通过 Progress / Dispatcher 回到主线程。
/// </summary>
public partial class MainWindow : Window
{
    private IapClient? _dev;
    private CancellationTokenSource? _cts;
    private byte[]? _image;
    private string? _imagePath;
    private bool _busy;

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

        CmbBaud.ItemsSource = new[] { "460800", "115200", "230400", "921600" };
        CmbBaud.SelectedIndex = 0;

        CaptureIfRequested();
        RefreshPorts();
        SetConnected(false);
        Log("就绪。选择串口后点击「连接」。", BgDim);

        // 支持把 .hex/.bin 拖到 exe 图标上，或作为命令行参数传入
        foreach (string arg in Environment.GetCommandLineArgs().Skip(1))
        {
            if (!File.Exists(arg)) continue;
            string ext = Path.GetExtension(arg);
            if (ext.Equals(".hex", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".bin", StringComparison.OrdinalIgnoreCase))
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
    }

    /// <summary>自检：连接 → 下载 → 重启，结论落盘后退出。用于验证 GUI 的真实代码路径。</summary>
    private async Task RunAutoTestAsync(string port)
    {
        var lines = new List<string>();
        try
        {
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

    private void RefreshPorts()
    {
        string? keep = CmbPort.SelectedItem as string;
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
        if (_dev is not null) { Disconnect(); return; }

        if (CmbPort.SelectedItem is not string port)
        {
            MessageBox.Show(this, "请选择串口", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        int baud = int.Parse((string)CmbBaud.SelectedItem);
        try
        {
            _dev = new IapClient(port, baud);
        }
        catch (Exception ex)
        {
            ShowError($"打开 {port} 失败：{ex.Message}");
            return;
        }

        SetConnected(true);
        Log($"已打开 {port} @ {baud}", BgOk);
        _ = ProbeAsync();     // App 运行时不在 BL 模式，失败属正常
    }

    private async Task ProbeAsync()
    {
        try
        {
            string ver = await Task.Run(() => _dev!.Ping());
            TxtVersion.Text = ver;
            Log($"PING: {ver}", BgOk);
            var info = await Task.Run(() => _dev!.Info());
            UpdateInfo(info);
        }
        catch (Exception ex)
        {
            Log($"设备不在 Bootloader（{ex.Message}）；下载时会自动切入。", BgWarn);
            SetStatus("已连接（App 模式）", BgWarn);
        }
    }

    private void Disconnect()
    {
        _dev?.Dispose();
        _dev = null;
        SetConnected(false);
        Log("已断开", BgDim);
    }

    private void SetConnected(bool on)
    {
        BtnConnect.Content = on ? "断开" : "连接";
        CmbPort.IsEnabled = !on;
        CmbBaud.IsEnabled = !on;
        SetActionsEnabled(on);
        BtnDownload.IsEnabled = on && _image is not null;

        if (!on)
        {
            SetStatus("未连接", BgErr);
            TxtVersion.Text = "—";
            ValBase.Text = ValMax.Text = ValLen.Text = ValValid.Text = "—";
            ValValid.Foreground = BgText;
        }
    }

    private void SetActionsEnabled(bool on)
    {
        BtnPing.IsEnabled = on;
        BtnInfo.IsEnabled = on;
        BtnEnterBoot.IsEnabled = on;
        BtnReboot.IsEnabled = on;
        BtnBrowse.IsEnabled = !_busy;
    }

    // ---------------------------------------------------------------- 文件

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择固件镜像",
            Filter = "固件镜像 (*.hex;*.bin)|*.hex;*.bin|HEX (*.hex)|*.hex|BIN (*.bin)|*.bin|所有文件 (*.*)|*.*",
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
            BtnDownload.IsEnabled = _dev is not null;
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
                    _dev.Ping();
                    inBoot = true;
                    Log("已在 Bootloader，直接下载", BgDim);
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
            _dev.Reboot();
            await Task.Delay(1200);

            try
            {
                var info = await Task.Run(() => _dev.Info());
                UpdateInfo(info);
                Log($"重启完成，镜像长度 {info.Length} B，有效 {info.IsValid}", BgOk);
            }
            catch { /* 重启后 INFO 偶发失败，不影响结论 */ }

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
        if (_dev is null)
        {
            MessageBox.Show(this, "请先连接串口", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 设备可能正在运行 App，测速前先确保处于 Bootloader
        try
        {
            _dev.Ping();
        }
        catch (IapException)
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
        _dev?.Dispose();
        base.OnClosed(e);
    }
}
