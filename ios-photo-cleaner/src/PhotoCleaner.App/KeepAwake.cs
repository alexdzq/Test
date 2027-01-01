using System.Runtime.InteropServices;

namespace PhotoCleaner.App;

/// <summary>备份和删除期间不让电脑自动睡眠。</summary>
public sealed partial class KeepAwake : IDisposable
{
    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    private readonly Timer? _timer;

    public KeepAwake()
    {
        // ES_SYSTEM_REQUIRED 每次调用只重置一次空闲计时，所以定时调用，不依赖具体线程。
        if (OperatingSystem.IsWindows()) _timer = new Timer(_ => SetThreadExecutionState(1), null, 0, 30_000);
    }

    public void Dispose() => _timer?.Dispose();
}
