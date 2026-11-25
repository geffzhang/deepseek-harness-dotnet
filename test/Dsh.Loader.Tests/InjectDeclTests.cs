namespace Dsh.Loader.Tests;

using Dsh.Loader;

/// <summary>
/// <see cref="InjectDecl"/> 的行为测试（上游 <c>Inject = (keyof M)[] | { [K in keyof M]?: M[K] }</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有这个类型的 spec</b>——它是 TS 的类型别名，运行时只有
/// <c>Inject.resolve</c>（`vendor/cordis/src/registry.ts:62-95`）那一个函数有行为。
/// 所以本文件的判据围着那个函数的三条规则展开，外加本仓特有的两条
/// （写回保原形、深拷脱钩）。
/// </para>
/// <para>
/// <b>为什么值得单独一片。</b> 这个字段的双形态不是一个"顺手支持一下"的小功能：
/// 上游每一个 bundle 都能用它，而本仓原先只认映射 ⇒ 数组形态在解析期就炸，
/// 炸掉的是**整个 bundle**（`LoadProfileDirectory` 把异常收进 `skippedBundles`）。
/// 上游的 `dsh-headless` 正是这么写的，于是 `--dump-config` 少 74 行、且**没有任何报错**
/// ——只有一行容易看漏的 stderr。
/// </para>
/// </remarks>
public sealed class InjectDeclTests
{
    /// <summary>数组形态归一化成"每个名字 → <see langword="null"/>"。</summary>
    /// <remarks>
    /// 上游：<c>if (Array.isArray(inject)) { for (const name of inject) result[name] = null }</c>。
    /// <b>那个 <c>null</c> 不是"没有值"，是"要这个服务、不要拦截配置"</b>——
    /// 映射形态里写成 <c>svc: null</c> 是同一件事的另一种写法。
    /// 判据用两条断言分别钉住"键对"与"值全是 null"：只钉键的话，
    /// 一个把值写成 <c>true</c> 的实现会漏过去，而那会让 `<c>intercept</c>` 那侧的解释跑偏。
    /// </remarks>
    [Fact]
    public void NamesFormResolvesEveryNameToNull()
    {
        var resolved = InjectDecl.OfNames(["alpha", "beta"]).Resolve();

        Assert.Equal(["alpha", "beta"], resolved.Keys.ToArray());
        Assert.All(resolved.Values, value => Assert.Null(value));
    }

    /// <summary>映射形态原样带过（含显式的 <see langword="null"/>）。</summary>
    /// <remarks>
    /// 上游：<c>result[name] = inject[name] ?? null</c>。C# 的字典装不下 <c>undefined</c>，
    /// 所以 <c>?? null</c> 那半在类型上自然成立——但**仍要有一条判据**：
    /// 一个在映射分支里漏掉循环的实现会返回空映射，而"空映射"与"没有声明"
    /// 在 <see cref="InjectDecl.Resolve"/> 的返回值上长得一样。
    /// </remarks>
    [Fact]
    public void MapFormResolvesToItself()
    {
        var config = new Dictionary<string, object?>(StringComparer.Ordinal) { ["k"] = 1L };
        var declared = InjectDecl.OfMap(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["alpha"] = null,
            ["beta"] = config,
        });

        var resolved = declared.Resolve();

