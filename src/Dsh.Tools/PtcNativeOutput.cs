namespace Dsh.Tools;

using System.Text;

/// <summary>宿主侧原生 stdout/stderr 解码与输出流错误收敛的配置（上游 <c>index.ts</c> 的 <c>stdoutDecoder</c>／<c>stderrDecoder</c> 闭包）。</summary>
/// <param name="MaxStderrChars">stderr 尾窗保留的字符数（上游 <c>stderr = (stderr + text).slice(-maxOutputBytes)</c>）。</param>
/// <param name="Admit">把解码后的文本纳入外层输出账本（与 <c>log</c> 控制帧共用）。</param>
/// <param name="OnError">原始输出流报错时的收敛回调（上游 <c>finish({kind:'worker-exit', message})</c>）。</param>
/// <param name="AdmitStderr">stderr 解码文本的独立接纳回调；缺省与 <paramref name="Admit"/> 相同（持久内核据此让 stderr 同时更新尾窗）。</param>
public sealed record PtcNativeOutputOptions(
    int MaxStderrChars,
    Action<string> Admit,
    Action<Exception> OnError,
    Action<string>? AdmitStderr = null);

/// <summary>
/// 宿主侧两条原生输出流的增量 UTF-8 解码、<c>end</c> flush 与错误收敛（上游
/// <c>ptc-runtime-node/src/index.ts</c> 的 <c>TextDecoder('utf-8', {ignoreBOM:true})</c> 与
/// <c>stdout</c>／<c>stderr</c> 的 <c>data</c>／<c>end</c>／<c>error</c> 监听）。
/// </summary>
/// <remarks>
/// <para>
/// <b>流式解码、不剥 BOM。</b> <c>ignoreBOM: true</c> 意味着 <c>EF BB BF</c> 保留为可见的
/// <c>U+FEFF</c>；跨分片的多字节序列由 <see cref="Decoder"/> 状态承接，绝不按分片各自解码。
/// </para>
/// <para>
/// <b><c>end</c> 必须 flush。</b> 上游在流结束后调用无参 <c>decode()</c>，把结尾残缺的 UTF-8
/// 字节替换成 <c>U+FFFD</c> 而不是静默丢弃；本类在 <see cref="IManagedRawOutputStream.End"/>
/// 上做同一件事，且 flush 后的文本同样进入外层输出账本。
/// </para>
/// <para>
/// <b>stderr 只留尾窗，但全文都进账本。</b> 进程退出诊断只带末尾一段 stderr，
/// 而解码出的每一段文本仍按上游顺序走 <see cref="PtcNativeOutputOptions.Admit"/>，
/// 由外层账本裁定输出上限与保留前缀。
/// </para>
/// <para>
/// <b>形状差：不持有 Node <c>Readable</c>。</b> 数据块经 <see cref="IPtcHostProcess"/> 的
/// <c>StdoutData</c>／<c>StderrData</c> 事件到达，结束与错误经继承的
/// <see cref="IManagedRawOutputStream.End"/>／<see cref="IManagedRawOutputStream.Error"/> 到达；
/// <see cref="Dispose"/> 一次性摘除全部监听，避免结算后仍有回调引用本次运行。
/// </para>
/// </remarks>
public sealed class PtcNativeOutput : IDisposable
{
    private static readonly Encoding StreamingUtf8 = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: false);

    private readonly IPtcHostProcess _process;
    private readonly PtcNativeOutputOptions _options;
    private readonly Decoder _stdoutDecoder = StreamingUtf8.GetDecoder();
    private readonly Decoder _stderrDecoder = StreamingUtf8.GetDecoder();
    private readonly Action<byte[]> _onStdoutData;
    private readonly Action<byte[]> _onStderrData;
    private readonly Action _onStdoutEnd;
    private readonly Action _onStderrEnd;
    private readonly Action<Exception> _onStdoutError;
    private readonly Action<Exception> _onStderrError;
    private string _stderr = string.Empty;
    private bool _disposed;

    public PtcNativeOutput(IPtcHostProcess process, PtcNativeOutputOptions options)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Admit);
        ArgumentNullException.ThrowIfNull(options.OnError);
        _process = process;
        _options = options;

        _onStdoutData = chunk => AdmitDecoded(_stdoutDecoder, chunk, flush: false, trackStderr: false);
        _onStderrData = chunk => AdmitDecoded(_stderrDecoder, chunk, flush: false, trackStderr: true);
        _onStdoutEnd = () => AdmitDecoded(_stdoutDecoder, [], flush: true, trackStderr: false);
        _onStderrEnd = () => AdmitDecoded(_stderrDecoder, [], flush: true, trackStderr: true);
        _onStdoutError = error => _options.OnError(error);
        _onStderrError = error => _options.OnError(error);

        _process.StdoutData += _onStdoutData;
        _process.StderrData += _onStderrData;
        if (_process.Stdout is { } stdout)
        {
            stdout.End += _onStdoutEnd;
            stdout.Error += _onStdoutError;
        }
        if (_process.Stderr is { } stderr)
        {
            stderr.End += _onStderrEnd;
            stderr.Error += _onStderrError;
        }
    }

    /// <summary>最近一次 stderr 尾窗（上游 <c>stderr</c> 闭包变量）。</summary>
    public string Stderr => _stderr;

    /// <summary>摘除全部输出流监听；可重复调用。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _process.StdoutData -= _onStdoutData;
        _process.StderrData -= _onStderrData;
        if (_process.Stdout is { } stdout)
        {
            stdout.End -= _onStdoutEnd;
            stdout.Error -= _onStdoutError;
        }
        if (_process.Stderr is { } stderr)
        {
            stderr.End -= _onStderrEnd;
            stderr.Error -= _onStderrError;
        }
    }

    private void AdmitDecoded(Decoder decoder, byte[] chunk, bool flush, bool trackStderr)
    {
        // UTF-8 每字节最多产出一个 UTF-16 代码单元，flush 残缺尾字节最多再补一个 U+FFFD；
        // 单次 GetChars 即可，先调 GetCharCount 会推进 Decoder 状态并吞掉跨分片序列。
        var chars = new char[chunk.Length + 1];
        var written = decoder.GetChars(chunk, 0, chunk.Length, chars, 0, flush);
        if (written == 0) return;
        var text = new string(chars, 0, written);
        if (trackStderr)
        {
            var combined = _stderr + text;
            _stderr = combined.Length > _options.MaxStderrChars
                ? combined[^_options.MaxStderrChars..]
                : combined;
            (_options.AdmitStderr ?? _options.Admit)(text);
            return;
        }
        _options.Admit(text);
    }
}
