using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using IapGui.Iap;

namespace IapGui;

/// <summary>
/// 分尺寸测速窗口。复用主窗口已连接的 IapClient，
/// 避免两个窗口同时打开同一串口。
/// </summary>
public partial class BenchWindow : Window
{
    private readonly IapClient _dev;
    private readonly ObservableCollection<BenchRow> _rows = new();
    private readonly List<CheckBox> _sizeBoxes = new();
    private CancellationTokenSource? _cts;
    private bool _running;

    public BenchWindow(IapClient dev)
    {
        InitializeComponent();
        _dev = dev;
        Grid1.ItemsSource = _rows;
        BuildSizeCheckBoxes();
        CaptureIfRequested();
    }

    /// <summary>
    /// 诊断用：把窗口渲染成 PNG（按真实 DPI）。环境变量 IAPGUI_BENCH_CAPTURE 指定路径。
    /// 与主窗口同一套机制，用于在无人值守环境核对布局。
    /// </summary>
    private void CaptureIfRequested()
    {
        string? outPath = Environment.GetEnvironmentVariable("IAPGUI_BENCH_CAPTURE");
        if (string.IsNullOrEmpty(outPath)) return;

        // 可选：预填几行样例数据，便于检查表格样式
        if (Environment.GetEnvironmentVariable("IAPGUI_BENCH_SAMPLE") == "1")
        {
            foreach (var (size, label) in BenchService.Presets.Take(4))
            {
                _rows.Add(new BenchRow
                {
                    Label = label,
                    Bytes = size,
                    Sectors = IapImage.SectorCount(size),
                    EraseSeconds = 0.98,
                    TransferSeconds = size / 1024.0 / 29.0,
                    VerifySeconds = 0.06,
                    TotalSeconds = 1.04 + size / 1024.0 / 29.0,
                });
            }
            TxtPhase.Text = "样例数据（诊断模式）";
            PrgBar.Value = 100;
            TxtPercent.Text = "100%";
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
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
                    cw, ch, dpiX, dpiY, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(this);

                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var fs = File.Create(outPath);
                encoder.Save(fs);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"截图失败：{ex.Message}");
            }
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private void BuildSizeCheckBoxes()
    {
        foreach (var (size, label) in BenchService.Presets)
        {
            var cb = new CheckBox
            {
                Content = label,
                IsChecked = size is 64 * 1024 or 128 * 1024 or 512 * 1024,
                Foreground = (System.Windows.Media.Brush)FindResource("Text"),
                Margin = new Thickness(0, 0, 18, 8),
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = (size, label),
            };
            _sizeBoxes.Add(cb);
            SizePanel.Children.Add(cb);
        }
    }

    private List<(int Size, string Label)> SelectedSizes()
    {
        var list = new List<(int, string)>();
        foreach (var cb in _sizeBoxes)
        {
            if (cb.IsChecked == true && cb.Tag is ValueTuple<int, string> t)
                list.Add(t);
        }
        return list;
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (_running) return;

        var sizes = SelectedSizes();
        if (sizes.Count == 0)
        {
            MessageBox.Show(this, "请至少选择一个尺寸", "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(this,
            "测速会用合成镜像覆盖 App 区，完成后必须重新下载真实固件。\n\n继续？",
            "确认", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.OK) return;

        _running = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _rows.Clear();
        BtnStart.Visibility = Visibility.Collapsed;
        BtnStop.Visibility = Visibility.Visible;
        PrgBar.Value = 0;
        TxtPercent.Text = "0%";

        var progress = new Progress<DownloadProgress>(p =>
        {
            PrgBar.Value = p.Percent;
            TxtPercent.Text = $"{p.Percent:F0}%";
            TxtPhase.Text = p.Message;
        });

        try
        {
            for (int i = 0; i < sizes.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (size, label) = sizes[i];
                TxtPhase.Text = $"[{i + 1}/{sizes.Count}] {label} — 准备…";

                int idx = i;
                var row = await Task.Run(() =>
                {
                    // 每个尺寸前先把进度重置，避免上一个尺寸的 100% 残留
                    ((IProgress<DownloadProgress>)progress).Report(new DownloadProgress
                    {
                        Phase = "erase", Total = size, Done = 0,
                        Message = $"[{idx + 1}/{sizes.Count}] {label} — 擦除…",
                    });
                    return BenchService.RunOne(_dev, size, label, progress, ct);
                }, ct);

                _rows.Add(row);
            }

            TxtPhase.Text = $"完成：共 {_rows.Count} 个尺寸";
            TxtPhase.Foreground = (System.Windows.Media.Brush)FindResource("Ok");
        }
        catch (OperationCanceledException)
        {
            TxtPhase.Text = "已停止";
            TxtPhase.Foreground = (System.Windows.Media.Brush)FindResource("Warn");
        }
        catch (Exception ex)
        {
            TxtPhase.Text = $"失败：{ex.Message}";
            TxtPhase.Foreground = (System.Windows.Media.Brush)FindResource("Err");
            MessageBox.Show(this, ex.Message, "测速失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _running = false;
            _cts?.Dispose();
            _cts = null;
            BtnStart.Visibility = Visibility.Visible;
            BtnStop.Visibility = Visibility.Collapsed;
        }
    }

    private void OnStop(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            MessageBox.Show(this, "还没有结果", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"{"size",-10}{"sectors",8}{"erase",10}{"transfer",11}{"verify",9}{"total",10}{"KB/s",9}");
        foreach (var r in _rows)
        {
            sb.AppendLine($"{r.Label,-10}{r.Sectors,8}{r.EraseSeconds,9:F2}s" +
                          $"{r.TransferSeconds,10:F2}s{r.VerifySeconds,8:F2}s" +
                          $"{r.TotalSeconds,9:F2}s{r.KbPerSecond,8:F1}");
        }

        try
        {
            Clipboard.SetText(sb.ToString());
            TxtPhase.Text = "结果已复制到剪贴板";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"复制失败：{ex.Message}", "错误",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_running)
        {
            var r = MessageBox.Show(this, "测速进行中，确定关闭？", "确认",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK)
            {
                e.Cancel = true;
                return;
            }
            _cts?.Cancel();
        }
        base.OnClosing(e);
    }
}
