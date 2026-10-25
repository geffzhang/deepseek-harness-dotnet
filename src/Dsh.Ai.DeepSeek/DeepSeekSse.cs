namespace Dsh.Ai.DeepSeek;

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

/// <summary>一个完整的 SSE 帧。</summary>
/// <param name="Data">拼好的 <c>data</c> 缓冲（行间以 <c>\n</c> 连接，尾随的那个已被去掉）。</param>
/// <param name="Event">帧里显式给出的 <c>event</c> 名；没给时为 <see langword="null"/>。</param>
/// <param name="Id">帧里给出的事件 id；没给过时为 <see langword="null"/>。</param>
public readonly record struct SseFrame(string Data, string? Event, string? Id);

/// <summary>按 WHATWG 规范把字节流切成 SSE 帧。</summary>
/// <remarks>
/// <para>
/// <b>为什么自己写而不是找库：</b> 上游用的是 <c>eventsource-parser</c>，那个包的
/// 全部价值就在这个文件里的六十来行（真正的 <c>EventSource</c> 还有重连、last-event-id
/// 持久化、MIME 校验，本适配器一条都用不到）。为了这六十行引一个包，
/// 会把"帧边界怎么切"这件事变成一次外部依赖升级才能改的决定。
/// </para>
/// <para>
/// <b>三条必须照规范的细节：</b>
/// </para>
/// <list type="number">
/// <item><description>
/// 行终止符有三种：<c>\r\n</c>、单独的 <c>\r</c>、单独的 <c>\n</c>。
/// 一个块恰好以 <c>\r</c> 结尾时，<b>不能</b>立刻断定下一行已经开始——
/// 下一个块的第一个字符可能是一个 <c>\n</c>，属于同一个终止符。
/// 判错的症状是"每帧之间少一个字符"或者"凭空多出一行空行"，而后者会提前派发事件。
/// </description></item>
/// <item><description>
/// <b>未终止的尾部不算一个事件。</b> 一个 <c>data:</c> 行之后流就断了，那半个事件必须丢掉：
/// 把它派发出去等于把一段可能被截断的 JSON 当完整响应处理。
/// 这条正是上游注释里点名的那一句。
/// </description></item>
/// <item><description>
/// <b>注释是心跳，不是内容。</b> 以 <c>:</c> 开头的行会调用一次活动回调——
/// 它不产出事件，但证明连接还活着。不调的话，一条安静但健康的流会在
/// 空闲超时到点时被误杀。
/// </description></item>
/// </list>
/// </remarks>
internal sealed class SseFramer
{
    private readonly StringBuilder _data = new();
    private readonly StringBuilder _line = new();
    private string? _event;
    private string? _lastId;
    private bool _skipNextLineFeed;

    /// <summary>喂入一段解码后的文本，产出其中已经完整的帧。</summary>
    /// <param name="text">解码后的字符块。</param>
    /// <param name="frames">已完成的帧追加到这里。</param>
    /// <param name="activity">活动回调（心跳注释与已派发的帧）。</param>
    public void Append(string text, List<SseFrame> frames, Action? activity)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (_skipNextLineFeed)
            {
                _skipNextLineFeed = false;
                if (c == '\n')
                {
                    continue;
                }
            }

