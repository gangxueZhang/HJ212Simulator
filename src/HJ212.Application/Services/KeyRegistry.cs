using HJ212.Domain.Simulation;

namespace HJ212.Application.Services;

/// <summary>
/// 按 MN 隔离的运行时密钥表。
/// HJ 212—2025 中密钥是上位机与单台现场机（MN）之间的共享密钥：不同 MN 的
/// 1014 下发应各自独立，不能因为其中一台更新了密钥就让另一台的报文解不开。
/// 每个 MN 首次出现时以“用户配置的初始密钥”建槽；1014 只更新该帧 MN 的槽位。
/// 空字符串表示不加密（明文），必须原样保留，不能归一化成全 0 密钥。
/// </summary>
public sealed class KeyRegistry
{
    private sealed record Slot(string Key, DateTimeOffset CreatedAt);

    private readonly object _gate = new();
    private string _configuredInitialKey;
    private readonly Dictionary<string, Slot> _byMn = new(StringComparer.Ordinal);

    public KeyRegistry(string? configuredInitialKey)
    {
        // 保留空字符串语义：空 = 明文，不能当成全 0 密钥。
        _configuredInitialKey = configuredInitialKey?.Trim() ?? string.Empty;
    }

    /// <summary>用户配置的初始密钥（不随 1014 更新而改变），供新 MN 建槽使用。</summary>
    public string ConfiguredInitialKey => _configuredInitialKey;

    private static string NormalizeMn(string? mn) => string.IsNullOrWhiteSpace(mn) ? string.Empty : mn.Trim();

    private Slot GetSlot(string? mn)
    {
        var key = NormalizeMn(mn);
        lock (_gate)
        {
            if (!_byMn.TryGetValue(key, out var slot))
            {
                slot = new Slot(_configuredInitialKey, DateTimeOffset.UtcNow);
                _byMn[key] = slot;
            }
            return slot;
        }
    }

    /// <summary>
    /// 取某 MN 当前使用的密钥；未登记则以初始密钥建立独立槽位。
    /// 返回值可能为空字符串，表示明文传输。
    /// </summary>
    public string Get(string? mn) => GetSlot(mn).Key;

    /// <summary>取某 MN 的密钥材料快照（含创建时间），供 Station 构造使用。</summary>
    public KeyMaterial Material(string? mn)
    {
        var slot = GetSlot(mn);
        // KeyMaterial 要求非空密钥；明文场景用全 0 占位，但实际加解密由 Get() 的空值决定。
        var keyForMaterial = string.IsNullOrEmpty(slot.Key) ? new string('0', 16) : slot.Key;
        return new KeyMaterial(keyForMaterial, slot.CreatedAt);
    }

    /// <summary>
    /// 用户显式修改「配置密钥」（Key 文本框 / SM4 开关 / 场景切换）时调用：
    /// 用新配置覆盖所有 MN 的运行时密钥槽。与 1014 只更新单个 MN 的 Update 语义相反——
    /// 用户改配置意味着"从此用这把密钥"，旧的 1014 临时密钥全部作废。
    /// 空字符串保留为明文。
    /// </summary>
    public void Configure(string? configuredKey)
    {
        _configuredInitialKey = configuredKey?.Trim() ?? string.Empty;
        lock (_gate) _byMn.Clear();
    }

    /// <summary>更新某 MN 的密钥（1014 下发），其它 MN 不受影响。</summary>
    public void Update(string? mn, string newKey, DateTimeOffset at)
    {
        var key = NormalizeMn(mn);
        lock (_gate)
        {
            _byMn[key] = new Slot(newKey.Trim(), at);
        }
    }

    /// <summary>该 MN 是否已登记过（用于诊断日志区分新设备与已更新设备）。</summary>
    public bool IsRegistered(string? mn)
    {
        lock (_gate) return _byMn.ContainsKey(NormalizeMn(mn));
    }
}
