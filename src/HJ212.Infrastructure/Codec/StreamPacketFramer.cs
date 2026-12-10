using System.Text;

namespace HJ212.Infrastructure.Codec;

/// <summary>
/// 增量分帧器：HJ 212—2025 线路帧是纯 ASCII 文本（密文数据区也以 {0x..} Hex 文本表示），
/// 因此按 \r\n 包尾切帧。长度字段按明文计算，密文帧的文本实际更长，不能用来定位帧边界。
/// CRC 校验由 Packet.Decode 负责（解密后按明文校验），此处只做帧边界与长度防护。
/// </summary>
public sealed class StreamPacketFramer
{
    private readonly List<byte> _buffer = [];
    public const int MaxDataLength = 9999;
    // 密文 Hex 化后数据段会膨胀：每字节渲染为 {0xNN,}=6 字符。UI 允许单包 CP 到约 4000 字符，
    // 且关闭分包时可达 9999（MaxDataLength），按 6 倍膨胀约 60K，另加头部开销。
    // 原先 16K 上限会让自产的长密文帧被自家分帧器静默丢弃，故放宽到 128K。
    private const int MaxFrameLength = 128 * 1024;

    public IEnumerable<byte[]> Push(ReadOnlySpan<byte> data)
    {
        foreach (var b in data) _buffer.Add(b);
        var frames = new List<byte[]>();

        while (true)
        {
            var start = FindHeader();
            if (start < 0)
            {
                // 只保留末尾一个字符，防止跨块的 ## 被丢弃。
                if (_buffer.Count > 1) _buffer.RemoveRange(0, _buffer.Count - 1);
                break;
            }
            if (start > 0) _buffer.RemoveRange(0, start);
            if (_buffer.Count < 6) break;

            // 长度字段只做合法性校验（按明文的 ASCII 字符数），不用于定位帧边界。
            var lengthText = Encoding.ASCII.GetString(_buffer.GetRange(2, 4).ToArray());
            if (!int.TryParse(lengthText, out var length) || length is < 0 or > MaxDataLength)
            {
                _buffer.RemoveAt(0);
                continue;
            }

            var tail = FindCrLf(6);
            if (tail < 0)
            {
                // 尚未收到包尾：缓冲区过长说明是垃圾数据，丢弃一个字节继续找 ##。
                if (_buffer.Count > MaxFrameLength) _buffer.RemoveAt(0);
                break;
            }

            var total = tail + 2; // 含 \r\n
            if (total > MaxFrameLength)
            {
                _buffer.RemoveAt(0);
                continue;
            }

            frames.Add(_buffer.GetRange(0, total).ToArray());
            _buffer.RemoveRange(0, total);
        }

        return frames;
    }

    public void Reset() => _buffer.Clear();

    private int FindHeader()
    {
        for (var i = 0; i <= _buffer.Count - 2; i++)
            if (_buffer[i] == (byte)'#' && _buffer[i + 1] == (byte)'#') return i;
        return -1;
    }

    /// <summary>从 from 起查找 \r\n 的位置，返回 \r 的索引；无则 -1。</summary>
    private int FindCrLf(int from)
    {
        for (var i = from; i <= _buffer.Count - 2; i++)
            if (_buffer[i] == (byte)'\r' && _buffer[i + 1] == (byte)'\n') return i;
        return -1;
    }
}
