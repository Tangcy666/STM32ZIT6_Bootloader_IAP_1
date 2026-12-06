using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace IapGui.Terminal;

/// <summary>
/// 快捷指令槽。界面用 <see cref="INotifyPropertyChanged"/> 驱动编辑即时生效，
/// 持久化时由 TerminalView 转换成 <see cref="Settings.QuickCommandData"/>。
///
/// 槽位固定为 8 个，不提供增删：空槽就是一个空输入框，填上即用，
/// 比"添加/删除"少两个操作，也避免顺序变化导致用户找不到指令。
/// </summary>
public sealed class QuickCommand : INotifyPropertyChanged
{
    private string _text = string.Empty;
    private bool _hex;

    /// <summary>1 起的槽位号，仅用于界面显示与错误提示。</summary>
    public int Number { get; }

    public QuickCommand(int number) => Number = number;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            OnPropertyChanged();
        }
    }

    /// <summary>按十六进制解析该槽内容，而不是按当前编码当作文本发送。</summary>
    public bool Hex
    {
        get => _hex;
        set
        {
            if (_hex == value) return;
            _hex = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
