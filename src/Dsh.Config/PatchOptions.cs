namespace Dsh.Config;

using Dsh.Loader;

/// <summary>
/// 一条作用在配置行列表上的补丁（上游 <c>PatchOptions</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它有三种互斥的用法，靠哪个字段有值来区分</b>：
/// </para>
/// <list type="number">
/// <item><description><b>插到根</b>：<see cref="Insert"/> 有值、<see cref="Id"/> 为空 —— 新行追加到列表末尾；</description></item>
/// <item><description><b>插到某个组</b>：两者都有值 —— 目标行必须存在且是组；</description></item>
/// <item><description><b>改某一行</b>：<see cref="Insert"/> 为空 —— 按 <see cref="Id"/> 找到行，用 <see cref="Overrides"/> 覆盖字段。</description></item>
/// </list>
/// <para>
/// <b><see cref="Name"/> 只用于校验，从不写入。</b> 这不是笔误：上游把它和 <c>id</c>、<c>insert</c>
/// 一起从补丁里解构出去，剩下的才是"要覆盖的字段"。它的作用是<b>防止打错地方</b>——
/// 一份跨多个产品线共用的补丁文件，按 id 打补丁时如果那一行的插件名对不上，
/// 说明这个 id 在另一棵树里指的是别的东西，此时静默覆盖会把配置改坏。
/// 名字对不上就跳过并告警，比"改完才发现"便宜得多。
/// </para>
/// <para>
/// <b><see cref="Overrides"/> 里的 <see cref="EntryOptionsPatch.Id"/> 与
/// <see cref="EntryOptionsPatch.Name"/> 不生效。</b> 类型上留了这两个字段是因为复用
/// <see cref="EntryOptionsPatch"/> 比另立一个只有七分像的类型更省；语义上它们无效，
/// 因为 id 是"往哪打"（<see cref="Id"/>）、name 是"打的准不准"（<see cref="Name"/>），
/// 两件事都已经各有归属。改 id 的补丁会让后续补丁找不到目标，所以上游也显式跳过了它。
/// </para>
/// <para>
/// <b>未知键在 C# 里没有去处（<c>C061</c>）。</b> 上游的 <c>PatchOptions</c> 允许任意键
/// （<c>[key: string]: any</c>），覆盖时直接 <c>target[key] = value</c>。本仓的
/// <see cref="EntryOptions"/> 是名义类型、字段固定，写不进去的键只能丢弃。
/// 丢弃是安全的：那些键在上游也不会被任何消费者读到——它们唯一的下场是随写回进文件，
/// 而本仓的写回只写 <see cref="EntryOptions.ToOrderedPairs"/> 认得的键。
/// 也就是说两条路都到不了"插件拿到它"，区别只是文件里留不留垃圾。
/// </para>
/// </remarks>
public sealed record PatchOptions
{
    /// <summary>目标行的 id；插到根时为空。</summary>
    public string? Id { get; init; }

    /// <summary>要插入的行；为空表示这是一条"覆盖字段"的补丁。</summary>
    public IReadOnlyList<EntryOptions>? Insert { get; init; }

    /// <summary>期望目标行的插件名；非空时与目标不符就跳过这条补丁。</summary>
    public string? Name { get; init; }

    /// <summary>要覆盖到目标行上的字段；每项三态（没提到 / 覆盖 / 清空）。</summary>
    public EntryOptionsPatch Overrides { get; init; } = new();
}

/// <summary>补丁被跳过时的原因。</summary>
/// <remarks>
/// <b>跳过不等于失败。</b> 一份补丁文件可能被多棵树共用（不同产品线、不同 profile），
/// 里面总有几条在这棵树上没有对应行——那是正常情形，不是配置错误。
/// 所以这些是告警而不是异常：打错字要能看见，但不该让整个加载失败。
/// </remarks>
public enum PatchWarningKind
{
    /// <summary>插入补丁指向的 id 在树里不存在。</summary>
    InsertTargetMissing,

    /// <summary>插入补丁指向的行存在，但它不是组。</summary>
    InsertTargetNotGroup,

    /// <summary>覆盖补丁缺 <c>id</c>，无法确定打在哪。</summary>
    MissingId,

    /// <summary>覆盖补丁指向的 id 在树里不存在。</summary>
    OverrideTargetMissing,

    /// <summary>目标行存在，但插件名与补丁声明的对不上。</summary>
    NameMismatch,
}

/// <summary>一次补丁跳过的诊断。</summary>
/// <param name="Kind">原因。</param>
/// <param name="Id">涉及的 id。</param>
/// <param name="ExpectedName">补丁声明的插件名（仅 <see cref="PatchWarningKind.NameMismatch"/>）。</param>
/// <param name="ActualName">目标行实际的插件名（仅 <see cref="PatchWarningKind.NameMismatch"/>）。</param>
public sealed record PatchWarning(
    PatchWarningKind Kind,
    string? Id,
    string? ExpectedName = null,
    string? ActualName = null)
{
    /// <summary>渲染成一行给人看的文本（与上游的 printf 模板同形，去掉着色占位符）。</summary>
    /// <returns>诊断文本。</returns>
    public override string ToString() => Kind switch
    {
        PatchWarningKind.InsertTargetMissing => $"patch insert: entry {Id} not found",
        PatchWarningKind.InsertTargetNotGroup => $"patch insert: entry {Id} is not a group",
        PatchWarningKind.MissingId => "patch: id is required for non-insert patches",
        PatchWarningKind.OverrideTargetMissing => $"patch: entry {Id} not found",
        PatchWarningKind.NameMismatch =>
            $"patch: name mismatch for {Id} (expected {ExpectedName}, got {ActualName}), skipping",
        _ => Kind.ToString(),
    };
}
