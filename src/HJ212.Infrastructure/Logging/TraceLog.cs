using System.Collections.Concurrent;
using System.Text;
using HJ212.Application.Ports;

namespace HJ212.Infrastructure.Logging;

/// <summary>内存环形日志 + 按日期文件落盘，UI 通过事件订阅实时刷新。</summary>
public sealed class TraceLog : ITraceLog, IDisposable
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private readonly int _capacity;
    private readonly string? _directory;
    private readonly SemaphoreSlim _fileLock = new(1, 1);

    public TraceLog(int capacity = 5000, string? directory = null)
    {
        _capacity = capacity;
        _directory = directory;
    }

    public event EventHandler<LogEntry>? EntryAdded;

    public void Write(LogEntry entry)
    {
        _entries.Enqueue(entry);
        while (_entries.Count > _capacity) _entries.TryDequeue(out _);
        EntryAdded?.Invoke(this, entry);
        if (_directory is null) return;

        _ = Task.Run(async () =>
        {
            // ConfigureAwait(false)：续体不依赖发起线程的 SynchronizationContext，
            // 避免 UI 线程退出后写任务永不完成（与 AppLog 相同的问题模式）。
            await _fileLock.WaitAsync().ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(_directory);
                var path = Path.Combine(_directory, $"hj212-{entry.Time:yyyyMMdd}.log");
                // 完整审计字段：时间/方向/CN(名称)/QN/分片/注入/CRC 结果/线路帧/明文。
                var line = string.Join('\t',
                    entry.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                    entry.Direction,
                    $"CN={entry.Cn}({entry.CnName})",
                    $"QN={entry.Qn}",
                    entry.Fragment ?? "-",
                    entry.Injection ?? "-",
                    $"CrcOk={entry.CrcOk}",
                    entry.Raw,
                    entry.Plain,
                    entry.Diagnostic?.Replace("\n", " | ", StringComparison.Ordinal) ?? "-") + "\n";
                await File.AppendAllTextAsync(path, line, Encoding.UTF8).ConfigureAwait(false);
            }
            catch (IOException) { }
            finally { _fileLock.Release(); }
        });
    }

    public IReadOnlyList<LogEntry> Recent(int count = 500) => _entries.Reverse().Take(count).ToList();

    public void Clear() => _entries.Clear();

    public void Dispose() => _fileLock.Dispose();
}
