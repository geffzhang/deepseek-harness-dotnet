namespace Dsh.Architecture.Tests;

using System.Reflection;

using Dsh.Tools;

/// <summary>
/// 钉住 `run_code` 桥的四件接缝**只对本程序集开**：它们是 <c>internal</c>，不是公开面。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这条护栏存在。</b> 上游用 <c>TOOL_RUNTIME_SCHEDULER</c>（一个 <c>unique symbol</c>）
/// 把 <c>prepare</c>／<c>dispatch</c>／<c>finalize</c>／<c>finish</c> 只交给同包的 `ptc.ts`，
/// 并在注释里写死了它的身份：「Symbol-keyed scheduler view … Ordinary callers use
/// <c>ToolRuntime.execute</c>；this is **not** a plugin extension point」。本仓的
/// <c>private</c> 是 per-class 不是 per-assembly（§208），所以这条边只能显式 <c>internal</c>
/// ——而 <c>internal</c> 一旦被人改成 <c>public</c>，编译、单测、变异**全都不会红**：
/// 判据照样调得动它，只是从此多了一套公开的分段执行 API，别人可以绕过
/// <see cref="ToolRuntime.ExecuteAsync"/> 的单次语义自己拼管线。
/// </para>
/// <para>
/// <b>判据读的是元数据，不是源码文本。</b> 源码里写 <c>internal</c> 而被 <c>InternalsVisibleTo</c>
/// 放行的情形，在元数据上依旧是 <c>IsAssembly</c>；而"文档注释里写着 internal"这种假绿
/// 在元数据上没有任何痕迹。同 <see cref="UnionShapeTests"/> 的理由：文本匹配会被注释骗。
/// </para>
/// <para>
/// <b>两个方向都钉。</b> 只钉"这四个是 internal" ⇒ 有人把第五个也加成 internal 分片，
/// 没有判据会问一句"凭什么"；只钉"没有多出来的" ⇒ 有人把它们改成 public 照样全绿。
/// 于是：清单恰好相等 ＋ 清单里每一个都是 <c>IsAssembly</c>。
/// </para>
/// </remarks>
public sealed class ToolSeamVisibilityTests
{
    /// <summary>今天开给桥的分片（方法名；全部在 <see cref="ToolRuntime"/> 上）。</summary>
    /// <remarks>
    /// <para>
    /// <b>七条，而且一条都不许多。</b> 上游那个接口正好四个方法（<c>prepare</c> / <c>dispatch</c> /
    /// <c>finalize</c> / <c>finish</c>），第五个（<c>shapeDispatchLog</c>）在它那里是 <c>private</c>，
    /// 只经 <c>createRunCodeTool(..., { shapeDispatchLog })</c> 交出去——本仓没有"按能力交闭包"的
    /// 形状，于是它也只能是同一层的一个 <c>internal</c> 门面；cwd 那条闭包
    /// （<c>resolveWorkingDirectory</c>）同理。
    /// </para>
    /// <para>
    /// <b>第七条（§230 加的 <c>RetainEnvironment</c>）也是同一族的"按能力交闭包"。</b>
    /// 上游在 <c>ptc.ts:711</c> 直接写 <c>agent.ctx.effect(() =&gt; () =&gt; runtime.release(agent))</c>：
    /// 同包、同一个对象，不需要门面。本仓的代理是裸作用域键、`Dsh.Tools` 又不引 `Dsh.Agent`，
    /// 那一挂要过 <see cref="IPtcStateOwnerSeam"/>——而**谁知道"该登记了"**只有桥知道
    /// （它在 `runtime.run` 之前），于是必须有这一条 internal 入口。
    /// </para>
    /// </remarks>
    private static readonly string[] Facades =
    [
        "DispatchStagedAsync",
        "FinalizeStagedAsync",
        "FinishStaged",
        "PrepareStagedAsync",
        "ResolveWorkingDirectoryAsync",
        "RetainEnvironment",
        "ShapeDispatchLogAsync",
    ];

    /// <summary>只有这七条是 <c>internal</c>，其余公开面不变。</summary>
    [Fact]
    public void TheStagedFacadesAreInternalAndTheListIsExactlyWhatItSays()
    {
        var runtime = typeof(ToolRuntime);
        var internals = runtime
            .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(static method => method.IsAssembly)
            .Select(static method => method.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(internals);
        Assert.Equal(Facades.OrderBy(static name => name, StringComparer.Ordinal), internals);

        foreach (var name in Facades)
        {
            var method = runtime.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new InvalidOperationException($"missing seam: {name}");

            Assert.True(method.IsAssembly, $"{name} 是开给桥的分片，必须恰好 internal —— 实际是 {method.Attributes}");
            Assert.False(method.IsPublic, $"{name} 不是公开面（上游写着 this is not a plugin extension point）");
        }
    }

    /// <summary>两个形状类型同样只在程序集内可见。</summary>
    [Fact]
    public void TheStagedStepTypesAreNotPublic()
    {
        var assembly = typeof(ToolRuntime).Assembly;
        foreach (var name in (string[])["Dsh.Tools.StagedStep", "Dsh.Tools.ToolStage"])
        {
            var type = assembly.GetType(name, throwOnError: false)
                ?? throw new InvalidOperationException($"missing seam type: {name}");

            Assert.True(type.IsNotPublic, $"{name} 是桥的内部形状，不该是公开面");
            Assert.False(type.IsVisible);
        }
    }
}
