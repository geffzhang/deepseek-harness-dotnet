namespace Dsh.Tools;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Cosmokit;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>一次 <c>run_code</c> 的规范输出（上游 <c>RunCodeOutput</c>）。</summary>
/// <param name="Logs">程序打印的每一行，按发生序。</param>
/// <param name="Result">程序返回的值；没有返回值时省略（<c>C004</c> 的「在场」语义）。</param>
/// <param name="Sandbox">观察到的文件沙箱结论；provider 不报时省略。</param>
/// <param name="ResultPresent">桥显式声明「程序有没有返回值」；见 <see cref="HasResult"/>。</param>
/// <remarks>
/// <para>
/// <b>三格都是"可以不在"，而 <paramref name="Logs"/> 是"一定在"。</b> 上游类型写的是
/// <c>{ logs: string[]; result?: JsonValue; sandbox?: PtcRunSandbox }</c>——用 TS 的可选属性区分
/// "程序返回了 <c>null</c>"与"程序没有返回"。
/// </para>
/// <para>
/// ⚠️ **§361 / <c>C332</c> 结账**：`JsonNode?` 本身分不出这两支（.NET 的 JSON null
/// 就是 <see langword="null"/> 引用），旧版靠"<paramref name="Result"/> 为空＝缺席"推断，
/// 于是上游「返回了 null」那一支写不出来。现在由 <see cref="ResultPresent"/> 传
/// <c>PtcRunResult.HasValue</c>，<see cref="ToJson"/> 按它决定 <c>result</c> 键在不在，
/// 渲染按它把 JSON null 写成 <c>null</c>。
/// </para>
/// <para>
/// <b>它<b>不是</b>工具返回给注册表的那个值。</b> 这一格是 §216 修正的一处真缺陷（`C325`）：
/// 注册表要求工具的规范值是**无损 JSON 树**（<c>CreateSuccessResult</c> 先
/// <c>JsonValues.TrySnapshot</c> 再按 <see cref="RunCode.OutputSchema"/> 校验），而一条 C# 记录过不了
/// 那两关——症状是每次都报 <c>value is not lossless JSON</c>。上游没有这个问题，因为它的
/// <c>RunCodeOutput</c> 是一个 interface、值就是普通对象。
/// 于是本仓把它拆成两件事：这个记录是**桥内部的三格**，<see cref="ToJson"/> 交出符合契约的那棵树。
/// </para>
/// </remarks>
public sealed record RunCodeOutput(
    IReadOnlyList<string> Logs,
    JsonNode? Result = null,
    PtcRunSandbox? Sandbox = null,
    bool? ResultPresent = null)
{
    /// <summary>程序是否显式返回了值（含 JSON null）；省略时按 <see cref="Result"/> 推断。</summary>
    public bool HasResult => ResultPresent ?? Result is not null;

    /// <summary>投影成输出契约要求的那个对象。</summary>
    /// <returns>键序为 <c>logs</c> / <c>result</c> / <c>sandbox</c> 的字典。</returns>
    /// <remarks>
    /// <b>「没有这一格」与「这一格是 null」靠 <see cref="HasResult"/> 分开。</b>
    /// 输出 schema 的 <c>additionalProperties: false</c> 只挡多出来的键，而
    /// <c>result: null</c> 是合法的（作者面 <c>type: json</c> 编译成空 schema）。
    /// 省略 <see cref="ResultPresent"/> 时按旧口径推断，既有构造点逐字兼容。
    /// </remarks>
    internal IReadOnlyDictionary<string, object?> ToJson()
    {
        var output = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["logs"] = Logs.Select(static line => (object?)line).ToList(),
        };

        if (HasResult)
        {
            // §361 / C332：显式 return null 时键**在**、值是 CLR null；
            // 上游 `value !== undefined ? { result: value } : {}` 的同一支。
            output["result"] = Result is { } result ? JsonNodes.From(result) : null;
        }

        if (Sandbox is { } sandbox)
        {
            var projection = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["mode"] = SandboxModes.ToWire(sandbox.Mode),
                ["denied"] = sandbox.Denied,
            };

            if (sandbox.Enforcement is { } enforcement)
            {
                projection["enforcement"] = enforcement == SandboxEnforcement.Partial ? "partial" : "full";
            }

            output["sandbox"] = projection;
        }

        return output;
    }
}

