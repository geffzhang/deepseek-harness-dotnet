namespace Dsh.Tools;

using Dsh.Ptc.Runtime;

/// <summary>
/// 子进程侧流式输出缓冲（上游 <c>ptc-runtime-node/src/bootstrap.ts</c> 的 <c>LogBuffer</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>与宿主 <see cref="OutputLedger"/> 同一套字节口径，但按条即时流式投递。</b>
/// 起点是 2（<c>[]</c>），每条先补分隔逗号再算 JSON 字符串序列化字节；超限时只发一次
/// 能装下的码点对齐前缀、置 <see cref="LimitReached"/> 并回调 <c>onLimit</c> 一次，
/// 之后所有写入直接丢弃。子进程需要边跑边把日志送过控制通道，以便中途被终止时输出不丢。
/// </para>
/// <para>
/// <b>形状差：不捕获 JS intrinsics。</b> 上游用模块捕获的 <c>Reflect.apply</c>／
/// <c>Buffer.byteLength</c>／<c>String.prototype.codePointAt</c> 防御程序篡改全局；
/// 本仓 <see cref="JsonByteMeter"/> 的计量器是 CLR 静态代码，不可被程序替换。
/// </para>
/// </remarks>
public sealed class PtcLogBuffer
{
    private readonly int _maxBytes;
    private readonly Action<string> _sink;
    private readonly Action? _onLimit;
    private int _bytes = 2;
    private int _entries;

    public PtcLogBuffer(int maxBytes, Action<string> sink, Action? onLimit = null)
    {
        ArgumentNullException.ThrowIfNull(sink);
        _maxBytes = maxBytes;
        _sink = sink;
        _onLimit = onLimit;
    }

    public bool LimitReached { get; private set; }

    /// <summary>接纳一条文本；超限后发一次可容纳前缀并报一次 limit，后续丢弃。</summary>
    public void Push(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (LimitReached) return;

        var separatorBytes = _entries > 0 ? 1 : 0;
        var availableBytes = _maxBytes - _bytes - separatorBytes;
        var stringBytes = JsonByteMeter.StringBytesUpTo(text, availableBytes);
        if (stringBytes is null)
        {
            LimitReached = true;
            var prefix = JsonByteMeter.TruncateStringBytes(text, availableBytes);
            if (prefix.Length > 0)
            {
                var prefixBytes = JsonByteMeter.StringBytesUpTo(prefix, availableBytes);
                if (prefixBytes is null)
                {
                    throw new InvalidOperationException("program output ledger produced an oversized log prefix");
                }

                _bytes += prefixBytes.Value + separatorBytes;
                _entries += 1;
                _sink(prefix);
            }

            _onLimit?.Invoke();
            return;
        }

        _bytes += stringBytes.Value + separatorBytes;
        _entries += 1;
        _sink(text);
    }

    /// <summary>完成值与失败诊断还能用的精确 JSON 字节预算。</summary>
    public int RemainingOutputBytes() => _maxBytes - _bytes;
}

/// <summary>子进程 <c>done</c> 报文的片段：要么带扁平前序 wire 完成值，要么带失败诊断。</summary>
/// <param name="Value">已完成值的扁平前序 token 列表；缺席表示程序没有返回值。</param>
/// <param name="Error">失败诊断；缺席表示成功。</param>
public sealed record PtcProgramDone(
    IReadOnlyList<PtcJsonValue>? Value = null,
    PtcRunFailure? Error = null);

/// <summary>
/// 子进程侧完成值与异常诊断的报文准备（上游 <c>bootstrap.ts</c> 的
/// <c>prepareCompletion</c>／<c>prepareException</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>三道裁定：</b> 缺席（C# <see langword="null"/> 对应 JS <c>undefined</c>）不写 value；
/// 有损值落 <c>invalid-output</c> 而不替换成渲染文本；装不进剩余预算落 <c>output-limit</c>；
/// 诊断文本本身装不下时同样降级成固定 <c>output-limit</c> 文案，不携带变量字节。
/// </para>
/// <para>
/// <b>形状差：</b> C# 侧输入已经是 <see cref="PtcJsonValue"/>，没有 JS 函数／环／稀疏数组／
/// getter 抛错／<c>toString</c> 失败这些宿主对象形态；非无损输入由 <see cref="PtcJsonUndefined"/>
/// 与非有限数（含 <c>-0</c>）表达，由 <see cref="PtcJsonWireCodec.Encode"/> 拒绝。
/// </para>
/// </remarks>
public static class PtcProgramOutput
{
    /// <summary>把程序完成值编成 <c>done</c> 片段；<paramref name="value"/> 为空表示没有返回值。</summary>
    public static PtcProgramDone PrepareCompletion(
        PtcJsonValue? value,
        int remainingOutputBytes,
        int? maxOutputBytes = null)
    {
        var cap = maxOutputBytes ?? remainingOutputBytes;
        if (value is null) return new PtcProgramDone();
        if (!IsLosslessOutput(value))
        {
            return PrepareFailure(PtcFailureKind.InvalidOutput,
                "program completion must be lossless JSON", remainingOutputBytes, cap);
        }

        IReadOnlyList<PtcJsonValue> wire;
        try
        {
            wire = PtcJsonWireCodec.Encode(value).ToArray();
        }
        catch (ArgumentException)
        {
            return PrepareFailure(PtcFailureKind.InvalidOutput,
                "program completion must be lossless JSON", remainingOutputBytes, cap);
        }

        if (JsonByteMeter.ValueBytesUpTo(value, remainingOutputBytes) is null)
        {
            return OutputLimit(cap);
        }

        return new PtcProgramDone(Value: wire);
    }

    /// <summary>把程序异常消息装进剩余预算；装不下时只报固定溢出诊断。</summary>
    public static PtcProgramDone PrepareException(string message, int remainingOutputBytes, int maxOutputBytes) =>
        PrepareFailure(PtcFailureKind.Exception, message, remainingOutputBytes, maxOutputBytes);

    /// <summary>无损输出形态：与线格式解码器一致，拒绝 <c>undefined</c>、非有限数与 <c>-0</c>。</summary>
    private static bool IsLosslessOutput(PtcJsonValue value) => value switch
    {
        PtcJsonNumber number => double.IsFinite(number.Value)
            && !(number.Value == 0d && double.IsNegative(number.Value)),
        PtcJsonArray array => array.Items.All(IsLosslessOutput),
        PtcJsonObject obj => obj.Entries.Values.All(IsLosslessOutput),
        PtcJsonUndefined => false,
        PtcJsonNull or PtcJsonBool or PtcJsonString => true,
        _ => false,
    };

    private static PtcProgramDone PrepareFailure(
        PtcFailureKind kind,
        string message,
        int remainingOutputBytes,
        int maxOutputBytes) =>
        JsonByteMeter.StringBytesUpTo(message, remainingOutputBytes) is null
            ? OutputLimit(maxOutputBytes)
            : new PtcProgramDone(Error: new PtcRunFailure(kind, message));

    private static PtcProgramDone OutputLimit(int maxOutputBytes) =>
        new(Error: new PtcRunFailure(PtcFailureKind.OutputLimit,
            $"outer output exceeded {maxOutputBytes} bytes"));
}