        Assert.Equal(2, resolved.Count);
        Assert.Null(resolved["alpha"]);
        Assert.Same(config, resolved["beta"]);
    }

    /// <summary>没有声明 ⇒ 空映射，不是 <see langword="null"/>。</summary>
    /// <remarks>
    /// <b>这条守的是"调用方不用判空"。</b> 上游 <c>Inject.resolve(null)</c> 也返回空映射
    /// （<c>if (!inject) return result</c>，而 <c>result</c> 是刚建的空对象）。
    /// 若本仓返回 <see langword="null"/>，每个调用点都得加一层判断——
    /// 而漏加的那一处会在 `Loader` 的 `internal/plugin` 处理里抛 NRE，
    /// 那是个只在特定配置形状下才出现的崩。
    /// </remarks>
    [Fact]
    public void AbsentResolvesToAnEmptyMapRatherThanNull()
    {
        var resolved = InjectDecl.Absent.Resolve();

        Assert.NotNull(resolved);
        Assert.Empty(resolved);
        Assert.Equal(InjectDecl.Form.Absent, InjectDecl.Absent.Kind);
    }

    /// <summary>写回还原作者写的那个形态：数组仍然是数组，映射仍然是映射。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是本类型存在的全部理由。</b> 上游 `--dump-config` 对
    /// <c>inject: [headlessStartup]</c> 写回的是
    /// <code>
    ///   inject:
    ///     - headlessStartup
    /// </code>
    /// 而不是 <c>headlessStartup: null</c>。只在解析点归一化、丢掉原形的实现，
    /// dump 输出会与上游字节不同——而 dump 的用途就是给人看、与上游比对。
    /// </para>
    /// <para>
    /// <b>判据分辨的是"数组还是列表"这个类型</b>，不是"内容对不对"：
    /// 内容两形态归一化后本来就相同，所以断言必须是**写回值的运行时类型**。
    /// </para>
    /// </remarks>
    [Fact]
    public void WriteBackKeepsTheShapeTheAuthorUsed()
    {
        var names = InjectDecl.OfNames(["alpha"]);
        var map = InjectDecl.OfMap(new Dictionary<string, object?>(StringComparer.Ordinal) { ["alpha"] = null });

        // 数组形态写回一个列表，映射形态写回一个映射。
        Assert.IsAssignableFrom<IReadOnlyList<string>>(names.WriteBack());
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(map.WriteBack());
        Assert.Null(InjectDecl.Absent.WriteBack());
    }

    /// <summary>两形态归一化后等价时，<see cref="InjectDecl.SameAs"/> 说相等。</summary>
    /// <remarks>
    /// <b>不能用 <c>==</c>。</b> 本类型是 <c>record struct</c>，编译器生成的相等比较的是
    /// <see cref="IReadOnlyList{T}"/>／<see cref="IReadOnlyDictionary{TKey,TValue}"/> 字段的
    /// <b>引用</b>——两份内容相同的声明会判不相等，而两份"引用同一个字典"的不同形态会判相等。
    /// 两个方向都错。所以显式给一个 <see cref="InjectDecl.SameAs"/>，
    /// 并在判据里同时钉住这两件事。
    /// </remarks>
    [Fact]
    public void SameAsComparesResolvedContentNotReferences()
    {
        var left = InjectDecl.OfNames(["alpha", "beta"]);
        var right = InjectDecl.OfMap(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["beta"] = null,
            ["alpha"] = null,
        });

        Assert.True(left.SameAs(right));

        // 内容不同 ⇒ 不等。
        Assert.False(left.SameAs(InjectDecl.OfNames(["alpha"])));
        Assert.False(left.SameAs(InjectDecl.Absent));

        // ⚠️ `==` 对这两份**内容相同**的声明给 false（引用不同）——这不是 bug，
        // 是 `record struct` 对集合字段的既定行为。判据钉住它，防止有人误用 `==`。
        Assert.False(left == right);
    }

    /// <summary>深拷脱钩：改副本不影响原件。</summary>
    /// <remarks>
    /// <para>
    /// <b>值类型只保证"引用被复制"。</b> <see cref="InjectDecl"/> 是 <c>record struct</c>，
    /// 但内部的列表与字典仍是共享引用。`ProfileContext` 的 <c>Detach*</c> 系列要的是
    /// "改了副本不影响原件"，所以需要显式深拷一层。
    /// </para>
    /// <para>
    /// <b>判据必须改到内部容器</b>，不能只断言"两个变量不相等"——
    /// 后者对值类型恒成立，是必然成立的性质（§585 第二型）。
    /// </para>
    /// </remarks>
    [Fact]
    public void DetachCopiesTheInnerContainers()
    {
        var original = InjectDecl.OfMap(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["alpha"] = null,
        });
        var copy = original.Detach();

        // 拷出来的内容一样。
        Assert.True(original.SameAs(copy));

        // ⚠️ 但**内部容器不是同一个**：改 copy 的原件不受影响。
        // 若 `Detach` 只是 `return this`，下面这条会红——因为它改的是共享的那个字典。
        Assert.NotSame(original.Map, copy.Map);
    }
}
