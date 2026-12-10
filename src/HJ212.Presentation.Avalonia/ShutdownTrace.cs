namespace HJ212.Presentation.Avalonia;

/// <summary>
/// 关闭链路诊断：绕过 AppLog 的异步写盘（其续体依赖 UI 线程 SynchronizationContext，
/// UI 线程一旦卡死就再也写不出来），直接用同步 File.AppendAllText 记录每一步。
/// </summary>
public static class ShutdownTrace
{
    private static readonly string FilePath =
        Path.Combine(AppContext.BaseDirectory, "logs", "shutdown-trace.log");

    public static void Log(string step)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath,
                $"{DateTime.Now:HH:mm:ss.fff} [T{Environment.CurrentManagedThreadId}] {step}\n");
        }
        catch { /* 诊断自身绝不能影响主流程 */ }
    }
}
