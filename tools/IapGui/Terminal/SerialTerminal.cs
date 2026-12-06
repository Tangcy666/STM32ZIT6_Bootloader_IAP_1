using System.IO.Ports;

namespace IapGui.Terminal;

/// <summary>
/// 裸串口读循环，供普通串口终端使用。
///
/// 与 <see cref="Iap.IapClient"/> 的关系：**不拥有端口**。
/// 端口由主窗口统一创建与关闭，本类只在已打开的端口上启停读循环，
/// 这样切换功能页时端口保持打开，用户不会感到"断开-重连"。
///
/// 为什么用轮询而不是 BaseStream.ReadAsync：
///   SerialPort 的异步读一旦挂起，CancellationToken 无法中断它，
///   只能靠 Close() 解除——那就必须关闭端口。轮询 BytesToRead 则可在
///   一个休眠周期（2 ms）内退出，端口原样保留。
///
/// 线程模型：<see cref="DataReceived"/> 在后台线程触发，订阅方只应入队，
/// 由界面线程批量取出。
/// </summary>
public sealed class SerialTerminal : IDisposable
{
    private readonly SerialPort _port;
    private CancellationTokenSource? _cts;
    private Task? _readTask;
    private bool _disposed;

    /// <summary>收到一段原始字节。参数为独立副本，订阅方可安全持有。</summary>
    public event Action<byte[]>? DataReceived;

    public string PortName => _port.PortName;
    public int BaudRate => _port.BaudRate;
    public bool IsOpen => _port.IsOpen;

    /// <summary>绑定一个已打开的端口并立即开始读。端口由调用方负责开关。</summary>
    public SerialTerminal(SerialPort port)
    {
        _port = port;
        if (!_port.IsOpen) _port.Open();
        Start();
    }

    public void Start()
    {
        if (_readTask is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;
        _readTask = Task.Run(() => ReadLoop(ct));
    }

    /// <summary>停止读循环。最多阻塞一个轮询周期（约 2 ms）。</summary>
    public void Stop()
    {
        _cts?.Cancel();
        try { _readTask?.Wait(500); } catch { }

        _cts?.Dispose();
        _cts = null;
        _readTask = null;
    }

    private void ReadLoop(CancellationToken ct)
    {
        byte[] buf = new byte[4096];

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_port.IsOpen) break;

                int avail = _port.BytesToRead;
                if (avail <= 0)
                {
                    Thread.Sleep(2);        // 空转周期，决定 Stop() 的最坏延迟
                    continue;
                }

                int n = _port.Read(buf, 0, Math.Min(avail, buf.Length));
                if (n <= 0) continue;

                try
                {
                    DataReceived?.Invoke(buf.AsSpan(0, n).ToArray());
                }
                catch
                {
                    // 订阅方异常不能终止读循环，否则一次界面错误就再也收不到数据
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 端口被拔出或关闭：稍等后重试，由 IsOpen 判定退出
                if (ct.IsCancellationRequested) break;
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>发送原始字节。端口已关闭时抛 InvalidOperationException。</summary>
    public void Send(byte[] data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (data.Length == 0) return;
        _port.Write(data, 0, data.Length);
    }

    /// <summary>只停止读循环，**不关闭端口**——端口生命周期由主窗口管理。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
