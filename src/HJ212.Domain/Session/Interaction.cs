namespace HJ212.Domain.Session;

using HJ212.Domain.Protocol;

public enum InteractionState
{
    Idle,
    QnAckSent,
    DataUploading,
    Executing,
    ExeRtnSent,
    Completed,
    Failed,
    TimedOut
}

/// <summary>
/// 一次完整命令交互的聚合根，以原请求 QN 为关联键。
/// 时序：9011 → 数据分包（等 9014）→ 9012。
/// </summary>
public sealed class Interaction
{
    private static readonly Dictionary<InteractionState, InteractionState[]> Allowed = new()
    {
        [InteractionState.Idle] = [InteractionState.QnAckSent, InteractionState.DataUploading, InteractionState.Executing, InteractionState.ExeRtnSent, InteractionState.Completed, InteractionState.Failed],
        [InteractionState.QnAckSent] = [InteractionState.DataUploading, InteractionState.Executing, InteractionState.ExeRtnSent, InteractionState.Failed, InteractionState.TimedOut],
        [InteractionState.DataUploading] = [InteractionState.DataUploading, InteractionState.ExeRtnSent, InteractionState.Completed, InteractionState.Failed, InteractionState.TimedOut],
        [InteractionState.Executing] = [InteractionState.ExeRtnSent, InteractionState.Failed, InteractionState.TimedOut],
        [InteractionState.ExeRtnSent] = [InteractionState.Completed, InteractionState.Failed, InteractionState.TimedOut],
        [InteractionState.Completed] = [],
        [InteractionState.Failed] = [InteractionState.Idle],
        [InteractionState.TimedOut] = [InteractionState.Idle]
    };

    public Interaction(string requestQn, int cn, bool needDataAck)
    {
        RequestQn = requestQn;
        Cn = cn;
        NeedDataAck = needDataAck;
    }

    public string RequestQn { get; }
    public int Cn { get; }
    public bool NeedDataAck { get; }
    public InteractionState State { get; private set; } = InteractionState.Idle;
    public int SentFragments { get; private set; }
    public int AcknowledgedFragments { get; private set; }
    public int Retries { get; private set; }
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; private set; } = DateTimeOffset.UtcNow;

    /// <summary>待推发的数据分包（含分包标志的独立报文）。</summary>
    public List<Packet> PendingFragments { get; } = [];

    /// <summary>已发出的数据包 QN。上位机的 9014 使用数据 QN，而非原请求 QN。</summary>
    public HashSet<string> DataQns { get; } = new(StringComparer.Ordinal);

    /// <summary>分包全部应答后是否仍需发送 9012。</summary>
    public bool PendingExeRtn { get; set; }

    /// <summary>9012 的 ExeRtn：1 成功，非 1 表示执行失败。</summary>
    public string ExecutionResult { get; set; } = "1";

    /// <summary>登记一个已直接发出的数据包（现场机主动上报场景），使其 9014 可关联本交互。</summary>
    public void TrackSentPacket(string qn)
    {
        if (DataQns.Add(qn)) SentFragments++;
        if (State == InteractionState.Idle) Transition(InteractionState.DataUploading);
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public bool Matches(string qn) =>
        string.Equals(RequestQn, qn, StringComparison.Ordinal) || DataQns.Contains(qn);

    /// <summary>取下一包待发分包；已全部发完返回 null。</summary>
    public Packet? NextFragment()
    {
        if (SentFragments >= PendingFragments.Count) return null;
        var packet = PendingFragments[SentFragments];
        FragmentSent();
        return packet;
    }

    private void Transition(InteractionState next)
    {
        if (!Allowed[State].Contains(next))
            throw new InvalidOperationException($"非法状态迁移：{State} → {next}（QN={RequestQn}）");
        State = next;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void QnAckSent() => Transition(InteractionState.QnAckSent);

    public void StartDataUpload() => Transition(InteractionState.DataUploading);

    public void FragmentSent()
    {
        if (State != InteractionState.DataUploading) Transition(InteractionState.DataUploading);
        SentFragments++;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>已确认的数据包 QN：重复 9014 不应重复累加确认数（避免掩盖丢包/提前进下一包）。</summary>
    public HashSet<string> AcknowledgedQns { get; } = new(StringComparer.Ordinal);

    /// <summary>登记一个应答并返回是否为首次；重复帧返回 false，不累加计数。</summary>
    public bool FragmentAcknowledged(string dataQn)
    {
        if (!AcknowledgedQns.Add(dataQn)) return false;
        AcknowledgedFragments++;
        UpdatedAt = DateTimeOffset.UtcNow;
        return true;
    }

    public bool AllFragmentsAcknowledged(int total) => AcknowledgedFragments >= total;

    public void Executing() => Transition(InteractionState.Executing);

    public void ExeRtnSent() => Transition(InteractionState.ExeRtnSent);

    /// <summary>终态迁移做成幂等：超时清理与 9014 到达可能并发，重复 Complete 不应抛异常。</summary>
    public void Complete()
    {
        if (State is InteractionState.Completed or InteractionState.Failed) return;
        State = InteractionState.Completed;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    public void Fail() => Transition(InteractionState.Failed);

    public void Timeout()
    {
        if (State is InteractionState.Completed or InteractionState.Failed) return;
        State = InteractionState.TimedOut;
        UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>是否已超过给定时长未更新且仍未结束，供会话超时清理扫描使用。</summary>
    public bool IsExpired(TimeSpan timeout) =>
        State is not (InteractionState.Completed or InteractionState.Failed or InteractionState.TimedOut)
        && DateTimeOffset.UtcNow - UpdatedAt > timeout;

    public int Retry()
    {
        if (State == InteractionState.TimedOut)
            State = NeedDataAck ? InteractionState.DataUploading : InteractionState.QnAckSent;
        return ++Retries;
    }
}
