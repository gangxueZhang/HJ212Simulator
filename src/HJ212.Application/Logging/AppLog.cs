using System.Collections.Concurrent;
using System.Text;

namespace HJ212.Application.Logging;

/// <summary>诊断日志级别。数值越大越严重。</summary>
public enum DiagLevel { Debug = 0, Info = 1, Warn = 2, Error = 3, Fatal = 4 }

/// <summary>一条诊断日志：时间、级别、线程、来源模块、消息、异常全文。</summary>
public sealed record DiagEntry(
    DateTimeOffset Time,
    DiagLevel Level,
    int ThreadId,
    string Source,
    string Message,
    string? ExceptionText);

/// <summary>
/// 全局诊断日志：与协议收发日志（TraceLog）互补，记录程序生命周期、连接状态机、
/// 用户操作、后台任务与异常堆栈。按日写入 logs/hj212-diagnostic-yyyyMMdd.log，
/// 同时在内存保留环形缓冲，供界面「诊断日志」窗口实时查看。
/// 所有写操作都吞掉自身异常，日志系统绝不能影响主流程。
/// </summary>
public static class AppLog
{
    private const int Capacity = 5000;
    private static readonly ConcurrentQueue<DiagEntry> Entries = new();
    private static readonly SemaphoreSlim FileLock = new(1, 1);
    // 跟踪已提交但可能尚未落盘的写任务：FlushAsync 必须等它们全部完成，
    // 否则进程退出时最后几条日志（往往正是崩溃线索）会随 fire-and-forget 任务一起丢失。
    private static readonly object WriteTasksGate = new();
    private static readonly List<Task> PendingWrites = [];
    private static string _directory = Path.Combine(AppContext.BaseDirectory, "logs");
    private static DiagLevel _minLevel = DiagLevel.Debug;
    private static bool _enabled = true;

    /// <summary>新日志到达时触发（可能在后台线程，订阅方需自行切回 UI 线程）。</summary>
    public static event EventHandler<DiagEntry>? EntryAdded;

    /// <summary>当前诊断日志目录，可由启动代码/测试覆盖。</summary>
    public static string Directory
    {
        get => _directory;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            _directory = value;
        }
    }

    /// <summary>当前日期对应的诊断日志文件完整路径。</summary>
    public static string CurrentFilePath =>
        Path.Combine(_directory, $"hj212-diagnostic-{DateTime.Now:yyyyMMdd}.log");

    public static bool Enabled { get => _enabled; set => _enabled = value; }

    public static DiagLevel MinimumLevel { get => _minLevel; set => _minLevel = value; }

    public static void Debug(string source, string message, Exception? ex = null) =>
        Write(DiagLevel.Debug, source, message, ex);

    public static void Info(string source, string message, Exception? ex = null) =>
        Write(DiagLevel.Info, source, message, ex);

    public static void Warn(string source, string message, Exception? ex = null) =>
        Write(DiagLevel.Warn, source, message, ex);

    public static void Error(string source, string message, Exception? ex = null) =>
        Write(DiagLevel.Error, source, message, ex);

    public static void Fatal(string source, string message, Exception? ex = null) =>
        Write(DiagLevel.Fatal, source, message, ex);

    /// <summary>取最近若干条（新的在前）。</summary>
    public static IReadOnlyList<DiagEntry> Recent(int count = 500) =>
        Entries.Reverse().Take(Math.Max(0, count)).ToList();

    public static int Count => Entries.Count;

    public static void Clear() => Entries.Clear();

    /// <summary>等待已提交的写入任务真正落盘。退出前调用，避免丢最后几行。</summary>
    public static async Task FlushAsync()
    {
        // 先快照当前待写任务，逐个 await；写完后任务会自行从集合移除。
        Task[] pending;
        lock (WriteTasksGate) pending = PendingWrites.ToArray();
        try
        {
            // 必须设置上限：ProcessExit 阶段调用时，若个别写任务因故无法完成，
            // 无限等待会把整个进程卡死在退出路径上（曾导致关窗后进程残留）。
            var all = Task.WhenAll(pending);
            await Task.WhenAny(all, Task.Delay(2000)).ConfigureAwait(false);
        }
        catch { /* 单条写入失败不应阻断退出 */ }
    }

    /// <summary>用系统文件管理器打开日志目录；失败时只记录，不抛出。</summary>
    public static void OpenLogDirectory()
    {
        try
        {
            System.IO.Directory.CreateDirectory(_directory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_directory}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Warn("AppLog", "打开日志目录失败", ex);
        }
    }

    private static void Write(DiagLevel level, string source, string message, Exception? ex)
    {
        if (!_enabled || level < _minLevel) return;
        try
        {
            var entry = new DiagEntry(
                DateTimeOffset.Now,
                level,
                Environment.CurrentManagedThreadId,
                source ?? "-",
                Sanitize(message),
                ex?.ToString());

            Entries.Enqueue(entry);
            while (Entries.Count > Capacity) Entries.TryDequeue(out _);

            try { EntryAdded?.Invoke(typeof(AppLog), entry); }
            catch { /* 订阅方异常不能影响日志写入 */ }

            var writeTask = WriteToFileAsync(entry);
            lock (WriteTasksGate)
            {
                PendingWrites.Add(writeTask);
                // 完成后自行移除，避免集合无限增长；在锁内登记+清理保证 FlushAsync 快照一致。
                _ = writeTask.ContinueWith(t =>
                {
                    lock (WriteTasksGate) PendingWrites.Remove(t);
                }, TaskScheduler.Default);
            }
        }
        catch { /* 诊断日志自身失败必须静默 */ }
    }

    private static async Task WriteToFileAsync(DiagEntry entry)
    {
        try
        {
            // ConfigureAwait(false) 是关键：写任务多由 UI 线程发起，若续体捕获 UI
            // SynchronizationContext，UI 主循环结束后这些续体永远不会执行，任务永不完成，
            // 退出时 FlushAsync 等待它们会把进程卡死（关窗后进程残留的根因）。
            await FileLock.WaitAsync().ConfigureAwait(false);
            try
            {
                System.IO.Directory.CreateDirectory(_directory);
                var sb = new StringBuilder(256);
                sb.Append(entry.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                sb.Append(" [").Append(entry.Level.ToString().ToUpperInvariant().PadRight(5)).Append(']');
                sb.Append(" [T").Append(entry.ThreadId.ToString().PadLeft(4, '0')).Append(']');
                sb.Append(' ').Append(entry.Source).Append(" | ").Append(entry.Message).Append('\n');
                if (!string.IsNullOrEmpty(entry.ExceptionText))
                    sb.Append("    异常：").Append(entry.ExceptionText!.Replace("\n", "\n    ", StringComparison.Ordinal)).Append('\n');
                await File.AppendAllTextAsync(CurrentFilePath, sb.ToString(), Encoding.UTF8).ConfigureAwait(false);
            }
            finally { FileLock.Release(); }
        }
        catch { /* 磁盘不可写、文件占用等都不影响程序 */ }
    }

    private static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Replace("\r\n", " | ", StringComparison.Ordinal)
                   .Replace('\r', ' ')
                   .Replace('\n', ' ');
    }
}
