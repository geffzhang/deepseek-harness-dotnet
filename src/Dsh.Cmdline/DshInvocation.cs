namespace Dsh.Cmdline;

/// <summary>一次 <c>dsh</c> 调用被解析成的四种形态之一（上游 `DshInvocation` 的判别联合）。</summary>
/// <remarks>
/// <para>
/// <b>为什么是四种形态而不是一个带 <c>mode</c> 字符串的类。</b> 上游是 TS 的判别联合，
/// 每个分支带的字段不同（`dump-config` 有 <c>defaultOnly</c>、`profile` 有 <c>args</c>）。
/// 用一个类 + 可空字段表达，会让"这个模式下这个字段有没有意义"退化成注释，
/// 而消费方（启动器）必须自己记住哪个模式读哪些字段。
/// </para>
/// <para>
/// <b><c>fromDefaultProfile</c> 的缺席用 <see langword="null"/> 表达，不用空串。</b>
/// 上游该字段是 <c>string | undefined</c>；空串在上游是**可区分的非法值**
/// （`error: --from-default-profile needs a name`），在这里同样必须在到达本类型之前就被拒——
/// 所以本类型里 <see langword="null"/> 只表示"没给"，不表示"给了一个空的名字"。
/// </para>
/// <para>
/// <b>形态集合是封闭的：<c>union</c> 而不是 <c>abstract record</c>。</b> 这四个分支没有任何一个
/// 带成员或共享行为，本类型也从不被继承（真实需求里"再加一种调用"必须同一个 PR 里改启动器，
/// 那是修改而不是扩展）。换成联合之后，消费方少写一支就是编译错误（<c>CS8509</c>）。
/// 代价是它是值类型：<c>default</c> 的 <c>Value</c> 是 <see langword="null"/>，
/// <c>switch</c> 表达式要有 <c>null</c> 臂（写 <c>null</c>，别写 <c>_</c>）。
/// </para>
/// </remarks>
public union DshInvocation(
    DshInvocation.ProfileBoot,
    DshInvocation.ConfigDump,
    DshInvocation.ConfigSchemaDump,
    DshInvocation.PluginForward)
{
    /// <summary>启动一个具名 profile，并把剩余参数原样交给它的应用。</summary>
    /// <param name="Profile">要启动的 profile 名。</param>
    /// <param name="FromDefaultProfile">用随包模板替换该 profile 的模板名；省略表示不动它。</param>
    /// <param name="Patches">按 argv 顺序依次叠加的补丁文件路径。</param>
    /// <param name="Args">启动器选项之后的一切，原样。</param>
    public sealed record ProfileBoot(
        string Profile,
        string? FromDefaultProfile,
        IReadOnlyList<string> Patches,
        IReadOnlyList<string> Args);

    /// <summary>打印装配好的 profile 树并退出，不启动。</summary>
    /// <param name="Profile">要打印的 profile 名。</param>
    /// <param name="FromDefaultProfile">用随包模板替换该 profile 的模板名；省略表示不动它。</param>
    /// <param name="DefaultOnly">只打印 bundle 层，略过该 profile 的用户层与补丁。</param>
    /// <param name="Patches">按 argv 顺序依次叠加的补丁文件路径。</param>
    public sealed record ConfigDump(
        string Profile,
        string? FromDefaultProfile,
        bool DefaultOnly,
        IReadOnlyList<string> Patches);

    /// <summary>打印 profile 条目与补丁的 JSON Schema，不挂载。</summary>
    /// <param name="Profile">要打印的 profile 名。</param>
    /// <param name="FromDefaultProfile">用随包模板替换该 profile 的模板名；省略表示不动它。</param>
    /// <param name="Patches">按 argv 顺序依次叠加的补丁文件路径。</param>
    public sealed record ConfigSchemaDump(
        string Profile,
        string? FromDefaultProfile,
        IReadOnlyList<string> Patches);

    /// <summary>管理某个 profile 的插件依赖：把剩余参数原样转给 pnpm。</summary>
    /// <param name="Profile">要管理的 profile 名。</param>
    /// <param name="Args">转发给 pnpm 的参数，原样。</param>
    public sealed record PluginForward(string Profile, IReadOnlyList<string> Args);
}
