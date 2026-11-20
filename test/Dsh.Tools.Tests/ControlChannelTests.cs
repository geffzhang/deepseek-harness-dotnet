using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="ControlChannel"/> 的判据（上游 <c>subprocess/tests/control.spec.ts</c> 的两条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>零 socket、零真环境。</b> 上游那两条用 <c>vi.mock('node:net')</c> 拦 <c>Socket</c> 构造、
/// 用 <c>vi.stubEnv</c> 改环境。C# 没有模块导出替换面，但这里要判的东西本来就与 socket 无关——
/// **标记怎么被消费、合法值是什么、能开几次**。所以打开动作做成 <c>Func&lt;int, T&gt;</c>，
/// 判据传一个记录调用的假动作即可。
/// </para>
/// <para>
/// <b>⚠️ 上游那条 <c>expect(socket).toHaveBeenCalledExactlyOnceWith({ fd: 7, … })</c> 的等价物</b>
/// 是「打开动作收到 <see cref="ControlChannel.FileDescriptor"/>」——参数 <c>7</c> 是契约，不是巧合：
/// 0／1／2 是三件套、3 是 IPC、4–6 是目标流，7 是唯一剩下的。
/// </para>
/// </remarks>
public sealed class ControlChannelTests
{
    private static Dictionary<string, string?> Environment(params (string Key, string? Value)[] entries)
    {
        var d = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) d[key] = value;
        return d;
    }

    // ── 正常路径 ───────────────────────────────────────────────────────

    /// <summary>上游：consumes the provider marker and opens a duplex descriptor before allowing another open。</summary>
    [Fact]
    public void TheMarkerIsConsumedAndTheChannelOpensOnDescriptorSeven()
    {
        var environment = Environment((ControlChannel.MarkerVariable, "pipe"));
        var opened = new List<int>();

        var handle = ControlChannel.Open(environment, descriptor =>
        {
            opened.Add(descriptor);
            return "channel";
        });

        Assert.Equal("channel", handle);
        Assert.Equal([ControlChannel.FileDescriptor], opened);
        Assert.Equal(7, ControlChannel.FileDescriptor);
        // 标记被删掉。
        Assert.False(environment.ContainsKey(ControlChannel.MarkerVariable));
    }

    /// <summary>上游：<c>expect(() =&gt; openInheritedControlChannel()).toThrow('not inherited')</c>。</summary>
    [Fact]
    public void ASecondOpenFailsBecauseTheMarkerIsGone()
    {
        var environment = Environment((ControlChannel.MarkerVariable, "pipe"));
        var opens = 0;

        _ = ControlChannel.Open(environment, _ => ++opens);

        var failure = Assert.Throws<ArgumentException>(() =>
            ControlChannel.Open(environment, _ => ++opens));

        Assert.Contains("not inherited", failure.Message, StringComparison.Ordinal);
        // 第二次**不得**再调打开动作——否则会拿到两条指向同一 fd 的流。
        Assert.Equal(1, opens);
    }

    // ── 非法标记 ───────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("")]
    [InlineData("PIPE")]
    [InlineData("true")]
    [InlineData("pipe ")]
    public void AnAbsentOrInvalidMarkerIsRejectedWithoutOpening(string? marker)
    {
        var environment = marker is null
            ? Environment()
            : Environment((ControlChannel.MarkerVariable, marker));
        var opened = false;

        var failure = Assert.Throws<ArgumentException>(() =>
            ControlChannel.Open(environment, _ =>
            {
                opened = true;
                return 0;
            }));

        Assert.Contains("not inherited", failure.Message, StringComparison.Ordinal);
        Assert.False(opened, "非法标记不得调打开动作");
        // ⚠️ **非法标记也要被删掉**（上游「先删再校验」的顺序）——留着会被目标进程继承。
        Assert.False(environment.ContainsKey(ControlChannel.MarkerVariable));
    }

    /// <summary>
    /// 「先删再校验」这条顺序的**独立可观察后果**：非法标记之后，环境里不能再有它。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条单独拎出来判。</b> 上面那条 Theory 每个用例都断言了「标记被删」，但它与
    /// 「拒绝」捆在一起；一个「先校验、失败就 return（不删）」的实现会让上面每一条都绿——
    /// 因为拒绝照样发生。所以这里**只**判「删了没有」：放一个非法标记、忽略异常、检查环境。
    /// </remarks>
    [Fact]
    public void AnIllegalMarkerIsRemovedEvenThoughTheOpenIsRejected()
    {
        var environment = Environment((ControlChannel.MarkerVariable, "invalid"));

        _ = Assert.Throws<ArgumentException>(() => ControlChannel.Open(environment, _ => 0));

        Assert.Empty(environment);
    }

    // ── 边界 ───────────────────────────────────────────────────────────

    [Fact]
    public void OpenRejectsNullArguments()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ControlChannel.Open<int>(null!, _ => 0));
        Assert.Throws<ArgumentNullException>(() =>
            ControlChannel.Open<int>(Environment(), null!));
    }

    /// <summary>标记之外的环境项不受影响。</summary>
    [Fact]
    public void OtherEnvironmentEntriesAreUntouched()
    {
        var environment = Environment(
            (ControlChannel.MarkerVariable, "pipe"),
            ("HOME", "/home"),
            ("PATH", "/bin"));

        _ = ControlChannel.Open(environment, _ => 0);

        Assert.Equal("/home", environment["HOME"]);
        Assert.Equal("/bin", environment["PATH"]);
        Assert.Equal(2, environment.Count);
    }
}