/// <summary>
/// <c>run_code</c> 的**定义面**：三段语言 flavor、控制参数、升级提示、flavor 解析、
/// 以及输出渲染（上游 <c>packages/core/tools/src/ptc.ts</c> 的 42–286 行与 754–792 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只管"模型看见什么"，不管"程序怎么跑"。</b> 上游把定义面与派发桥写在同一个
/// <c>createRunCodeTool</c> 里（792 行）；本仓按 §210 切开：这一片落定义面与装配面，
/// <see cref="Create"/> 收进来的 <c>execute</c> 由调用方给——B3.9g 给的是**运行前校验**，
/// B3.9h 换成整条桥。
/// </para>
/// <para>
/// <b>三段 flavor 的文本必须逐字照抄。</b> 它们不是普通文案：判据 490/521 钉的是
/// <c>'Execute a TypeScript program'</c> 与 <c>'The program: the body of an async TypeScript
/// function.'</c> 这种**逐字**片段，而模型正是靠这几句知道 <c>code</c> 里该写什么。
/// </para>
/// </remarks>
public static class RunCode
{
    /// <summary>
    /// 模型面看到的工具名（上游 <c>RUN_CODE_NAME</c>）。
    /// </summary>
    /// <remarks>
    /// <b>名字只有一份，就在注册表上那一格。</b> 保留名判定（<c>Register</c> / <c>Restrict</c> /
    /// 折叠）与这里的 schema 投影必须读同一个常量，否则"注册被拒"与"schema 里写的是另一个名字"
    /// 会各自为政——症状是一个叫 <c>run-code</c> 的工具既注册不上、又谁也不认。
    /// </remarks>
    public const string ToolName = ToolRuntime.RunCodeName;

    /// <summary>一个语言的模型面文本（上游 <c>RunCodeFlavor</c>）。</summary>
    /// <param name="Description">工具描述。</param>
    /// <param name="CodeDescription"><c>code</c> 参数的描述。</param>
    /// <remarks>
    /// <b>两格绑在一个类型里，是为了不让它们各自漂。</b> 上游注释："a language's two
    /// model-facing strings share one source of truth"——一段说"写异步函数体"、另一段说
    /// "写完整程序"，模型会照着前一句写、被后一句校验。
    /// </remarks>
    internal sealed record Flavor(string Description, string CodeDescription);

    /// <summary>一段 flavor 的可替换执行说明（上游 <c>runCodeFlavor</c> 的第二个参数）。</summary>
    /// <param name="ProgramDescription">描述 <c>code</c> 是什么的那半句。</param>
    /// <param name="OutputInstruction">"输出怎么算"的那句。</param>
    /// <param name="CodeDescription"><c>code</c> 参数的描述。</param>
    private sealed record FlavorExecution(
        string ProgramDescription,
        string OutputInstruction,
        string CodeDescription);

    /// <summary>按语言造一段 flavor（上游 <c>runCodeFlavor</c>）。</summary>
    /// <param name="language">语言名，出现在两段文本里。</param>
    /// <param name="execution">可替换的三句；省略时用"完整程序"那套默认。</param>
    /// <returns>拼好的两段文本。</returns>
    /// <remarks>
    /// <b>默认值在 C# 里必须显式化。</b> 上游用默认参数（<c>execution = { … }</c>，其中
    /// <c>codeDescription</c> 本身又插了 <c>language</c>）；本仓拆成"调用方给不给"一个分叉，
    /// 因为默认参数里带插值的写法要求参数是编译期常量。
    /// </remarks>
    private static Flavor FlavorFor(string language, FlavorExecution? execution = null) =>
        new(
            $"Execute a {language} program against the available tools. Takes two required arguments: "
            + $"`code`, {execution?.ProgramDescription ?? "the program to execute"}, "
            + "and `description`, a short summary of what the program does. "
            + "Call tools as `await tools.name(args)` per the declarations in the system prompt. "
            + $"{execution?.OutputInstruction ?? "Curate the program output."} "
            + "Image-bearing subtool results are attached after the run.",
            execution?.CodeDescription
                ?? $"The {language} program to execute, following this tool's execution instructions.");

    /// <summary>完整 TypeScript 程序。</summary>
    internal static readonly Flavor TypeScriptFlavor = FlavorFor("TypeScript");

    /// <summary>TypeScript 函数体（<c>programFormat === 'function-body'</c>）。</summary>
    internal static readonly Flavor TypeScriptFunctionFlavor = FlavorFor(
        "TypeScript",
        new FlavorExecution(
            "the BODY of an async function (erasable syntax only; top-level `await` and `return` work)",
            "Only what you print or return is program output — curate it.",
            "The program: the body of an async TypeScript function."));

    /// <summary>完整 Python 程序。</summary>
    internal static readonly Flavor PythonFlavor = FlavorFor("Python");

    /// <summary>
    /// 本仓发布呈现的两种语言（上游 <c>PtcSdkLanguage</c> 与 <c>RUN_CODE_FLAVORS</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它必须与 SDK 渲染器那张表一一对应。</b> 上游用 <c>satisfies Record&lt;PtcSdkLanguage, …&gt;</c>
    /// 让编译器守住"两张表步调一致"；本仓两张表都是字典，守它的是判据
    /// <c>EmitsTheFlavorOfTheMountedRuntimeLanguage</c> 那一族（一个语言只有 flavor 没有渲染器
    /// 时，提示词里会出现一段声明了工具、却渲染不出 SDK 的文本）。
    /// </para>
    /// <para>
    /// <b>表本身是 <c>Record&lt;string, …&gt;</c>，因为 <c>PtcRuntime.Language</c> 是无约束字符串。</b>
    /// 上游注释原话：语言联合钉住"本仓发布什么"，而 <c>Object.hasOwn</c> 守的是"挂上来的运行时
    /// 报了什么"。本仓的 <see cref="ContainsFlavor"/> 就是那个守卫。
    /// </para>
    /// </remarks>
    internal static readonly IReadOnlyDictionary<string, Flavor> Flavors =
        new Dictionary<string, Flavor>(StringComparer.Ordinal)
        {
            ["typescript"] = TypeScriptFlavor,
            ["python"] = PythonFlavor,
        };

