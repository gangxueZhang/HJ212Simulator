using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using HJ212.Application.Logging;
using HJ212.Application.Ports;
using HJ212.Infrastructure.Codec;

namespace HJ212.Infrastructure.Networking;

/// <summary>TCP 客户端适配器：主动连接采集器，断线后按退避策略重连。</summary>
public sealed class TcpClientTransport : ITcpTransport
{
    private readonly Channel<ReadOnlyMemory<byte>> _incoming = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _lifetime;
    private TransportConfig _config = new(TransportMode.Client);

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;
    public event EventHandler<ConnectionState>? StateChanged;

    public async Task StartAsync(TransportConfig config, CancellationToken ct)
    {
        _config = config;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        AppLog.Info("TcpClient", $"启动客户端传输：目标 {config.Host}:{config.Port}，自动重连={config.AutoReconnect}，间隔={config.ReconnectDelayMs}ms，连接超时=5000ms");
        _ = Task.Run(() => RunAsync(_lifetime.Token), _lifetime.Token);
        await Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            attempt++;
            var nextState = _config.AutoReconnect && attempt > 1
                ? ConnectionState.Reconnecting : ConnectionState.Connecting;
            SetState(nextState);
            AppLog.Info("TcpClient", $"第 {attempt} 次连接尝试 → {_config.Host}:{_config.Port}（状态 {nextState}）");
            try
            {
                var client = new TcpClient { NoDelay = true };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(5000);
                await client.ConnectAsync(_config.Host, _config.Port, timeout.Token);
                _client = client;
                _stream = client.GetStream();
                SetState(ConnectionState.Connected);
                AppLog.Info("TcpClient", $"连接成功：{_config.Host}:{_config.Port}，本地端点 {client.Client.LocalEndPoint}，第 {attempt} 次尝试");
                await ReceiveLoopAsync(_stream, ct);
                AppLog.Warn("TcpClient", "接收循环结束（对端关闭或读到 EOF）");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                AppLog.Debug("TcpClient", "连接尝试被取消（正常停止）");
                break;
            }
            catch (OperationCanceledException ex)
            {
                AppLog.Warn("TcpClient", $"连接超时（5 秒）：{_config.Host}:{_config.Port}", ex);
                SetState(ConnectionState.Failed);
            }
            catch (Exception ex)
            {
                AppLog.Error("TcpClient", $"连接/接收失败：{_config.Host}:{_config.Port} → {ex.GetType().Name}: {ex.Message}", ex);
                SetState(ConnectionState.Failed);
            }
            finally
            {
                await CloseSocketAsync();
            }

            if (!_config.AutoReconnect)
            {
                AppLog.Info("TcpClient", "自动重连已关闭，连接循环结束");
                break;
            }
            AppLog.Info("TcpClient", $"计划 {_config.ReconnectDelayMs}ms 后重连");
            try { await Task.Delay(_config.ReconnectDelayMs, ct); }
            catch (OperationCanceledException) { break; }
        }
        SetState(ConnectionState.Disconnected);
        AppLog.Info("TcpClient", "客户端传输已停止");
    }

    private async Task ReceiveLoopAsync(NetworkStream stream, CancellationToken ct)
    {
        var framer = new StreamPacketFramer();
        var buffer = new byte[8192];
        while (!ct.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;
            var frames = framer.Push(buffer.AsSpan(0, read)).ToList();
            if (frames.Count > 0)
                AppLog.Debug("TcpClient", $"收到 {read} 字节，拆出 {frames.Count} 帧");
            foreach (var frame in frames)
                await _incoming.Writer.WriteAsync(frame, ct);
        }
    }

    public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        // 心跳/上报/应答/手工发送可能并发，写 Socket 必须串行化，否则帧会交错（I6）。
        await _writeLock.WaitAsync(ct);
        try
        {
            var stream = _stream ?? throw new InvalidOperationException("TCP 未连接");
            await stream.WriteAsync(frame, ct);
            await stream.FlushAsync(ct);
            AppLog.Debug("TcpClient", $"已发送 {frame.Length} 字节");
        }
        finally { _writeLock.Release(); }
    }

    public IAsyncEnumerable<ReadOnlyMemory<byte>> ReceiveAsync(CancellationToken ct) => _incoming.Reader.ReadAllAsync(ct);

    private void SetState(ConnectionState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, state);
    }

    private async ValueTask CloseSocketAsync()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
        await ValueTask.CompletedTask;
    }

    private bool _disposed;

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return; // 幂等：重复 Stop/Dispose 不应在已释放的 CTS 上抛异常
        _disposed = true;
        var lifetime = _lifetime;
        _lifetime = null;
        lifetime?.Cancel();
        await CloseSocketAsync();
        _incoming.Writer.TryComplete();
        lifetime?.Dispose();
        _writeLock.Dispose();
    }
}