            if (c == '\r')
            {
                _skipNextLineFeed = true;
                ConsumeLine(frames, activity);
            }
            else if (c == '\n')
            {
                ConsumeLine(frames, activity);
            }
            else
            {
                _line.Append(c);
            }
        }
    }

    private void ConsumeLine(List<SseFrame> frames, Action? activity)
    {
        var line = _line.ToString();
        _line.Clear();

        if (line.Length == 0)
        {
            Dispatch(frames, activity);
            return;
        }

        if (line[0] == ':')
        {
            activity?.Invoke();
            return;
        }

        var colon = line.IndexOf(':', StringComparison.Ordinal);
        string field;
        string value;
        if (colon < 0)
        {
            field = line;
            value = string.Empty;
        }
        else
        {
            field = line[..colon];
            // 规范：冒号之后若第一个字符是空格，去掉**一个**。
            value = colon + 1 < line.Length && line[colon + 1] == ' '
                ? line[(colon + 2)..]
                : line[(colon + 1)..];
        }

        switch (field)
        {
            case "data":
                _data.Append(value).Append('\n');
                break;
            case "event":
                _event = value;
                break;
            case "id":
                // 含 NUL 的 id 按规范忽略。
                if (!value.Contains('\0', StringComparison.Ordinal))
                {
                    _lastId = value;
                }

                break;
            default:
                // `retry` 与未知字段都没有消费者：本适配器不重连，重试由策略层负责。
                break;
        }
    }

    private void Dispatch(List<SseFrame> frames, Action? activity)
    {
        if (_data.Length == 0)
        {
            // 空派发（比如一个只有注释的心跳块）：不产出事件，事件名一并清掉。
            _event = null;
            return;
        }

        var data = _data.ToString(0, _data.Length - 1);
        _data.Clear();
        var name = _event;
        _event = null;
        frames.Add(new SseFrame(data, name, _lastId));
        activity?.Invoke();
    }
}

/// <summary>解码 SSE 并产出 JSON 事件（上游 <c>sse.ts</c>）。</summary>
/// <remarks>
/// <b>JSON 错误是 provider 失败，不是传输失败。</b> 上游注释把这条单独写出来，
/// 因为两种分类的下游动作完全不同：传输失败值得重试，而"这个端点返回了不是 JSON 的东西"
/// 重试一次会得到同样的东西。这里统一归 <see cref="DeepSeekErrorCodes.MalformedResponse"/>，
/// 它不在默认可重试集合里。
/// </remarks>
public static class DeepSeekSse
{
    /// <summary>解码完整 SSE 帧，不把未终止的尾部当成事件。</summary>
    /// <param name="body">provider 响应体。</param>
    /// <param name="activity">给空闲看门狗打拍子：事件与心跳注释都会触发。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>JSON 事件（含 <c>message_stop</c>）；完成与否由翻译器判定。</returns>
    /// <exception cref="LlmError">帧里的 JSON 坏、不是对象、事件名不一致，或带内错误事件。</exception>
    public static async IAsyncEnumerable<JsonElement> ParseAsync(
        Stream body,
        Action? activity = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);

        var framer = new SseFramer();
        var frames = new List<SseFrame>();
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[8192];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        var first = true;

        while (true)
        {
            var read = await body.ReadAsync(bytes, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                // 未终止的尾部刻意不处理：见 `SseFramer` 的注释第 2 条。
                yield break;
            }

            var count = decoder.GetChars(bytes, 0, read, chars, 0);
            var text = new string(chars, 0, count);
            if (first)
            {
                first = false;
                // TextDecoder 默认丢掉前导 BOM；.NET 的解码器保留它，
                // 于是第一位如果是 U+FEFF 会进到行缓冲里，把第一行的字段名变成 "\uFEFFdata"。
                if (text.Length > 0 && text[0] == '\uFEFF')
                {
                    text = text[1..];
                }
            }

            frames.Clear();
            framer.Append(text, frames, activity);
            for (var index = 0; index < frames.Count; index++)
            {
                yield return Decode(frames[index]);
            }
        }
    }

    private static JsonElement Decode(SseFrame frame)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(frame.Data);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new LlmError(
                "DeepSeek Messages SSE contains invalid JSON",
                DeepSeekErrorCodes.MalformedResponse);
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new LlmError(
                "DeepSeek Messages expected a JSON object",
                DeepSeekErrorCodes.MalformedResponse);
        }

        var type = root.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String
            ? typeElement.GetString()
            : null;
        if (type is null
            || (frame.Event is { } declared && !string.Equals(declared, type, StringComparison.Ordinal)))
        {
            throw new LlmError(
                "DeepSeek Messages SSE event type mismatch",
                DeepSeekErrorCodes.MalformedResponse);
        }

        if (string.Equals(type, "error", StringComparison.Ordinal))
        {
            // 带内错误：没有 HTTP 状态，也没有响应头。分类只靠 event 自己的字段。
            throw DeepSeekTransport.ProviderError(root, status: null, headers: null);
        }

        return root;
    }
}
