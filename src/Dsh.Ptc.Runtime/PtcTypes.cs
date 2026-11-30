namespace Dsh.Ptc.Runtime;

using System.Text.Json.Nodes;

using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 一次 PTC 运行失败的分类（上游 <c>PtcRunFailure.kind</c> 的八个值）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是枚举而不是 C# 15 的 <c>union</c>。</b> 八个事例**都没有自己的载荷**——变体之间
/// 唯一的区别就是"哪一类"，文字说明统一在 <see cref="PtcRunFailure.Message"/> 一格上。联合是
/// 用来表达"一个值属于封闭的一组**各有内容**的事例"的；把八个空事例包成八个空 record 只会多出
/// 八次装箱与一次入参判定。同族的先例是 <see cref="SandboxMode"/> 与 `programFormat`（`C279`）。
/// </para>
/// <para>
/// <b>分类之间是正交的，不是一条链。</b> 上游注释把这句写得很硬："a budget expiry is not an
/// exception, an abort is not a timeout, and a substrate death is neither." 于是这八格
/// **不能**被折叠成"成功/失败"两态再补一个原因——超时、取消、子进程死掉三者互不包含，
/// 每一格都要求调用方给出不同的下一步（加预算 / 什么都不做 / 换执行底座）。
/// </para>
/// </remarks>
public enum PtcFailureKind
{
    /// <summary>程序抛错，或解析/转译失败。</summary>
    Exception,

    /// <summary>实现方自己的预算到期（消息里说要指明是哪一段）。</summary>
    Timeout,

    /// <summary>请求上的信号响了（上游 <c>PtcRunRequest.signal</c>）。</summary>
    Abort,

    /// <summary>执行底座没结算就死了（例如 OOM）。</summary>
    WorkerExit,

    /// <summary>程序的完成值不是无损 JSON。</summary>
    InvalidOutput,

    /// <summary>外层 logs / value / diagnostics 序列化之后超过配置上限。</summary>
    OutputLimit,

    /// <summary>程序发出了非法或超预算的控制流量。</summary>
    Protocol,

    /// <summary>要求的文件约束建立不起来。</summary>
    SandboxUnavailable,
}

/// <summary><see cref="PtcFailureKind"/> 的输出拼法与解析（上游那八个字符串字面量）。</summary>
/// <remarks>
/// <para>
/// <b>拼法是契约，且它真的会被读。</b> 上游的 <c>ptc.ts</c> 把 <c>kind</c> 渲染进
/// "程序失败"的那条结论里（判据 <c>converts a failed run into a structured isError result
/// carrying kind, message, and captured output</c>），所以模型看到的是这些**小写连字符**拼法，
/// 不是枚举名。拼写只在这里写一遍：写一侧取 <see cref="ToWire"/>，读一侧取
/// <see cref="TryParse"/>。
/// </para>
/// <para>
/// <b>解析是严格的。</b> 认不出的拼法**抛**而不是落回 <see cref="PtcFailureKind.Exception"/>：
/// 落回去等于把"某个 provider 报了一个我们不认识的失败类别"静默改写成"程序抛错了"，
/// 而这两种结论对模型意味着完全不同的下一步。
/// </para>
/// </remarks>
public static class PtcFailureKinds
{
    /// <summary>八个分类，顺序与上游接口的书写顺序一致。</summary>
    public static readonly IReadOnlyList<PtcFailureKind> All =
    [
        PtcFailureKind.Exception,
        PtcFailureKind.Timeout,
        PtcFailureKind.Abort,
        PtcFailureKind.WorkerExit,
        PtcFailureKind.InvalidOutput,
        PtcFailureKind.OutputLimit,
        PtcFailureKind.Protocol,
        PtcFailureKind.SandboxUnavailable,
    ];