    /// <summary><c>description</c> 参数的描述（与语言无关，上游 <c>RUN_CODE_DESCRIPTION_PARAM_DESCRIPTION</c>）。</summary>
    internal const string DescriptionParamDescription =
        "Clear, concise description of what this program does in active voice, "
        + "5-10 words (shown in the UI). "
        + "Examples: \"Count TODO markers across packages\"; "
        + "\"Read failing test and its fixture\"; \"Rename config key in every cordis.yml\".";

    /// <summary>三种语言都提供的执行控制参数（上游 <c>RUN_CODE_CONTROLS</c>）。</summary>
    /// <remarks>
    /// <b>它是"基础表"，不是"最终表"。</b> <see cref="ControlParameters"/> 按运行时的两格能力
    /// （<c>Timeout</c> / <c>SandboxMode</c>）决定留哪几个；没有挂运行时的时候（目录生成器读
    /// schema）就原样交这张表。
    /// </remarks>
    private static IReadOnlyDictionary<string, object?> Controls { get; } =
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["timeoutMs"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.Number,
                ["description"] = "Positive elapsed-time budget in milliseconds, capped by the deployment maximum.",
            },
            ["sandbox_permissions"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.String,
                ["enum"] = EscalationTargets,
                ["description"] = "Wider sandbox mode for this complete program execution; requires justification and approval.",
            },
            ["justification"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.String,
                ["description"] = "Reason this complete program needs wider access, shown to the user for approval. Use the language of the user’s current request.",
            },
        };

    /// <summary>一次程序执行可以被升级到的沙箱模式（上游 <c>ESCALATION_TARGETS</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这一格在 B3.9g 里写错过，B3.9j 修。</b> 当时从 <see cref="SandboxModes.All"/> 投影，
    /// 于是参数表公告了**三个**值——把只读也公告成了一个可以请求的升级目标，而只读是地板。
    /// 上游那张表是**两个**值，它住在沙箱包的 <c>escalation.ts</c> 里，而它的判据也住在
    /// <c>escalation.spec.ts</c> 里（`the target enum is the closed set`）；g 只搬了
    /// <c>ptc.spec.ts</c>，于是这一格在两侧都没有牙齿。现在表回到它该在的地方
    /// （<see cref="EscalationRules.Targets"/>），这一行只是**线格式投影**。
    /// </para>
    /// <para>
    /// <b>写成每次现算的表达式属性，而不是静态字段。</b> 它被 <see cref="Controls"/> 的静态初始化
    /// 引用，而静态字段按**声明序**初始化：声明在后面时先读到的是 <see langword="null"/>。
    /// 三处消费都是"读一下就丢"，现算的代价是两个元素的投影。
    /// </para>
    /// </remarks>
    private static IReadOnlyList<string> EscalationTargets =>
        [.. EscalationRules.Targets.Select(SandboxModes.ToWire)];

    /// <summary>输出里 <c>sandbox.mode</c> 那个枚举：**三个**值（上游 <c>ptc.ts</c> 363 行）。</summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 它和 <see cref="EscalationTargets"/> 只差一个字，却是两张不同的表。</b> 升级目标
    /// 是"能从地板往上要的档"（两个，不含只读）；输出是"这次执行真的处在哪一档"（三个，
    /// 含只读）。§230 之前这一格错用了升级表，症状是**成功结论被 schema 拒掉**：
    /// 一台只会部分强制、且真的拒过一次操作的机器（`read-only` + `partial` + `denied`）
    /// 交上来的结论通不过自己的输出校验，模型收到的是一句
    /// `"value.sandbox.mode" must be one of ["workspace-write","danger-full-access"]`——
    /// 而只读正是最常见的档。
    /// </para>
    /// <para>
    /// <b>为什么这种错能活下来。</b> 输出 schema 的牙齿在 <c>execute</c> 返回之后才咬，
    /// 而 B3.9 那些判据里的假运行时都不报沙箱（`Sandbox: null` ⇒ 这一格根本不出现）。
    /// 只有"程序成功 + 结论带沙箱"这一条路会踩到它——所以补它的判据必须走**成功**那条路。
    /// </para>
    /// </remarks>
    private static IReadOnlyList<string> SandboxModeWireValues =>
        [.. SandboxModes.All.Select(SandboxModes.ToWire)];

    /// <summary>按运行时的能力裁剪执行控制参数（上游 <c>controlParameters</c>）。</summary>
    /// <param name="runtime">挂着的运行时；没有时为 <see langword="null"/>。</param>
    /// <returns>这一份 schema 该带的参数表。</returns>
    /// <remarks>
    /// <para>
    /// <b>没有运行时 ⇒ 交基础表。</b> 上游注释："Catalog readers have no mounted runtime;
    /// real model assembly requires one." 读 schema 的两条没挂运行时的路径（目录生成器与
    /// <c>schemas()</c>）都不喂模型。
    /// </para>
    /// <para>
    /// <b>有时间预算 ⇒ 换掉 <c>timeoutMs</c> 的描述，带上默认值与上限。</b> 判据 2320 钉的是
    /// <c>'Default 120000; capped at 600000'</c> 这段；不换描述的后果是模型不知道上限，
    /// 于是它写一个 20 分钟的程序，被静默截到 10 分钟。
    /// </para>
    /// <para>
    /// <b>没有 <c>sandboxMode</c> ⇒ 连两格升级字段一起不出现。</b> "我没有约束能力"与
    /// "没有约束"是两件事（<see cref="PtcRuntime.SandboxMode"/> 的备注）；参数表里留着它，
    /// 模型就会去请求一次它得不到的升级。
    /// </para>
    /// </remarks>
    internal static IReadOnlyDictionary<string, object?> ControlParameters(PtcRuntime? runtime)
    {
        if (runtime is null)
        {
            return Controls;
        }

        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (runtime.Timeout is { } timeout)
        {
            parameters["timeoutMs"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.Number,
                ["description"] =
                    "Positive elapsed-time budget in milliseconds, including nested tool and approval waits. "
                    + $"Default {JsNumbers.Format(timeout.DefaultMs)}; "
                    + $"capped at {JsNumbers.Format(timeout.MaxMs)}. "
                    + "Zero does not disable the deadline.",
            };
        }

        if (runtime.SandboxMode is not null)
        {
            parameters["sandbox_permissions"] = Controls["sandbox_permissions"];
            parameters["justification"] = Controls["justification"];
        }

        return parameters;
    }

    /// <summary>升级一旦发生要说清的后果（上游 <c>escalationGuidance</c>）。</summary>
    /// <param name="runtime">挂着的运行时。</param>
    /// <returns>追加到描述或失败文本末尾的一段；不支持约束时是空串。</returns>
    /// <remarks>
    /// <b>它挂在两个地方：工具描述末尾与失败结论里。</b> 描述那一处让模型事先知道"一次执行一次
    /// 授权"；失败那一处（<see cref="RenderFailure"/> 的调用方）让它在被拒之后知道**不要重放**——
    /// 上游的措辞把"先前的影响可能已经发生了"写进了同一句。
    /// </remarks>
    internal static string EscalationGuidance(PtcRuntime? runtime) =>
        runtime?.SandboxMode is null
            ? string.Empty
            : " A sandbox escalation approves this complete program for one execution only. "
                + "Nested tools retain their own policies and approvals. "
                + "Request wider access only after evidence of a denial. "
                + "Earlier effects may already have completed: inspect them before explicitly retrying. "
                + "Programs are never replayed automatically.";

    /// <summary>语言是否在 flavor 表里（上游 <c>Object.hasOwn</c> 的守卫）。</summary>
    /// <param name="language">运行时报的语言。</param>
    /// <returns>表里有这一项时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>它守的不是"两种发布语言"，而是"挂上来的运行时报了什么"。</b> 上游注释写得很直：
    /// 表与渲染器的步调由编译器守（<c>satisfies</c>），而 <c>Object.hasOwn</c> 守的是
    /// 一个报着 <c>ruby</c> 的运行时——那必须响亮失败，而不是拿继承来的成员当 flavor。
    /// </remarks>
    internal static bool ContainsFlavor(string? language) =>
        language is not null && Flavors.ContainsKey(language);

    /// <summary>已知语言的引用形式（<c>"typescript", "python"</c>），供两处响亮失败共用。</summary>
    /// <returns>按表序拼好的一段。</returns>
    /// <remarks>
    /// <b>两处错误的 <c>(known: …)</c> 必须逐字相同。</b> 上游在 <c>resolveFlavor</c> 与
    /// <c>requirePtcRuntime</c> 里各拼了一遍；判据 534 只钉 flavor 那一处，但两处文案一旦分岔，
    /// 读日志的人会以为是两件事。
    /// </remarks>
    internal static string KnownLanguages =>
        string.Join(", ", Flavors.Keys.Select(JsText.Quote));

    /// <summary>模型看不见的那一半：按语言取 flavor（上游 <c>resolveFlavor</c>）。</summary>
    /// <param name="peek">读运行时而不要求它存在的探针。</param>
    /// <returns>投影这一刻该用的 flavor。</returns>
    /// <exception cref="InvalidOperationException">挂着的运行时报了一个表里没有的语言。</exception>
    /// <remarks>
    /// <para>
    /// <b>没有运行时 ⇒ 降级成 TypeScript，而不是抛。</b> 上游的理由写得很细：读定义的两条路径
    /// （定义读取与 <c>schemas()</c>）都不喂模型——真正装配的那条路上，
    /// <c>wireSchemas</c> 在投影**之前**就调了 <c>requirePtcRuntime</c>。
    /// </para>
    /// <para>
    /// <b>这个守卫自己拥有"运行时报了未知语言"这一格。</b> 装配那条路会被
    /// <c>requirePtcRuntime</c> 更早地拒掉（它的错误提的是渲染器表），而这里要能**独立**到达：
    /// 判据 534 挂一个报 <c>ruby</c> 的运行时、直接读定义的 <c>description</c>。
    /// </para>
    /// </remarks>
    internal static Flavor ResolveFlavor(Func<PtcRuntime?> peek)
    {
        var runtime = peek();
        if (runtime is null)
        {
            return TypeScriptFlavor;
        }

        if (!ContainsFlavor(runtime.Language))
        {
            throw new InvalidOperationException(
                $"dsh-tools: no run_code schema flavor registered for runtime language "
                + $"{JsText.Quote(runtime.Language)} (known: {KnownLanguages})");
        }

        return string.Equals(runtime.Language, "typescript", StringComparison.Ordinal)
            && string.Equals(runtime.ProgramFormat, PtcRuntime.FunctionBodyProgramFormat, StringComparison.Ordinal)
                ? TypeScriptFunctionFlavor
                : Flavors[runtime.Language];
    }

    /// <summary>造这一份 schema 的完整描述（上游那个 <c>description</c> getter）。</summary>
    /// <param name="flavor">已解析的 flavor。</param>
    /// <param name="runtime">挂着的运行时。</param>
    /// <returns>模型读到的整段描述。</returns>
    /// <remarks>
    /// <b>四段拼接，每一段都有自己的判据。</b> ① flavor 正文（490/521）；② 运行时的程序说明
    /// （2320 的 <c>'Programs start with an empty environment.'</c>，空串当缺席——上游的
    /// truthiness）；③ 那句 cwd 说明**只在挂了运行时**时追加（551 靠它区分两条路径）；
    /// ④ 升级提示（2320 的 <c>'Nested tools retain their own policies'</c>）。
    /// </remarks>
    private static string Describe(Flavor flavor, PtcRuntime? runtime)
    {
        var instructions = runtime?.ExecutionInstructions;
        return flavor.Description
            + (string.IsNullOrEmpty(instructions) ? string.Empty : $" {instructions}")
            + (runtime is null
                ? string.Empty
                : " Each program starts in the Session's current directory. Running programs keep their initial directory.")
            + EscalationGuidance(runtime);
    }

    /// <summary>投影这一刻的 schema（上游那两个 getter 的等价物）。</summary>
    /// <param name="peek">读运行时的探针。</param>
    /// <returns>名字、描述、参数表全都按当前运行时算好的一份。</returns>
    /// <remarks>
    /// <para>
    /// <b>参数表是**重新编译**出来的，不是拿基础表拼的。</b> 上游注释："Recompile through the
    /// same spec→schema projection defineTool used, so the emitted schema always matches the
    /// validated specification." 走同一条编译路径还带来一个副作用：参数顺序由作者面插入序决定
    /// （判据 465 钉 <c>code</c> 在 <c>description</c> 之前）。
    /// </para>
    /// <para>
    /// <b>它每次被读都重算。</b> 这是 <see cref="ToolDefinition.EmitSchema"/> 存在的理由：
    /// 上游把这两个 getter 定义成**可枚举属性**，而本仓的 <see cref="ToolDefinition.Schema"/>
    /// 是值快照（<c>C286</c>）。
    /// </para>
    /// </remarks>
    internal static ToolSchema Shape(Func<PtcRuntime?> peek)
    {
        var runtime = peek();
        var flavor = ResolveFlavor(peek);
        var spec = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.String,
                ["required"] = true,
                ["description"] = flavor.CodeDescription,
            },
            ["description"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.String,
                ["required"] = true,
                ["description"] = DescriptionParamDescription,
            },
        };
        foreach (var control in ControlParameters(runtime))
        {
            spec[control.Key] = control.Value;
        }

        return new ToolSchema(ToolName, Describe(flavor, runtime), ParametersOf(spec));
    }

    /// <summary>规范输出 schema（上游 <c>output.schema</c>）。</summary>
    /// <returns>三格的规范声明。</returns>
    /// <remarks>
    /// <b><c>result</c> 是 <c>{ type: 'json' }</c>，不是空对象。</b> 本仓的作者面把 <c>json</c>
    /// 编译成无约束（<see cref="AuthorSchema.CompileValueSpec"/> 的 <c>case "json"</c>）；写成
    /// <c>{}</c> 也能编译，但"这个字段接受任意 JSON"就变成了"这个字段没声明"，而
    /// <c>additionalProperties: false</c> 之下两者对模型的意义不同。
    /// </remarks>
    private static object? OutputSchema() =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = JsonSchemaTypes.Object,
            ["additionalProperties"] = false,
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["logs"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = JsonSchemaTypes.Array,
                    ["required"] = true,
                    ["items"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = JsonSchemaTypes.String,
                    },
                },
                ["result"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "json",
                },
                ["sandbox"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = JsonSchemaTypes.Object,
                    ["additionalProperties"] = false,
                    ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["mode"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["type"] = JsonSchemaTypes.String,
                            ["required"] = true,
                            ["enum"] = SandboxModeWireValues,
                        },
                        ["denied"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["type"] = "boolean",
                            ["required"] = true,
                        },
                        ["enforcement"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["type"] = JsonSchemaTypes.String,
                            ["enum"] = new[] { "full", "partial" },
                        },
                    },
                },
            },
        };

    /// <summary>两字符缩进（上游 <c>JSON_INDENT</c>）。</summary>
    private const string JsonIndent = "  ";

    /// <summary>
    /// 总缩进上限（上游 <c>MAX_JSON_INDENT_CHARS</c>）：ECMAScript 把
    /// <c>JSON.stringify</c> 的 <c>space</c> 截到十个字符，渲染器照这个上界把更深的子树压平。
    /// </summary>
    private const int MaxJsonIndentChars = 10;

    /// <summary>把一份规范 JSON 值渲染成模型读的文本（上游 <c>renderValue</c>）。</summary>
    /// <param name="value">程序的返回值。</param>
    /// <returns>字符串**原样**，其余按两空格缩进的 JSON。</returns>
    /// <remarks>
    /// <b>字符串不加引号。</b> 上游 <c>typeof value === 'string' ? value : renderJsonValue(value)</c>：
    /// 一个返回 <c>"done"</c> 的程序，模型读到的是 <c>done</c> 而不是 <c>"done"</c>。
    /// </remarks>
    internal static string RenderValue(JsonNode value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return value is JsonValue scalar && scalar.TryGetValue<string>(out var text)
            ? text
            : RenderJsonValue(value);
    }

    /// <summary>渲染一份非字符串的 JSON 根（上游 <c>renderJsonValue</c>）。</summary>
    /// <param name="value">规范 JSON 值。</param>
    /// <returns>两空格缩进的文本；超过缩进上界的子树压成一行。</returns>
    /// <remarks>
    /// <para>
    /// <b>迭代而不是递归。</b> 上游注释："without recursive traversal or unbounded indentation
    /// growth"——程序的返回值可以有十万层，递归版会在某一天以一个栈溢出结束，而那看起来
    /// 像"这个工具偶尔崩"。本仓用显式栈，代价是数组/对象要**倒序**压栈。
    /// </para>
    /// <para>
    /// <b>压缩是"深度乘缩进长度超过十"就整棵子树压平。</b> 判据（B3.9h 的 1907）钉的是
    /// "深嵌套不产生二次方缩进"——照抄 <c>JSON.stringify</c> 的 <c>space</c> 语义会让缩进量
    /// 随深度线性增长、总文本二次方增长。
    /// </para>
    /// </remarks>
    internal static string RenderJsonValue(JsonNode value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var chunks = new List<string>();
        var tasks = new Stack<RenderTask>();
        tasks.Push(new RenderTask.Value(value, 0, Compact: false));
        while (tasks.Count > 0)
        {
            var task = tasks.Pop();
            if (task is RenderTask.Text literal)
            {
                chunks.Add(literal.Content);
                continue;
            }

            var current = (RenderTask.Value)task;
            switch (current.Node)
            {
                // JSON 的 null 在 System.Text.Json 里就是 null 引用（没有「缺席」这一形态），
                // 而上游在这里先判 null —— 两侧的判断依据不同，落点是同一句 "null"。
                case null:
                    chunks.Add("null");
                    continue;
                case JsonValue scalar:
                {
                    switch (scalar.GetValueKind())
                    {
                        case JsonValueKind.True:
                            chunks.Add("true");
                            continue;
                        case JsonValueKind.False:
                            chunks.Add("false");
                            continue;
                        case JsonValueKind.String:
                            chunks.Add(JsText.Quote(scalar.GetValue<string>()));
                            continue;
                    }

                    if (TryNumber(scalar, out var number))
                    {
                        chunks.Add(JsNumbers.Format(number));
                        continue;
                    }

                    throw new InvalidOperationException("cannot render a JSON scalar that is neither null, boolean, number, nor string");
                }
            }

            var compact = current.Compact
                || ((current.Depth + 1) * JsonIndent.Length) > MaxJsonIndentChars;
            var childDepth = current.Depth + 1;
            if (current.Node is JsonArray array)
            {
                chunks.Add("[");
                if (array.Count == 0)
                {
                    chunks.Add("]");
                    continue;
                }

                tasks.Push(new RenderTask.Text(compact ? "]" : $"\n{Repeat(current.Depth)}]"));
                for (var index = array.Count - 1; index >= 0; index -= 1)
                {
                    tasks.Push(new RenderTask.Value(array[index], childDepth, compact));
                    tasks.Push(new RenderTask.Text(
                        compact
                            ? index == 0 ? string.Empty : ","
                            : $"{(index == 0 ? "\n" : ",\n")}{Repeat(childDepth)}"));
                }

                continue;
            }

            var properties = (JsonObject)current.Node;
            chunks.Add("{");
            if (properties.Count == 0)
            {
                chunks.Add("}");
                continue;
            }

            tasks.Push(new RenderTask.Text(compact ? "}" : $"\n{Repeat(current.Depth)}}}"));
            var members = properties.ToArray();
            for (var index = members.Length - 1; index >= 0; index -= 1)
            {
                var (key, item) = (members[index].Key, members[index].Value);
                tasks.Push(new RenderTask.Value(item, childDepth, compact));
                tasks.Push(new RenderTask.Text(
                    compact
                        ? $"{(index == 0 ? string.Empty : ",")}{JsText.Quote(key)}:"
                        : $"{(index == 0 ? "\n" : ",\n")}{Repeat(childDepth)}{JsText.Quote(key)}: "));
            }
        }

        return string.Concat(chunks);
    }

    /// <summary>把一个 JSON 数字读成 <see cref="double"/>（按容器里实际装的那种宽度）。</summary>
    /// <param name="scalar">非字符串的 JSON 标量。</param>
    /// <param name="number">读到的值。</param>
    /// <returns>是数字时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b><c>JsonValue.TryGetValue&lt;double&gt;</c> 只认自己那种宽度。</b> 程序的返回值可能来自
    /// <see cref="JsonNode.Parse(string)"/>（整数会落成 <see cref="long"/> 或
    /// <see cref="JsonElement"/> 的 double），也可能是宿主自己塞的 <see cref="int"/>。上游只有一种
    /// number；本仓要在这三格里都能读出来，否则"程序返回了 42"会变成一条渲染器异常。
    /// </remarks>
    private static bool TryNumber(JsonValue scalar, out double number)
    {
        if (scalar.TryGetValue<double>(out number))
        {
            return true;
        }

        if (scalar.TryGetValue<long>(out var integer))
        {
            number = integer;
            return true;
        }

        if (scalar.TryGetValue<decimal>(out var precise))
        {
            number = (double)precise;
            return true;
        }

        number = 0;
        return false;
    }

    private static string Repeat(int depth) => string.Concat(Enumerable.Repeat(JsonIndent, depth));

    /// <summary>渲染栈上的一项：一段字面量，或一个待展开的值（上游 <c>JsonRenderTask</c>）。</summary>
    /// <remarks>
    /// <b>上游是带判别式的联合，本仓是封闭继承。</b> 两个事例都不带状态、只在遍历里出现，
    /// 写成两条 <c>sealed record</c> 让 <c>switch</c> 的穷尽性由编译器守；判据侧不用认识它们。
    /// </remarks>
    private abstract record RenderTask
    {
        private RenderTask()
        {
        }

        /// <summary>一段已经算好的文本。</summary>
        /// <param name="Content">要原样拼进去的片段。</param>
        internal sealed record Text(string Content) : RenderTask;

        /// <summary>一个待展开的值。</summary>
        /// <param name="Node">值本身。</param>
        /// <param name="Depth">它所在的缩进层数（根是 0）。</param>
        /// <param name="Compact">它的祖先是否已经触发了压平。</param>
        internal sealed record Value(JsonNode? Node, int Depth, bool Compact) : RenderTask;
    }

    /// <summary>输出渲染（上游 <c>output.render</c>）。</summary>
    /// <param name="_">模型给的参数；这一层不用它。</param>
    /// <param name="value">规范输出，一个 <see cref="RunCodeOutput"/>。</param>
    /// <param name="peek">读运行时的探针（升级提示要按它分岔）。</param>
    /// <returns>恰好一个文本块。</returns>
    /// <remarks>
    /// <para>
    /// <b>三段拼接、各有判据。</b> ① 日志按行；② 返回值（<see cref="RenderValue"/>）；
    /// ③ 沙箱的两句（部分实施 ＋ 被拒）。空段被丢掉，全空时给
    /// <c>(run_code completed with no output)</c>——上游用一句话把"程序什么都没做"与
    /// "渲染坏了"分开。
    /// </para>
    /// <para>
    /// <b>被拒那一句带着升级提示。</b> 这是 <see cref="EscalationGuidance"/> 的第二个落点：
    /// 描述里那句是"事先知情"，这里这句是"事后别重放"。
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<ContentBlock> Render(
        object? _,
        object? value,
        Func<PtcRuntime?> peek)
    {
        // 收进来的是**输出契约要求的那棵树**，不是 <see cref="RunCodeOutput"/>（`C325`）：
        // 注册表在渲染之前已经做过一次无损快照，记录过不了那一关。
        if (value is not IReadOnlyDictionary<string, object?> output)
        {
            throw new InvalidOperationException("run_code output must be the canonical object");
        }

        var parts = new List<string>(3);
        var logs = string.Join("\n", output["logs"] as IEnumerable<object?> ?? []);
        if (logs.Length > 0)
        {
            parts.Add(logs);
        }

        // §361 / C332：键在但值为 null ⇒ 渲染 "null"；键不在 ⇒ 这一段整段丢掉。
        // 旧写法把 `JsonNodes.To(null)` 的 null 当"键不在"，于是 `return null` 会
        // 落进下面那句 `(run_code completed with no output)`，与上游 1884 相反。
        if (output.TryGetValue("result", out var rawResult))
        {
            var node = JsonNodes.To(rawResult);
            var rendered = node is null ? "null" : RenderValue(node);
            if (rendered.Length > 0)
            {
                parts.Add(rendered);
            }
        }

        var sandbox = output.TryGetValue("sandbox", out var rawSandbox)
            ? rawSandbox as IReadOnlyDictionary<string, object?>
            : null;

        if (sandbox is not null && sandbox["enforcement"] as string == "partial")
        {
            parts.Add("File sandbox enforcement is partial on this host.");
        }

        if (sandbox is not null && sandbox["denied"] is true)
        {
            parts.Add(
                $"The {sandbox["mode"]} file sandbox denied an operation."
                + EscalationGuidance(peek()));
        }

        return [new TextBlock(parts.Count > 0 ? string.Join("\n", parts) : "(run_code completed with no output)")];
    }

    /// <summary>造出 <c>run_code</c> 的注册表定义（上游 <c>createRunCodeTool</c> 的定义那半）。</summary>
    /// <param name="execute">运行前校验 ＋ 桥（B3.9g 给前半段，B3.9h 换成整条）。</param>
    /// <param name="peek">读 <c>ctx.ptcRuntime</c> 而不抛的探针。</param>
    /// <returns>注册表就绪的定义。</returns>
    /// <remarks>
    /// <para>
    /// <b>静态那一份 spec 仍然要编译一次。</b> 上游注释："Argument VALIDATION still keys off
    /// this static spec (defineTool closes over it), which is language-independent (one required
    /// string <c>code</c>)." 于是"少了 <c>code</c>"这条错误文案与运行时的语言无关，判据 465 的
    /// 尾巴正是它。
    /// </para>
    /// <para>
    /// <b>描述与参数在<b>投影</b>时重算（<see cref="ToolDefinition.EmitSchema"/>）。</b> 这是
    /// <c>C317</c>：上游的两个 <c>Object.defineProperty</c> getter，本仓是"一格委托"。
    /// </para>
    /// </remarks>
    public static ToolDefinition Create(
        Func<object?, ToolRunContext, Task<object?>> execute,
        Func<PtcRuntime?> peek)
    {
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(peek);

        var definition = DefineTool.Create(new DefineToolOptions
        {
            Name = ToolName,
            // 占位：投影时由 EmitSchema 换成当前运行时的 flavor。上游同样拿 TS 那一份当占位。
            Description = TypeScriptFlavor.Description,
            Parameters = StaticParameters(),
            Output = new ToolOutputSpec(OutputSchema(), (args, value) => Render(args, value, peek)),
            Execute = execute,
            // 模型写的 description 是这次调用**永远可见**的 UI 标签（bash 的 description 先例），
            // 程序本体走 `RawInput`。上游 `presentCall: args => ({card:'generic', title: args.description,
            // kind:'execute', rawInput: args.code})` 就这四格。
            // ⚠️ **故意没有 presentResult**：通用卡片回退会保留这个标题、直接渲染结论内容，
            // 于是不必把一大段原始结果再塞进一次宿主视图。这句"故意"是有判据的（上游 1668／1687／1703
            // 三条都判 `'presentResult' in tool === false`），不是省事。
            PresentCall = args =>
            {
                var table = (IReadOnlyDictionary<string, object?>)args!;
                return new ToolCallView.GenericCard(
                    (string)table["description"]!,
                    ToolCallKind.Execute,
                    table["code"]);
            },
        });

        return definition with { EmitSchema = () => Shape(peek) };
    }

    /// <summary>静态那一份参数 spec（语言无关，只用于校验与占位）。</summary>
    /// <returns>两张必填 ＋ 三个基础控制参数。</returns>
    private static IReadOnlyDictionary<string, object?> StaticParameters()
    {
        var spec = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.String,
                ["required"] = true,
                ["description"] = TypeScriptFlavor.CodeDescription,
            },
            ["description"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.String,
                ["required"] = true,
                ["description"] = DescriptionParamDescription,
            },
        };
        foreach (var control in Controls)
        {
            spec[control.Key] = control.Value;
        }

        return spec;
    }

    /// <summary>把编译好的对象根读回"参数 map"容器（同 <c>DefineTool.ParametersOf</c>）。</summary>
    /// <param name="spec">作者面的逐属性 spec。</param>
    /// <returns>同一个对象根，容器视图。</returns>
    /// <remarks>
    /// <b>写一份而不是把 <c>DefineTool</c> 的那个私有方法改成 internal。</b> 那是三行的
    /// 断言视图（<see cref="JsonSchemaNode.Raw"/> 的强转），把它公开出去只会让"哪里能读 schema"
    /// 多一个入口；两份的漂移面为零，因为两处都是同一个强转。
    /// </remarks>
    private static IReadOnlyDictionary<string, object?> ParametersOf(IReadOnlyDictionary<string, object?> spec) =>
        AuthorSchema.CompileParameterSpec(spec).Raw as IReadOnlyDictionary<string, object?>
        ?? throw new InvalidOperationException("compiled parameter schema is not an object root");
}
