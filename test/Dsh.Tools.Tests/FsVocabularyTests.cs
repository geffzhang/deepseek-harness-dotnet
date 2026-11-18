namespace Dsh.Tools.Tests;

using Dsh.Ai;

/// <summary>
/// <c>fs</c> 词汇层：两个品牌与带码错误（上游
/// <c>packages/fs/fs/src/types.ts</c>；判据 <c>tests/service.spec.ts</c> 的后 3 条纯函数档）。
/// </summary>
/// <remarks>
/// <b>⚠️ 本片只落 3 条一对一 ＋ 补充档。</b> 同文件前 10 条依赖 <c>Context</c> ＋
/// <c>FileSystem</c> 服务本体（注册／重复服务／dispose／十余个 provider 原语）⇒ 留后，
/// 本片**不声明它们的后果**。
/// </remarks>
public sealed class FsVocabularyTests
{
    /// <summary>一比一 <c>:187</c>：两个品牌在运行时是恒等转换（品牌只在编译期起作用）。</summary>
    [Fact]
    public void BrandsAStringAtCompileTimeOnly()
    {
        Assert.Equal("k", FsVocabulary.TargetKey("k").Value);
        Assert.Equal("v", FsVocabulary.Version("v").Value);
    }

    /// <summary>一比一 <c>:194</c>：带稳定 code 与 <c>FsError</c> 名字，且仍是 <see cref="Exception"/>。</summary>
    [Fact]
    public void CarriesAStableCodeAndFsErrorName()
    {
        var error = new FsError("nope", "FS_NOT_FOUND");

        Assert.Equal("FS_NOT_FOUND", error.Code);
        Assert.Equal("FsError", error.Name);
        Assert.IsAssignableFrom<Exception>(error);
    }

    /// <summary>一比一 <c>:201</c>：通过形参链住底层原因。</summary>
    [Fact]
    public void ChainsAnUnderlyingCause()
    {
        var root = new InvalidOperationException("EACCES");
        var error = new FsError("cannot read", "FS_ABORTED", root);

        Assert.Same(root, error.InnerException);
        Assert.Equal("FS_ABORTED", error.Code);
    }

    /// <summary>
    /// 甲：品牌**不做校验**——空串、相对路径、URI 形状都原样通过。
    /// </summary>
    /// <remarks>
    /// <b>这是上游注释点明、判据没钉的一条。</b> 「消费者不得解析它、也不得假定它是本地绝对路径」
    /// 是因为远端后端可能用工作区 URI 或文件 id。一旦有人给品牌加上「必须是绝对路径」之类的校验，
    /// 远端后端就会凭空多出一条上游没有的失败路径。
    /// </remarks>
    [Fact]
    public void BrandsPerformNoValidation()
    {
        foreach (var raw in new[] { string.Empty, "relative/path", "file:///x", "workspace:abc", "  ", "\n" })
        {
            Assert.Equal(raw, FsVocabulary.TargetKey(raw).Value);
            Assert.Equal(raw, FsVocabulary.Version(raw).Value);
        }
    }

    /// <summary>
    /// 乙：两个品牌是**不同的类型**——把版本当键传编译不过（品牌的存在理由）。
    /// </summary>
    /// <remarks>
    /// 上游靠 TS 的名义品牌做到这一点；本仓靠两个不同的 <c>readonly struct</c>。
    /// 这条判据用「同名不同型」的值相等来钉：键与版本即使字符串相同也不互相赋值，
    /// 而它们各自与自己相等。
    /// </remarks>
    [Fact]
    public void TheTwoBrandsAreDistinctTypesThatStillCompareByValue()
    {
        var key = FsVocabulary.TargetKey("same");
        var version = FsVocabulary.Version("same");

        Assert.Equal(key, FsVocabulary.TargetKey("same"));
        Assert.Equal(version, FsVocabulary.Version("same"));
        Assert.NotEqual<object>(key, version);

        // 运行时身份相同（上游 `toBe('k')` 的等价物），但类型不同。
        Assert.Equal("same", key.Value);
        Assert.Equal("same", version.Value);
    }

    /// <summary>
    /// 丙：<c>FsError</c> 的 <c>Name</c> 是**自己的名字**，不是父类的。
    /// </summary>
    /// <remarks>
    /// 上游 <c>name = new.target.name</c> 的效果：子类不覆盖时报告**自己的**类名。
    /// <see cref="HarnessError.Name"/> 取运行时类型名，所以这里要确认它没有退化成 <c>HarnessError</c>。
    /// 一个靠「解析 message」路由的消费者会因此拿错分类——这正是上游强调
    /// 「route on code, never by parsing message」的原因。
    /// </remarks>
    [Fact]
    public void TheErrorReportsItsOwnNameNotTheParentName()
    {
        var error = new FsError("boom", "FS_TOO_LARGE");

        Assert.Equal("FsError", error.Name);
        Assert.NotEqual("HarnessError", error.Name);

        // 父类那一层仍然是 HarnessError（isInstanceOf 的等价物）。
        Assert.IsAssignableFrom<HarnessError>(error);

        // 不传 cause 时 InnerException 为 null（上游 options 可省）。
        Assert.Null(error.InnerException);
    }
}