    /// <summary>取一个分类的输出拼法。</summary>
    /// <param name="kind">分类。</param>
    /// <returns>上游那八个字面量之一。</returns>
    /// <exception cref="ArgumentOutOfRangeException">分类不在 <see cref="All"/> 里。</exception>
    public static string ToWire(PtcFailureKind kind) => kind switch
    {
        PtcFailureKind.Exception => "exception",
        PtcFailureKind.Timeout => "timeout",
        PtcFailureKind.Abort => "abort",
        PtcFailureKind.WorkerExit => "worker-exit",
        PtcFailureKind.InvalidOutput => "invalid-output",
        PtcFailureKind.OutputLimit => "output-limit",
        PtcFailureKind.Protocol => "protocol",
        PtcFailureKind.SandboxUnavailable => "sandbox-unavailable",
        _ => throw new ArgumentOutOfRangeException(
            nameof(kind),
            kind,
            "not a PTC failure kind: the wire spelling would be invented"),
    };

    /// <summary>把一个输出拼法解析成分类。</summary>
    /// <param name="wire">输出拼法。</param>
    /// <param name="kind">解析结果。</param>
    /// <returns>认得则真。</returns>
    public static bool TryParse(string? wire, out PtcFailureKind kind)
    {
        switch (wire)
        {
            case "exception":
                kind = PtcFailureKind.Exception;
                return true;

            case "timeout":
                kind = PtcFailureKind.Timeout;
                return true;

            case "abort":
                kind = PtcFailureKind.Abort;
                return true;

            case "worker-exit":
                kind = PtcFailureKind.WorkerExit;
                return true;

            case "invalid-output":
                kind = PtcFailureKind.InvalidOutput;
                return true;

            case "output-limit":
                kind = PtcFailureKind.OutputLimit;
                return true;

            case "protocol":
                kind = PtcFailureKind.Protocol;
                return true;

            case "sandbox-unavailable":
                kind = PtcFailureKind.SandboxUnavailable;
                return true;

            default:
                kind = default;
                return false;
        }
    }
}

/// <summary>
/// 暴露给程序的一个宿主函数（上游 <c>PtcBindingFunction</c>）。
/// </summary>
/// <param name="args">参数表。</param>
/// <returns>解析值。</returns>
/// <remarks>
/// <para>
/// <b>两侧都必须是无损 JSON。</b> 上游原话："<c>args</c> and the resolution value MUST be
/// lossless JSON." 运行时可能跨一条序列化边界桥接这次调用，所以函数/日期/循环引用这类值不是
/// "能凑合过去"，而是<b>由运行时拒掉并给出可读的错</b>——拒掉一次比把程序的状态悄悄改坏便宜。
/// </para>
/// <para>
/// <b>载体是 <see cref="JsonNode"/> 而不是 <see cref="object"/>。</b> 上游的
/// <c>PtcJsonValue</c> 是一棵"只有六种节点"的递归联合；本仓能表达同一件事的既有类型就是
/// <c>JsonNode</c>（`C233` 已把投影状态收窄到它）。写成 <see cref="object"/> 的话每个 provider
/// 都要自己判"这棵树里有没有 <see cref="DateTime"/>、函数、环"，而那是同一个判断的第 N 份。
/// </para>
/// <para>
/// <b>这次调用被拒绝，表现为程序里那次调用被拒绝。</b> 不是把整个 run 判死——程序可以
/// <c>try</c> 住一次工具失败继续干别的，那是 PTC 相对多轮工具调用最值钱的地方。
/// </para>
/// </remarks>
public delegate Task<JsonNode?> PtcBindingFunction(JsonNode? args);

/// <summary>一个命名空间下程序可见的类型化拒绝契约（上游 <c>PtcBindingErrorClass</c>）。</summary>
/// <param name="Name">构造器全局名，也是 <c>Error.name</c>；与命名空间名同一条可移植标识符规则。</param>
/// <param name="MemberNameProperty">承载成员名的自有属性名；排除集见 <see cref="PortableIdentifiers"/>。</param>
/// <remarks>
/// <b>两个名字都是运行期数据，不是"某个消费者"的知识。</b> 上游把这句写进注释，是为了挡住
/// "把 PTC 模式的名字硬编码进运行时"这种反向依赖：运行时只知道"要造一个可被拒绝时带成员名的
/// 错误类"，它不需要知道那个类叫什么。
/// </remarks>
public sealed record PtcBindingErrorClass(string Name, string MemberNameProperty);

