using System.Text;
using System.Windows;

namespace IapGui;

/// <summary>
/// 应用入口。启动阶段完成全局编码注册，之后再创建任何窗口。
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // GBK(936) 在 .NET 中需要显式注册 provider，否则 Encoding.GetEncoding(936) 抛异常。
        // 必须在任何界面构造前执行：串口终端在构造函数里就会用到它。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        base.OnStartup(e);
    }
}
