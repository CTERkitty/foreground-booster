using System.Text;
using System.Text.Json;

namespace Fb.Core;

/// <summary>
/// 会话文件的**局部**内容探测：只读头部/尾部约 4 KB，回答"这个文件关干净了吗""它是不是门禁文件"。
///
/// <para>
/// <b>为什么需要它。</b>启动自愈（<see cref="StartupRecovery"/>）原先对目录里每个文件先
/// <see cref="SnapshotReader.TryRead"/> 整文件解析，走到"是不是 Closed"这一条才 <c>continue</c>——
/// 本机实测该目录 744 个文件 / 35 MB，其中绝大多数是已正常关闭的会话，整读它们纯属浪费
/// （<c>recover --stale</c> 中位 9339 ms，其中绝大部分是被丢掉的结果）。尾记录只有一条且必然在
/// 文件末尾，所以"是否已关闭"这个问题用最后 4 KB 就能回答。
/// </para>
///
/// <para>
/// <b>与 <see cref="SnapshotReader"/> 的语义必须一致，否则会误判。</b>两条规则逐字照搬：
/// </para>
/// <list type="number">
///   <item><b>没写完的尾行不算数。</b>文件最后一个字节不是 <c>\n</c> 时，最后一行是被强杀时
///     截断的半行，<see cref="SnapshotReader"/> 会把它整行丢掉（计入
///     <see cref="SnapshotSession.PartialLinesDiscarded"/>），本类同样丢弃——<i>即使这段半行
///     恰好能解析成 JSON</i>。这条是安全关键：崩溃留下的半行里往往含有
///     <c>"op":"session-clos…</c> 这样的字样，把它当成关闭证据会直接导致回滚凭据被保留策略删掉。</item>
///   <item><b>窗口起点截断的行不算数。</b>只读最后 4 KB 时，第一个"行"通常只有后半截，
///     它既不是完整记录也不该被解析。</item>
/// </list>
///
/// <para>
/// <b>打开方式与 <see cref="SnapshotReader"/> 相同</b>（<see cref="FileShare.ReadWrite"/> |
/// <see cref="FileShare.Delete"/>）：正在被另一个进程追加写的会话文件也必须能读，否则
/// "正在跑的会话"会被误当成不可读。
/// </para>
///
/// <para>
/// <b>判定取"存在"而非"恰好是最后一条"。</b>正常关闭的会话，<c>session-closed</c> 是最后一条记录；
/// 但 <see cref="Restorer"/> 会在<b>已关闭</b>的文件上追加 <c>restore</c> 记录（审计轨迹落在
/// close 之后）。只认"最后一条"，那 2 个文件（本机实测）会被判成未关闭而白读一遍整文件；
/// 认"窗口内存在一条完整的 session-closed 行"则与
/// <see cref="SnapshotSession.HasCloseRecord"/>（任意位置有 close）的语义一致。
/// 反向的误判（把已关闭的当成未关闭）只会让调用方多读一次文件，是安全方向。
/// </para>
/// </summary>
public static class SessionTailProbe
{
    /// <summary>读文件尾部多少字节。单条会话记录几百字节，4 KB 足够覆盖尾记录管及其前一条。</summary>
    public const int TailWindowBytes = 4096;

    /// <summary>读文件头部多少字节（只为拿 <c>session-open</c> 里的 <c>trigger</c>）。</summary>
    public const int HeadWindowBytes = 4096;

    /// <summary>只读尾部窗口，判断这个会话是否已经写下 <c>session-closed</c>。</summary>
    public static bool IsClosed(string path) => Probe(path).IsClosed;

    /// <summary>只读尾部窗口，返回"是否已关闭""最后一条记录是什么 op""有没有门禁记录"。</summary>
    public static SessionTailProbeResult Probe(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new SessionTailProbeResult(false, false, null, false, 0, "empty path");
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.RandomAccess);

            var length = stream.Length;
            if (length == 0)
            {
                // 空文件：只有"文件存在"这一个事实，没有任何关闭证据。
                return new SessionTailProbeResult(true, false, null, false, 0, null);
            }

            var start = Math.Max(0L, length - TailWindowBytes);
            var count = (int)(length - start);
            var buffer = new byte[count];
            stream.Seek(start, SeekOrigin.Begin);

            var read = 0;
            while (read < count)
            {
                var n = stream.Read(buffer, read, count - read);
                if (n <= 0)
                {
                    break;
                }

                read += n;
            }

