namespace Dsh.Cli;

/// <summary>profile 替换流程里那一处"改名"接缝；测试换掉它才能构造中途失败。</summary>
/// <remarks>
/// <para>
/// <b>上游为什么能不给接缝。</b> <c>profile-initialization.spec.ts</c> 用
/// <c>vi.mock('node:fs')</c> 把 <c>renameSync</c> 整个换掉，靠"下一次调用返回什么"决定
/// 第一次改名与第二次改名各自成功还是失败。C# 没有"换掉 <c>Directory.Move</c>"这回事，
/// 所以把那一处调用做成可变静态面。
/// </para>
/// <para>
/// <b>语义逐字照抄上游 mock 的形状：</b> 委托返回 <see langword="true"/> 表示
/// "这次改名我处理了"，于是真改名**不发生**；返回 <see langword="false"/> 表示
/// "不归我管"，真改名照跑。委托自己抛异常就是"改名失败"，异常原样上抛——
/// 上游那条 <c>rejects a case variant</c> 之外的三条失败用例全靠这个。
/// </para>
/// <para>
/// <b>默认值必须是 <see langword="null"/>。</b> 上游默认没有 hook（<c>renameHook.current</c>
/// 是 <c>undefined</c>），真改名照跑；把默认值写成"总是返回 true"会让产品在测试之外
/// 静默地什么都不搬——那是这一层最坏的失效方式（还是绿的）。
/// </para>
/// <para>
/// <b>用完必须 <see cref="Reset"/>。</b> 静态面不会自己复原；漏了会让**别的**用例
/// 拿到上一个用例留下的 hook，症状是"某些用例莫名地报改名失败"。
/// </para>
/// </remarks>
public static class ProfileBootInternals
{
    /// <summary>目录改名接缝：返回 <see langword="true"/> 表示已由 hook 处理，真改名跳过。</summary>
    public static Func<string, string, bool>? RenameDirectory { get; set; }

    /// <summary>还原到默认（无 hook，真改名照跑）。</summary>
    public static void Reset() => RenameDirectory = null;
}
