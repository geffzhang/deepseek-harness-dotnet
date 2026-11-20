using System.Text;

namespace Dsh.Tools;

/// <summary>
/// 一段洗净的终端输出：<see cref="Text"/> 是可渲染文本，<see cref="Prompt"/> 表示这一块里
/// 出现了本仓私有的 prompt 标记，<see cref="PromptTail"/> 是该标记之后的可打印尾巴。
/// </summary>
/// <remarks>
/// <b>⚠️ <see cref="PromptTail"/> 的 null / 空串是两件事。</b> 上游返回的是
/// <c>{ text, prompt, ...includePromptTail ? { promptTail } : {} }</c> —— <c>promptTail</c>
/// 这个键有时在、有时不在，而在时又可以是空串。本仓用 <see langword="null"/> 表示「键不在」，
/// 空串表示「键在、尾巴还没来」。合成一个 <c>string</c>（缺省当空串）会把
/// 「标记刚到、尾巴在下一块」与「从未见标记」判成同一件事，而那正是 prompt 判定的分界。
/// </remarks>
public sealed record SanitizedChunk
{
    /// <summary>可渲染文本（已做 CRLF/独立 CR/BEL 归一）。</summary>
    public required string Text { get; init; }

    /// <summary>这一块里是否出现了 <c>133;D;</c> 私有 prompt 标记。</summary>
    public required bool Prompt { get; init; }

    /// <summary>标记之后的可打印尾巴；<see langword="null"/> 表示本块不带这个键。</summary>
    public string? PromptTail { get; init; }

    /// <summary><c>promptTail</c> 这个键是否在本块出现。</summary>
    public bool HasPromptTail => PromptTail is not null;
}

/// <summary>
/// 流式终端控制序列清洗器（上游 <c>terminal-bash/src/sanitize.ts</c>）。消费 pty 吐出的
/// 已解码字符串分块，剥掉 CSI / OSC / 两字节转义，只保留普通行输出与本仓私有的 prompt 标记。
/// </summary>
/// <remarks>
/// <b>为什么这不是 TUI 装饰库（路线图 §53 的 <c>T004</c>）。</b> 这里做的是<bold>减</bold>：
/// 把 pty 输出里的控制序列拿掉，让 headless 的纯文本输出不被 ANSI 污染；不产生任何
/// 光标移动、颜色、框线。它是 §508/§507 已落的 <c>subprocess-local</c> 那一族的终端缺口，
/// 不是引入控制台装饰。
/// <para>
/// <b>为什么必须是状态机而不是逐块正则。</b> pty 的 <c>data</c> 事件按内核读到多少就切多少，
/// 一个 <c>\x1b[31m</c> 会跨两块到达；按块正则会把它当垃圾放出去（或把后半当正文）。
/// 所以未完成的转义必须留在 <c>_pending</c> 里等下一块。这是本类型存在的唯一理由。
/// </para>
/// <para>
/// <b>上界与「丢到终止符」。</b> 没有终止符的逃逸序列会无限累积 <c>_pending</c>。
/// 超过 <c>maxPendingBytes</c> 时不是简单清空 —— 那会让终止符之后的正文被误当控制序列吃掉；
/// 而是记住 <c>_discardMode</c>，把后续块一路丢到该序列的终止符（OSC 的 BEL/ST，CSI 的
/// 0x40–0x7e 终字节）为止。
/// </para>
/// </remarks>
public sealed class TerminalSanitizer
{
    /// <summary>shell prompt 函数在每次提示符前写出的私有 OSC 标记前缀。</summary>
    public const string PromptMarkerPrefix = "133;D;";

    /// <summary>受控 shell 打出的精确可打印提示符。</summary>
    public const string ControlledPrompt = "dsh> ";

    private enum DiscardMode { Osc, Csi }

    private readonly int _maxPendingBytes;
    private string _pending = string.Empty;
    private DiscardMode? _discardMode;
    private bool _discardOscEscape;
    private bool _trailingCarriageReturn;
    private bool _trackingPromptTail;

    /// <summary>按上游字节上界构造清洗器。</summary>
    /// <param name="maxPendingBytes">
    /// <c>_pending</c> 允许的最大 **UTF-8 字节数**（上游 <c>Buffer.byteLength</c>），不是 C# 的 
    /// <see cref="string.Length"/>。一个多字节字符在 JS 里占多个字节，按 UTF-16 计会放宽上界，
    /// 于是「超长未终止序列」那条判据在中文输入下会假绿。
    /// </param>
    public TerminalSanitizer(int maxPendingBytes) => _maxPendingBytes = maxPendingBytes;

