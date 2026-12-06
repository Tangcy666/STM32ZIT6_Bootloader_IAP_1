using System.Windows;

namespace IapGui;

/// <summary>
/// 设置窗口。目前只有接收区字体大小一项，结构按"分组 + 逐项设置"预留，
/// 后续增加同类显示项时直接往下排即可。
///
/// 改动**立即生效**（回调应用到主界面），关闭窗口时由主窗口统一保存，
/// 因此不需要"确定/取消"——这种单值设置多两个按钮只会让人犹豫。
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>接收区字体默认值，与 AppSettings 保持一致。</summary>
    public const double DefaultFontSize = 12;

    private readonly Action<double>? _apply;

    public SettingsWindow(double fontSize, Action<double> apply)
    {
        InitializeComponent();

        _apply = apply;
        SldFont.Value = Clamp(fontSize);
        UpdateReadout();
    }

    private static double Clamp(double v) =>
        v < SldMin ? SldMin : v > SldMax ? SldMax : v;

    private const double SldMin = 8;
    private const double SldMax = 24;

    private void OnFontChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // 构造期间 Slider 还没有初始值，此时 TxtFontValue 可能仍为 null
        if (TxtFontValue is null) return;

        UpdateReadout();
        _apply?.Invoke(Math.Round(e.NewValue));
    }

    private void UpdateReadout()
    {
        double v = Math.Round(SldFont.Value);
        TxtFontValue.Text = $"{v:F0} pt";
        TxtPreview.FontSize = v;
    }

    private void OnReset(object sender, RoutedEventArgs e) => SldFont.Value = DefaultFontSize;

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