/// <summary>程序看得见的一个全局对象（上游 <c>PtcBindingNamespace</c>）。</summary>
/// <param name="Global">程序里那个全局标识符。</param>
/// <param name="Functions">按程序调用的名字索引的可调用成员。</param>
/// <param name="ErrorClass">可选的类型化拒绝契约。</param>
/// <remarks>
/// <para>
/// <b><see cref="Global"/> 必须落在"语言可移植的标识符子集"里</b>：形如
/// <c>[A-Za-z_][A-Za-z0-9_]*</c>、且不是任何一个目标语言的保留字、也不是任何后端自用的槽位
/// （<see cref="PortableIdentifiers.ReservedBindingGlobals"/>）。规则写在这里、集合在那边：
/// 一份能在一个后端上通过的名字表，必须在每个后端上都通过，否则"换个运行时跑同一段程序"
/// 就从"同样的程序"变成"另一段程序"。
/// </para>
/// <para>
/// <b>成员名是任意字符串。</b> <c>__proto__</c>、<c>constructor</c> 这种名字必须是**普通的自有
/// 属性**——CLR 没有原型链，这一点天然成立；但要留判据钉住它，因为"照抄 JS 的写法"很容易
/// 在别处重新引入一张继承来的表。
/// </para>
/// </remarks>
public sealed record PtcBindingNamespace(
    string Global,
    IReadOnlyDictionary<string, PtcBindingFunction> Functions,
    PtcBindingErrorClass? ErrorClass = null);

/// <summary>调用方交给运行时的一次执行请求（上游 <c>PtcRunRequest</c>）。</summary>
/// <param name="Program">程序源码，语言由 <see cref="PtcRuntime.Language"/> 决定。</param>
/// <param name="Bindings">暴露给程序的宿主函数，一个命名空间一个全局对象。</param>
/// <param name="StateOwner">可选的内存状态归属对象；省略表示要一份全新环境。</param>
/// <param name="Cwd">挂载文件系统与子进程执行世界里的工作目录。</param>
/// <param name="TimeoutMs">执行预算（毫秒）：未设置 = 用 provider 默认；显式空 = 无死线。</param>
/// <param name="SandboxPolicy">这次执行已解析的权限（见 <see cref="PtcRuntime"/> 的类备注）。</param>
/// <param name="Signal">中止这次运行；已派发的绑定调用由**调用方**结算。</param>
/// <remarks>
/// <para>
/// <b><paramref name="TimeoutMs"/> 是 <see cref="Optional{T}"/>，因为上游那句是
/// <c>timeoutMs?: number | null</c>。</b> 三种状态语义完全不同：省略（用 provider 的默认）、
/// 显式 <c>null</c>（这次不要死线）、数字（这次就这么多）。<c>double?</c> 只能表达后两种，
/// 而"省略"被读成"没有死线"的症状是**一次本该被掐掉的程序跑到天荒地老**；反过来把省略读成
/// "用默认"、把 null 也读成"用默认"，症状是取消不了。这就是 `C004` 那条约定在这一格上的用处。
/// </para>
/// <para>
/// <b><paramref name="SandboxPolicy"/> 是 <see cref="object"/>，这是刻意的。</b> 上游是
/// <c>SandboxExecutionPolicy</c>（与 <c>SandboxMode</c> 同包）。本仓把执行策略落在 L5 的
/// <c>Dsh.Sandbox.Policy</c>（`C293` 记了理由），而这个服务定义包在 L4 —— 引不到。今天这一格
/// 没有消费者（上游 9 条判据一条都不传它，真正读它的是还没移植的 provider），收窄留给第一个
/// provider 落地的那一片（`C313` gap）。
/// </para>
/// <para>
/// <b><paramref name="Signal"/> 用 <see cref="AbortSignal"/> 而不是
/// <see cref="CancellationToken"/>。</b> 失败结论要引用**那条原因**（"取消就是那个值"），
/// 令牌上放不下原因（`C262`）；这条判断在 §195 与 §205 已经各付过一次代价。
/// </para>
/// </remarks>
public sealed record PtcRunRequest(
    string Program,
    IReadOnlyList<PtcBindingNamespace> Bindings,
    object? StateOwner = null,
    string? Cwd = null,
    Optional<double?> TimeoutMs = default,
    SandboxExecutionPolicy? SandboxPolicy = null,
    AbortSignal? Signal = null);