    /// <summary>消费一个已解码的 pty 数据块。</summary>
    /// <param name="chunk">终端数据。</param>
    /// <returns>洗净的一块，以及本块是否完成了私有 prompt 标记。</returns>
    public SanitizedChunk Push(string chunk)
    {
        _pending += DiscardPrefix(chunk);
        var text = new StringBuilder();
        var prompt = false;
        var includePromptTail = _trackingPromptTail;
        var promptTail = new StringBuilder();
        var index = 0;

        void AppendText(string value)
        {
            _ = text.Append(value);
            if (_trackingPromptTail)
            {
                _ = promptTail.Append(value);
            }
        }

        while (index < _pending.Length)
        {
            var escape = _pending.IndexOf('\x1b', index);
            if (escape < 0)
            {
                AppendText(_pending[index..]);
                index = _pending.Length;
                break;
            }

            AppendText(_pending[index..escape]);
            if (escape + 1 >= _pending.Length)
            {
                // ESC 是最后一个字符：可能是两字节转义的开头，留到下一块再判。
                index = escape;
                break;
            }

            var kind = _pending[escape + 1];
            if (kind == ']')
            {
                // OSC：BEL 与 ST 都可能终止，取先到的那个。两者都在时取更靠前的*结束位置*。
                var bel = _pending.IndexOf('\x07', escape + 2);
                var st = _pending.IndexOf("\x1b\\", escape + 2, StringComparison.Ordinal);
                int end;
                if (bel >= 0 && st >= 0)
                {
                    end = Math.Min(bel + 1, st + 2);
                }
                else if (bel >= 0)
                {
                    end = bel + 1;
                }
                else if (st >= 0)
                {
                    end = st + 2;
                }
                else
                {
                    // 没有终止符：整段留着，等下一块（或等上界触发丢弃）。
                    index = escape;
                    break;
                }

                var terminatorLength = _pending[end - 1] == '\x07' ? 1 : 2;
                var content = _pending.Substring(escape + 2, end - terminatorLength - escape - 2);
                if (content.StartsWith(PromptMarkerPrefix, StringComparison.Ordinal))
                {
                    prompt = true;
                    _trackingPromptTail = true;
                    includePromptTail = true;
                    promptTail.Clear();
                }

                index = end;
                continue;
            }

            if (kind == '[')
            {
                // CSI：参数字节在 0x30–0x3f，终字节在 0x40–0x7e；只找终字节。
                var end = escape + 2;
                while (end < _pending.Length)
                {
                    var code = _pending[end];
                    if (code is >= (char)0x40 and <= (char)0x7e)
                    {
                        break;
                    }

                    end += 1;
                }

                if (end >= _pending.Length)
                {
                    index = escape;
                    break;
                }

                index = end + 1;
                continue;
            }

            // 两字节转义族（保存/恢复光标等）：整对吃掉，不输出。
            index = escape + 2;
        }

        _pending = _pending[index..];
        EnforcePendingBound();
        return new SanitizedChunk
        {
            Text = NormalizeText(text.ToString()),
            Prompt = prompt,
            PromptTail = includePromptTail ? promptTail.ToString() : null,
        };
    }

    /// <summary>pty 退出时冲掉尾部可打印片段；未完成的转义一律丢弃。</summary>
    /// <returns>剩下的文本；若最后是一个独立 CR，补一个 LF 收口。</returns>
    public string Flush()
    {
        var text = _pending.StartsWith('\x1b', StringComparison.Ordinal) ? string.Empty : _pending;
        _pending = string.Empty;
        _discardMode = null;
        _discardOscEscape = false;
        _trackingPromptTail = false;

        var normalized = NormalizeText(text);
        if (!_trailingCarriageReturn)
        {
            return normalized;
        }

        _trailingCarriageReturn = false;
        return $"{normalized}\n";
    }

    /// <summary>把 CRLF/独立 CR 归一成 LF，并剥掉 BEL。</summary>
    /// <param name="text">已洗净的文本。</param>
    /// <returns>按行渲染可直接用的文本。</returns>
    public static string NormalizeTerminalText(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\x07", string.Empty, StringComparison.Ordinal);

    private string NormalizeText(string text)
    {
        var complete = _trailingCarriageReturn ? $"\r{text}" : text;
        _trailingCarriageReturn = false;
        if (complete.EndsWith('\r', StringComparison.Ordinal))
        {
            complete = complete[..^1];
            _trailingCarriageReturn = true;
        }

        return NormalizeTerminalText(complete);
    }

    private void EnforcePendingBound()
    {
        if (Encoding.UTF8.GetByteCount(_pending) <= _maxPendingBytes)
        {
            return;
        }

        // pending[0] 一定是 ESC；pending[1] 决定它是 OSC 还是别的（含 CSI）。
        _discardMode = _pending.Length > 1 && _pending[1] == ']' ? DiscardMode.Osc : DiscardMode.Csi;
        _pending = string.Empty;
    }

    private string DiscardPrefix(string chunk)
    {
        if (_discardMode is null)
        {
            return chunk;
        }

        if (_discardMode == DiscardMode.Csi)
        {
            for (var index = 0; index < chunk.Length; index += 1)
            {
                var code = chunk[index];
                if (code is >= (char)0x40 and <= (char)0x7e)
                {
                    _discardMode = null;
                    return chunk[(index + 1)..];
                }
            }

            return string.Empty;
        }

        var cursor = 0;
        if (_discardOscEscape)
        {
            _discardOscEscape = false;
            if (chunk.StartsWith('\\'))
            {
                _discardMode = null;
                return chunk[1..];
            }
        }

        while (cursor < chunk.Length)
        {
            if (chunk[cursor] == '\x07')
            {
                _discardMode = null;
                return chunk[(cursor + 1)..];
            }

            if (chunk[cursor] == '\x1b')
            {
                if (cursor + 1 < chunk.Length && chunk[cursor + 1] == '\\')
                {
                    _discardMode = null;
                    return chunk[(cursor + 2)..];
                }

                if (cursor + 1 == chunk.Length)
                {
                    _discardOscEscape = true;
                }
            }

            cursor += 1;
        }

        return string.Empty;
    }
}
