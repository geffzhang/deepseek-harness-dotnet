namespace Dsh.Sandbox.Policy;

using Dsh.Schema;
using Dsh.Session;

/// <summary>部署级的沙箱默认值（上游 <c>Config</c>）。</summary>
/// <param name="Mode">会话起步时的文件沙箱模式；缺省 <c>read-only</c>。</param>
/// <param name="WorkspaceRoot">
/// 无代理调用与会话没有 <c>cwd</c> 时用的绝对后备根；<see langword="null"/> 表示
/// "取进程当前目录"（在服务构造函数里解析成绝对路径）。
/// </param>
/// <remarks>
/// <para>
/// <b>缺省是 <c>read-only</c>，不是 <c>workspace-write</c>。</b> 上游注释写明这是 fail-safe
/// 的选择："a deployment that wants a workspace-writable agent opts in explicitly"。
/// 把缺省写成可写会让"配置文件里忘了这一项"变成一次静默的越权。
/// </para>
/// <para>
/// <b><c>workspaceRoot</c> 刻意没有 schema 缺省值。</b> 上游注释："process.cwd() is resolved in
/// the constructor so the stored root is always absolute regardless of how it was supplied"——
/// schema 那一层给不出 <see cref="Environment.CurrentDirectory"/>（它要在**加载那一刻**取值），
/// 而一个写死在 schema 里的缺省值会在长时间运行的进程里过期。
/// </para>
/// <para>
/// <b>运行器的选择不在这里。</b> 上游原话："The runner choice is NOT here (it is the
/// <c>ctx.sandbox</c> provider's config), nor is any per-family knob: this is the one shared policy home."
/// </para>
/// </remarks>
public sealed record SandboxPolicyConfig(SandboxMode Mode, string? WorkspaceRoot)
{
    /// <summary>部署默认模式（上游 <c>mode</c> 的 <c>.default('read-only')</c>）。</summary>
    public const SandboxMode DefaultMode = SandboxMode.ReadOnly;

    /// <summary>一份"什么都没写"的配置：只读 ＋ 进程当前目录。</summary>
    public static readonly SandboxPolicyConfig Empty = new(DefaultMode, null);
}

/// <summary><see cref="SandboxPolicyConfig"/> 的 schema 与解析入口（上游 <c>static Config</c>）。</summary>
/// <remarks>
/// <para>
/// <b>逐字对应上游那条 schemastery 链：</b>
/// <c>mode: z.union(['read-only','workspace-write','danger-full-access'] as const).default('read-only')</c>、
/// <c>workspaceRoot: z.string()</c>（无缺省）。三个字面量是**成员**，不是正则——用一个
/// <c>Pattern</c> 也能拒掉 <c>yolo</c>，但那样"词表里有哪三个值"这件事就只存在于正则里，
/// 而它同时是落盘拼法、选项公告与事件载荷的同一个词表。
/// </para>
/// <para>
/// <b>这条 schema 同时挂在两个地方，这不是双闸门。</b> 一处是 <see cref="Plugin"/> 的
/// <c>config</c> 参数（内核在 <c>Fiber.ResolveConfig</c> 里跑它、失败抛
/// <c>ValidationException</c>），一处是 <see cref="Parse"/>（把规范化后的字典翻成记录）。
/// 前者管"能不能加载"，后者管"加载之后是什么形状"，删任一处都有判据红（判据分别落在
/// <c>RejectsAModeOutsideTheClosedVocabularyAtLoad</c> 与三条默认值/缺省判据上）。
/// </para>
/// </remarks>
public static class SandboxPolicyConfigSchema
{
    /// <summary>配置的 schema 声明（上游 <c>SandboxPolicyService.Config</c>）。</summary>
    public static readonly SchemaNode Node = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
    {
        ["mode"] = SchemaNode
            .Union(
                SchemaNode.Const(SandboxModes.ToWire(SandboxMode.ReadOnly)),
                SchemaNode.Const(SandboxModes.ToWire(SandboxMode.WorkspaceWrite)),
                SchemaNode.Const(SandboxModes.ToWire(SandboxMode.DangerFullAccess)))
            .Default(SandboxModes.ToWire(SandboxPolicyConfig.DefaultMode)),
        // 没有 .Default(...)：见 SandboxPolicyConfig 的注释。
        ["workspaceRoot"] = SchemaNode.String(),
    });

    /// <summary>把内核已规范化的配置翻成 <see cref="SandboxPolicyConfig"/>。</summary>
    /// <param name="raw">原始或已规范化的配置。</param>
    /// <returns>配置记录。</returns>
    /// <exception cref="InvalidOperationException">schema 拒绝了它，或词表里没有那个拼法。</exception>
    /// <remarks>
    /// <b>先自己校验一遍再翻译，而不是相信调用方已经校验过。</b> 内核确实会校验（
    /// <c>Fiber.ResolveConfig</c>），但这条入口也被判据与将来的加载器直接调用；两条路径上
    /// "谁先校验"不一样，而少校验一次的症状是"一个 <c>yolo</c> 静默落回只读"。
    /// </remarks>
    public static SandboxPolicyConfig Parse(object? raw)
    {
        var result = Node.Validate(raw);
        if (result.Issues is { Count: > 0 } issues)
        {
            throw new InvalidOperationException($"invalid config: {issues[0].Message}");
        }

        var data = (IDictionary<string, object?>)result.Value!;
        var wire = data.TryGetValue("mode", out var value) ? value as string : null;
        if (!SandboxModes.TryParse(wire, out var mode))
        {
            throw new InvalidOperationException($"invalid config: {wire ?? "mode"} is not a sandbox mode");
        }

        // 缺席的键不进结果（上游是 `undefined`，不是显式 null）：见 AgentLoopConfigSchema 的同一条注释。
        var root = data.TryGetValue("workspaceRoot", out var rootValue) ? rootValue as string : null;
        return new SandboxPolicyConfig(mode, root);
    }
}