/// <summary>已解析的执行输入（上游 <c>PtcRunSpec</c>）。</summary>
/// <param name="Request">原始请求。</param>
/// <param name="Cwd">执行世界里那个绝对目录。</param>
/// <param name="TimeoutMs">provider 封顶之后的预算；<see langword="null"/> 表示无死线。</param>
/// <remarks>
/// <para>
/// <b>两格"收窄"就是 <see cref="PtcRunRequest"/> 与它的全部区别，所以这里是组合而不是继承。</b>
/// 上游写的是 <c>interface PtcRunSpec extends PtcRunRequest</c>，只把 <c>cwd</c> 与
/// <c>timeoutMs</c> 变成必填；C# 的记录里"继承"要付一份重复的字段声明（同一份属性有两处真相）。
/// 组合之后，"收窄"这件事由类型本身说清：<see cref="Cwd"/> 非空、<see cref="TimeoutMs"/> 已解析。
/// 代价是读的人要多写一层 <c>spec.Request.Program</c>（`C302` 是同一个取舍）。
/// </para>
/// <para>
/// <b>run 从不自己补一个缺的工作目录或缺的死线选择。</b> 上游注释："run never supplies a
/// missing directory or deadline choice." 到了 <see cref="PtcRuntime.RunAsync"/> 这一层，
/// 这两格必须已经是答案——否则"这次到底受不受死线约束"会有两个说法。
/// </para>
/// </remarks>
public sealed record PtcRunSpec(PtcRunRequest Request, string Cwd, double? TimeoutMs);

/// <summary>一次执行所受的文件约束，与它的最终结论无关（上游 <c>PtcRunSandbox</c>）。</summary>
/// <param name="Mode">这次执行用的文件效果模式。</param>
/// <param name="Denied">程序失败文本里匹配到的拒绝痕迹。</param>
/// <param name="Enforcement">所选后端自报的完整度；完全放开时缺席。</param>
/// <remarks>
/// <b><paramref name="Denied"/> 不是"被拒绝的次数"，也不是执行证据。</b> 上游把它定义成
/// "程序失败文本匹配后端诊断"：它能回答"这次失败看起来像不像被文件策略挡了"，不能回答
/// "策略是否被执行了"。把这两件事混起来的后果是某天有人拿它当审计记录。
/// </remarks>
public sealed record PtcRunSandbox(SandboxMode Mode, bool Denied, SandboxEnforcement? Enforcement = null);

/// <summary>一次运行为什么失败（上游 <c>PtcRunFailure</c>）。</summary>
/// <param name="Kind">失败类别，见 <see cref="PtcFailureKind"/>。</param>
/// <param name="Message">人能读的细节，适合直接喂回模型让它自己改。</param>
/// <remarks>
/// <b>消息是给模型看的，所以它必须能指导下一步。</b> 上游原话："Human-readable detail,
/// suitable for feeding back to a model to self-correct." 一条"程序失败了"会让模型重试同一段
/// 代码；一条"第 3 行的 <c>tools.nope</c> 不存在"才会让它换名字。
/// </remarks>
public sealed record PtcRunFailure(PtcFailureKind Kind, string Message);