            return AnalyseTail(buffer.AsSpan(0, read), truncatedHead: start > 0, (int)length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new SessionTailProbeResult(false, false, null, false, 0, ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 只读文件首行并取出 <c>trigger</c>。返回 null 表示"没读到"（空文件、首行被截断、
    /// 没有 trigger 字段、读取失败）——调用方必须把 null 当成"无法判定"而不是"不是门禁"，
    /// 见 <see cref="SessionRetention"/> 的保守规则。
    /// </summary>
    public static string? ReadHeadTrigger(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.SequentialScan);

            var length = stream.Length;
            if (length == 0)
            {
                return null;
            }

            var take = (int)Math.Min(length, HeadWindowBytes);
            var buffer = new byte[take];
            var read = 0;
            while (read < take)
            {
                var n = stream.Read(buffer, read, take - read);
                if (n <= 0)
                {
                    break;
                }

                read += n;
            }

            var text = Encoding.UTF8.GetString(buffer, 0, read);
            var newline = text.IndexOf('\n');
            if (newline < 0)
            {
                // 首行都没写完：这份文件无法被识别，交给调用方的保守分支。
                return null;
            }

            var head = text[..newline].Trim();
            if (head.Length == 0)
            {
                return null;
            }

            using var document = JsonDocument.Parse(head);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return document.RootElement.TryGetProperty("trigger", out var trigger) &&
                   trigger.ValueKind == JsonValueKind.String
                ? trigger.GetString()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 从尾部字节里找证据。倒着扫描的原因：要回答的问题多数情况下由最后一行就能回答，
    /// 但"已关闭"是**存在性**判定（见类注释），所以窗口内所有完整行都会被看过——
    /// 窗口只有 4 KB，这仍然比整读 3.84 MB 便宜三个数量级。
    /// </summary>
    private static SessionTailProbeResult AnalyseTail(ReadOnlySpan<byte> bytes, bool truncatedHead, int fileLength)
    {
        if (bytes.Length == 0)
        {
            return new SessionTailProbeResult(true, false, null, false, 0, null);
        }

        var text = Encoding.UTF8.GetString(bytes);
        var endsWithNewline = bytes[^1] == (byte)'\n';
        var parts = text.Split('\n');
        var lastIndex = parts.Length - 1;

        var isClosed = false;
        var gateMarkerSeen = false;
        string? lastOp = null;

        for (var i = lastIndex; i >= 0; i--)
        {
            if (i == lastIndex && !endsWithNewline)
            {
                // 规则 1：被强杀留下的半行，整行丢弃（哪怕它能解析）。
                continue;
            }

            if (truncatedHead && i == 0)
            {
                // 规则 2：窗口起点切出来的半行，不可信。
                continue;
            }

            var line = parts[i].Trim();
            if (line.Length == 0 || !TryParseOp(line, out var op))
            {
                continue;
            }

            lastOp ??= op;
            if (string.Equals(op, SnapshotOps.SessionClosed, StringComparison.Ordinal))
            {
                isClosed = true;
            }
            else if (string.Equals(op, MemoryCleanJournal.GateOp, StringComparison.Ordinal))
            {
                // 门禁记录只由 trigger="scheduled-gate" 的会话写出，所以它出现即说明这是门禁文件。
                // 引用常量而不是字面量，避免与 T9 的分叉。
                gateMarkerSeen = true;
            }
        }

        return new SessionTailProbeResult(true, isClosed, lastOp, gateMarkerSeen, bytes.Length, null);
    }

    /// <summary>解析一行 jsonl 的 <c>op</c>；不是合法 JSON 对象、或 op 缺失/为空都算解析失败。</summary>
    private static bool TryParseOp(string line, out string op)
    {
        op = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!document.RootElement.TryGetProperty("op", out var element) ||
                element.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var value = element.GetString();
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            op = value;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

/// <summary>
/// 一次尾部探测的结果。<see cref="Readable"/> 为 false 时其余字段没有意义（<see cref="Error"/> 说明原因）。
/// </summary>
/// <param name="Readable">文件能否被打开读取。</param>
/// <param name="IsClosed">尾部窗口内存在一条完整的 <c>op:"session-closed"</c> 行。</param>
/// <param name="LastOp">窗口内最后一条可解析记录的 <c>op</c>（诊断用）。</param>
/// <param name="GateMarkerSeen">窗口内出现 <c>op:"mem-clean-gate"</c>（即门禁文件）。</param>
/// <param name="BytesRead">实际读到的尾字节数。</param>
/// <param name="Error">读取失败原因，成功时为 null。</param>
public readonly record struct SessionTailProbeResult(
    bool Readable,
    bool IsClosed,
    string? LastOp,
    bool GateMarkerSeen,
    int BytesRead,
    string? Error);
