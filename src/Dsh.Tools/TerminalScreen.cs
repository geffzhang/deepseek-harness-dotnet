namespace Dsh.Tools;

// 注：上游的 `SubprocessOutcome` 在本仓已有等价记录（`Dsh.Tools.WindowsJobLaunch` 里的同名类型），
// 这里复用、不重复定义。

/// <summary>
/// 一个已分配的终端进程及其自有 OS 会话（上游 <c>SubprocessTerminalHandle</c> 的本仓投影）。
/// </summary>
/// <remarks>
/// <b>⚠️ 这是一个"注入面"，不是实现。</b> 上游把 PTY 分配、前台组检查、会话静止三件事当成一个
/// 深原语，因为它们彼此不可重建。本仓不在这里造真 pty（那是 `subprocess-local` 的事），
/// 只约定 <see cref="BrowserTerminal"/> 需要什么。
/// <para>
/// <b>⚠️ 字节通道的边界：</b> <see cref="Output"/> 是**原始 UTF-8 字节**流（不是已解码的字符串）——
/// 解码必须发生在终端侧，因为要把不完整的多字节序列跨 chunk 拼接（判据里有
/// 「split UTF-8」与「EOF 时冲掉不完整序列」两档）。
/// </para>
/// </remarks>
public interface ISubprocessTerminalHandle
{
    /// <summary>顶层终端进程号。</summary>
    int Pid { get; }

    /// <summary>按投递顺序的 UTF-8 输出字节；进程退出后、排空队列之后结束。</summary>
    IAsyncEnumerable<byte[]> Output { get; }

    /// <summary>顶层进程退出时完成；启动失败、provider 故障或传输中断时失败。</summary>
    Task<SubprocessOutcome> Done { get; }

    /// <summary>把文本写进终端输入（不做隐式换行转换）。</summary>
    /// <param name="data">要投递的文本。</param>
    /// <param name="signal">写入取消。</param>
    Task WriteAsync(string data, CancellationToken signal = default);

    /// <summary>改变终端尺寸并通知前台应用。</summary>
    /// <param name="cols">列数。</param>
    /// <param name="rows">行数。</param>
    /// <param name="signal">取消。</param>
    Task ResizeAsync(int cols, int rows, CancellationToken signal = default);

    /// <summary>观察命令行活动；不解读输出、不把沉默当成完成。</summary>
    /// <returns>一次新鲜观察；不支持或观察不全时报告 unknown。</returns>
    Task<SubprocessTerminalActivity> InspectActivityAsync();

    /// <summary>终止整个 provider 拥有的进程范围。</summary>
    Task TerminateAsync();
}

/// <summary>
/// 一个可分离的终端屏幕（上游用 <c>@xterm/headless</c> + <c>SerializeAddon</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这不是 VT 仿真器，是"够用的最小屏幕"。</b> 上游用真 xterm，能处理光标移动、清屏、
/// SGR 等控制序列；本仓**不引任何第三方 VT 库**（第三方包纪律只有 `ZstdSharp.Port` 等已登记项，
/// 见 `Directory.Packages.props`），这里只做"按行累积 + `\r` 回行首覆盖"。
/// </para>
/// <para>
/// <b>为什么这个近似是可接受的、以及它的边界。</b> 我用上游实跑探针确认过：
/// </para>
/// <list type="bullet">
/// <item><c>[]</c> → <c>""</c>；<c>["last output"]</c> → <c>"last output"</c>；</item>
/// <item><c>["hello\r\n","world"]</c> → <c>"hello\r\nworld"</c>（判据要的 hello/world 都在）；</item>
/// <item><b>但</b> <c>["hello\r\n"]</c> → <c>"hello\u001b[1B\u001b[5D"</c>——真 xterm 会补光标定位序列，
/// 本仓**不复现**。判据没有对"行尾恰好一个换行"的屏幕做逐字节断言，所以这里不红；
/// 但这是一个**已知不等价**，写在这里以免以后被当成实现缺陷。</item>
/// <item><c>["\uFEFF中文"]</c> → <c>"中文"</c>：BOM 在**屏幕**里被剥离，但在 **output 帧**里保留
/// （见 <see cref="TerminalFrame"/>）。两条通道方向相反，别弄混。</item>
/// </list>
/// </remarks>
public interface ITerminalScreen
{
    /// <summary>把已解码的文本写进屏幕。</summary>
    /// <param name="text">文本。</param>
    void Write(string text);

    /// <summary>改变屏幕尺寸。</summary>
    /// <param name="cols">列数。</param>
    /// <param name="rows">行数。</param>
    void Resize(int cols, int rows);

    /// <summary>把当前屏幕序列化成可回放的文本（上游 <c>serialize()</c>）。</summary>
    /// <returns>屏幕文本。</returns>
    string Serialize();
}

/// <summary>
/// 最小屏幕实现：按行累积、`\r` 回行首覆盖、`\n` 换行。
/// </summary>
/// <remarks>
/// <b>⚠️ 只覆盖判据实际用到的两档</b>（纯文本、`\r\n` 分行），不处理 SGR／光标移动／清屏。
/// 边界见 <see cref="ITerminalScreen"/> 的说明。
/// </remarks>
public sealed class TextLineScreen : ITerminalScreen
{
    private readonly List<string> _lines = [""];
    private int _columns;
    private int _rows;
    private int _cursor;

    /// <summary>创建一个屏幕。</summary>
    /// <param name="cols">列数。</param>
    /// <param name="rows">行数。</param>
    /// <param name="scrollback">保留的历史行数上限（本实现不裁剪，参数只为签名对齐）。</param>
    public TextLineScreen(int cols, int rows, int scrollback)
    {
        _columns = cols;
        _rows = rows;
        _ = scrollback;
    }

    /// <inheritdoc />
    public void Write(string text)
    {
        foreach (var character in text)
        {
            switch (character)
            {
                case '\r':
                    _cursor = 0;
                    break;
                case '\n':
                    _lines.Add("");
                    _cursor = 0;
                    break;
                default:
                    Append(character);
                    break;
            }
        }
    }

    private void Append(char character)
    {
        var line = _lines[^1];
        // `\r` 回行首后写的字符要**覆盖**原位置（这是判据「不重复回放」依赖的行为）。
        if (_cursor < line.Length)
        {
            var buffer = line.ToCharArray();
            buffer[_cursor] = character;
            _lines[^1] = new string(buffer);
        }
        else
        {
            _lines[^1] = line + character;
        }

        _cursor += 1;
        _ = _columns;
    }

    /// <inheritdoc />
    public void Resize(int cols, int rows)
    {
        _columns = cols;
        _rows = rows;
    }

    /// <inheritdoc />
    public string Serialize()
    {
        // 末行若为空（行尾有一个 `\n`），序列化时**不补**额外的空行——
        // 上游 `["hello\r\n","world"]` 得到 `"hello\r\nworld"`（中间一个换行，末尾没有）。
        _ = _rows;
        return string.Join("\r\n", _lines);
    }
}