/// <summary>一次运行的结论（上游 <c>PtcRunResult</c>）。</summary>
/// <param name="Logs">捕获到的文本，每个来源通道内部保持发出顺序。</param>
/// <param name="Value">程序的完成值（return 或 REPL 最后一个表达式），只在跨过无损 JSON 边界时才有。</param>
/// <param name="Sandbox">provider 真的执行文件策略时，那份约束与观察到的拒绝。</param>
/// <param name="Error">有且仅有失败时在；见 <see cref="PtcRunFailure"/> 的分类。</param>
/// <param name="ValuePresent">宿主适配器显式声明「程序有没有返回值」；见 <see cref="HasValue"/>。</param>
/// <remarks>
/// <para>
/// <b>错误是<b>解析出来的结果</b>上的一个字段，永远不是 <see cref="PtcRuntime.RunAsync"/>
/// 的拒绝。</b> 上游原话："An error is a FIELD on a resolved result, never a rejection of
/// <c>run()</c> — reporting a failed program is the caller's job, not an exception path."
/// 这条不是风格问题：一个跑坏了的程序是**正常业务**（模型写的代码第一次不通是常态），
/// 把它变成异常会让调用方每一处都要 <c>try</c>，而真正的契约误用（比如传了个坏 spec）
/// 就淹没在同一个异常类型里。
/// </para>
/// <para>
/// <b>非法或超限的完成值让整个 run 失败，而不是替换成一段渲染过的字符串。</b> 上游写明了这一点：
/// 悄悄改成 <c>"[object Object]"</c> 会让模型以为它拿到的是自己的返回值。失败或没值的 run
/// 里 <paramref name="Value"/> 缺席。
/// </para>
/// <para>
/// <b>构造参数顺序与上游字段顺序不同：</b> <paramref name="Logs"/> 是唯一必填的一格，所以在
/// 第一位；上游把它写在第三个。记录的位置参数就是调用点读到的顺序，把必填格埋进可选参数中间
/// 会让每一个构造点都要写全三个名字。
/// </para>
/// </remarks>
public sealed record PtcRunResult(
    IReadOnlyList<string> Logs,
    JsonNode? Value = null,
    PtcRunSandbox? Sandbox = null,
    PtcRunFailure? Error = null,
    bool? ValuePresent = null)
{
    /// <summary>程序是否**显式**返回了一个值（含 <c>return null</c>）。</summary>
    /// <remarks>
    /// <para>
    /// ⚠️ **§361 / <c>C332</c>**：上游 <c>ptc.ts:745</c> 用 <c>value !== undefined</c>
    /// 把「没有返回值」与「返回了 null」分成两支，而 <see cref="Value"/> 是
    /// <c>JsonNode?</c> —— .NET 里 JSON null 就是 <see langword="null"/> 引用，
    /// 两件事原本落到同一个值上。宿主适配器用 <see cref="ValuePresent"/> 显式表态：
    /// <see langword="true"/> 表示程序返回了值（哪怕那个值是 JSON null），
    /// <see langword="false"/> 表示没返回值。
    /// </para>
    /// <para>
    /// <b>省略时按 <see cref="Value"/> 是否为空推断</b>，与既有全仓构造点逐字兼容；
    /// 一旦显式给值就**压过推断**——显式 <see langword="false"/> 时不许因为顺手
    /// 带了个 <see cref="Value"/> 就把结果渲染出去。这是「两态可分」的可机检落点。
    /// </para>
    /// </remarks>
    public bool HasValue => ValuePresent ?? Value is not null;
}

/// <summary>provider 的数值预算默认值与上限（上游 <c>PtcRuntime.timeout</c> 的那一格）。</summary>
/// <param name="DefaultMs">省略预算时用多少毫秒。</param>
/// <param name="MaxMs">调用方给的预算会被封顶到这个值。</param>
/// <remarks>
/// <b>两格都是"配置的数"，不是"这一次的数"。</b> 一次运行实际用多少在
/// <see cref="PtcRunSpec.TimeoutMs"/> 上；这里回答的是"这个 provider 默认怎么算"，
/// 而 <c>ptc.ts</c> 拿它去拼 <c>run_code</c> 的参数说明（"Default 120000; capped at …"）。
/// </remarks>
public sealed record PtcRuntimeTimeout(double DefaultMs, double MaxMs);
