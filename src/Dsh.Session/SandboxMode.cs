namespace Dsh.Session;

/// <summary>文件效果的沙箱模式（上游 <c>SandboxMode</c> 的三值字符串联合）。</summary>
/// <remarks>
/// <para>
/// <b>这是枚举，不是 C# 15 的 <c>union</c>。</b> 判据是 §190／§194 那条：一个**开关**只能取
/// 三个已知值之一，没有载荷、没有事例类型、没有 `switch` 之外的分派——`union` 是用来表达
/// "一个值属于封闭的一组**各有内容**的事例"的，用在这里只会把三个字符串常量包成三个空 record。
/// 同族的先例是 <c>programFormat</c>（`C279`）。
/// </para>
/// <para>
/// <b>落盘的拼法是契约</b>（<c>read-only</c> / <c>workspace-write</c> /
/// <c>danger-full-access</c>），所以拼写只在这里写一遍：写一侧取
/// <see cref="SandboxModes.ToWire"/>，读一侧取 <see cref="SandboxModes.TryParse"/>。
/// 两处各写一遍的症状是"写出去的日志自己读不回来"，而它只在**跨版本重放**时才显形。
/// </para>
/// <para>
/// <b>为什么住在 L4 而不是上游的 <c>packages/sandbox</c>。</b> 上游把这个类型放在沙箱供应商包里，
/// 因为那个包是"谁来执行"的家。本仓还没有供应商（B6+），而**先有消费者**：`sandbox/mode` 事件
/// 的载荷、以及 <c>PtcCalls</c> 拿来比"这一调用是不是换了策略"。事件在 <c>Dsh.Session</c>，
/// 载荷类型跟着事件走；等到真的有了执行侧，它再作为"消费者看得懂的那份词表"被引用，
/// 而不是反过来让 L4 引一个 L5 的供应商包。
/// </para>
/// </remarks>
public enum SandboxMode
{
    /// <summary>只读：任何被文件沙箱约束的操作都不能改文件。</summary>
    ReadOnly,

    /// <summary>工作区可写：会话工作区之内可改。</summary>
    WorkspaceWrite,

    /// <summary>完全放开：文件沙箱不限制修改。</summary>
    DangerFullAccess,
}

/// <summary>执行侧对自己那份文件约束的**完整度**自报（上游 <c>SandboxEnforcement</c> 的两值联合）。</summary>
/// <remarks>
/// <para>
/// <b>这是自报，不是证明。</b> 上游把它定义成 <c>'full' | 'partial'</c>，并在文档里把界限写死了：
/// 它是"所选后端自报的完整度"，**不是**"策略被执行的证据"；<see langword="null"/>（缺省）表示
/// 完全放开——那时没有任何东西被限制，也就无所谓完整不完整。
/// </para>
/// <para>
/// <b>为什么它与 <see cref="SandboxMode"/> 一起住在 L4。</b> 上游这两个类型都在
/// <c>packages/sandbox</c>，因为那个包是"谁来执行"的家；本仓还没有执行侧（B6+），而这两个词
/// **今天就有消费者**：PTC 的运行结果要用它们回答"这次执行受什么约束、后端自报做到了多少"
/// （<c>dsh-ptc-runtime</c> 的 <c>PtcRunSandbox</c>）。词表跟着消费者走，而不是跟着还没落地的
/// 执行包走——这也是 <see cref="SandboxMode"/> 住在这里的同一个理由。
/// </para>
/// </remarks>
public enum SandboxEnforcement
{
    /// <summary>后端自报完整执行了所选模式。</summary>
    Full,

    /// <summary>后端自报只能部分执行（它自己知道缺口在哪）。</summary>
    Partial,
}

/// <summary><see cref="SandboxMode"/> 的落盘拼法与解析（上游 <c>SANDBOX_MODES</c> 那一格的等价物）。</summary>
/// <remarks>
/// <b>解析是严格的。</b> 认不出的拼法**抛**而不是落回默认值：落回默认值等于把"日志里有第四种模式"
/// 这件事故静默改写成"它是只读"，而重放出来的会话看起来完全正常。
/// </remarks>
public static class SandboxModes
{
    /// <summary>落盘拼法，顺序与上游 <c>SANDBOX_MODES</c> 一致（选项公告用它）。</summary>
    public static readonly IReadOnlyList<SandboxMode> All =
    [
        SandboxMode.ReadOnly,
        SandboxMode.WorkspaceWrite,
        SandboxMode.DangerFullAccess,
    ];

    /// <summary><c>sandbox/mode</c> 的 <c>source</c> 唯一合法值（上游 <c>source?: 'delegation'</c>）。</summary>
    public const string DelegationSource = "delegation";

    /// <summary>取一个模式的落盘拼法。</summary>
    /// <param name="mode">模式。</param>
    /// <returns><c>read-only</c> / <c>workspace-write</c> / <c>danger-full-access</c>。</returns>
    /// <exception cref="ArgumentOutOfRangeException">模式不在 <see cref="All"/> 里。</exception>
    public static string ToWire(SandboxMode mode) => mode switch
    {
        SandboxMode.ReadOnly => "read-only",
        SandboxMode.WorkspaceWrite => "workspace-write",
        SandboxMode.DangerFullAccess => "danger-full-access",
        _ => throw new ArgumentOutOfRangeException(
            nameof(mode),
            mode,
            "not a sandbox mode: the wire spelling would be invented"),
    };

    /// <summary>把一个落盘拼法解析成模式。</summary>
    /// <param name="wire">落盘拼法。</param>
    /// <param name="mode">解析结果。</param>
    /// <returns>认得则真。</returns>
    public static bool TryParse(string? wire, out SandboxMode mode)
    {
        switch (wire)
        {
            case "read-only":
                mode = SandboxMode.ReadOnly;
                return true;

            case "workspace-write":
                mode = SandboxMode.WorkspaceWrite;
                return true;

            case "danger-full-access":
                mode = SandboxMode.DangerFullAccess;
                return true;

            default:
                mode = default;
                return false;
        }
    }
}