/// <summary>TCP 服务端适配器：监听端口，接受采集器连接，每连接一个独立会话。</summary>
public sealed class TcpServerTransport : ITcpTransport
{
    private readonly Channel<ReadOnlyMemory<byte>> _incoming = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
    private readonly ConcurrentDictionary<Guid, ClientConnection> _clients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _lifetime;

    /// <summary>单个采集器连接：持有独立写锁，避免多任务写同一 Socket 造成帧交错。</summary>
    private sealed class ClientConnection(TcpClient client, NetworkStream stream)
    {
        public TcpClient Client { get; } = client;
        public NetworkStream Stream { get; } = stream;
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
    }

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;
    public event EventHandler<ConnectionState>? StateChanged;

    public Task StartAsync(TransportConfig config, CancellationToken ct)
    {
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _listener = new TcpListener(IPAddress.Any, config.Port);
        _listener.Start(config.MaxClients);
        SetState(ConnectionState.Listening);
        AppLog.Info("TcpServer", $"监听已启动：0.0.0.0:{config.Port}，最大排队={config.MaxClients}");
        _ = Task.Run(() => AcceptLoopAsync(_lifetime.Token), _lifetime.Token);
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                AppLog.Error("TcpServer", "接受连接失败", ex);
                break;
            }
            client.NoDelay = true;
            var id = Guid.NewGuid();
            var connection = new ClientConnection(client, client.GetStream());
            _clients[id] = connection;
            AppLog.Info("TcpServer", $"客户端接入 {id:N}：{client.Client.RemoteEndPoint}，当前在线 {_clients.Count}");
            _ = Task.Run(() => ReceiveLoopAsync(id, connection, ct), ct);
        }
        SetState(ConnectionState.Disconnected);
        AppLog.Info("TcpServer", "监听已停止");
    }

    private async Task ReceiveLoopAsync(Guid id, ClientConnection connection, CancellationToken ct)
    {
        var framer = new StreamPacketFramer();
        var buffer = new byte[8192];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await connection.Stream.ReadAsync(buffer, ct);
                if (read == 0) break;
                var frames = framer.Push(buffer.AsSpan(0, read)).ToList();
                if (frames.Count > 0)
                    AppLog.Debug("TcpServer", $"客户端 {id:N} 收到 {read} 字节，拆出 {frames.Count} 帧");
                foreach (var frame in frames)
                    await _incoming.Writer.WriteAsync(frame, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException ex) { AppLog.Warn("TcpServer", $"客户端 {id:N} 连接中断", ex); }
        catch (Exception ex) { AppLog.Error("TcpServer", $"客户端 {id:N} 接收异常", ex); }
        finally
        {
            if (_clients.TryRemove(id, out var removed))
            {
                removed.Stream.Dispose();
                removed.Client.Dispose();
                removed.WriteLock.Dispose();
                AppLog.Info("TcpServer", $"客户端 {id:N} 已断开，当前在线 {_clients.Count}");
            }
        }
    }

    public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        foreach (var pair in _clients.ToArray())
        {
            var connection = pair.Value;
            await connection.WriteLock.WaitAsync(ct);
            try
            {
                await connection.Stream.WriteAsync(frame, ct);
                await connection.Stream.FlushAsync(ct);
            }
            catch (IOException ex) { AppLog.Warn("TcpServer", $"向客户端 {pair.Key:N} 发送失败，连接移除", ex); _clients.TryRemove(pair.Key, out _); }
            catch (ObjectDisposedException ex) { AppLog.Warn("TcpServer", $"向客户端 {pair.Key:N} 发送失败（已释放），连接移除", ex); _clients.TryRemove(pair.Key, out _); }
            finally { connection.WriteLock.Release(); }
        }
        AppLog.Debug("TcpServer", $"广播发送 {frame.Length} 字节至 {_clients.Count} 个客户端");
    }

    public IAsyncEnumerable<ReadOnlyMemory<byte>> ReceiveAsync(CancellationToken ct) => _incoming.Reader.ReadAllAsync(ct);

    private void SetState(ConnectionState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, state);
    }

    private bool _disposed;

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask; // 幂等
        _disposed = true;
        _lifetime?.Cancel();
        _listener?.Stop();
        foreach (var connection in _clients.Values)
        {
            connection.Stream.Dispose();
            connection.Client.Dispose();
            connection.WriteLock.Dispose();
        }
        _clients.Clear();
        _incoming.Writer.TryComplete();
        _lifetime?.Dispose();
        return ValueTask.CompletedTask;
    }
}
