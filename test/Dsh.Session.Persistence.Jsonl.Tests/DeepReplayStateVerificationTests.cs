namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Globalization;

using Dsh.Session.Format;

/// <summary>
/// §362 / <c>C334</c>：校验期深比较没有 64 层上限（上游 <c>deepEqualJson</c> 不设限）。
/// </summary>
/// <remarks>
/// <para>
/// <b>探针先行，旧判断被证伪。</b> <c>C334</c> 原写「三处调用点的输入形状有界，
/// 构造不出 64 层以上的用例」；实测 <c>ModelMessageSource.ReplayState</c> 是
/// <c>object?</c>，<c>replayState.response</c> 可以是一棵任意深的 JSON 树。
/// 从 <see cref="JsonlGeneration.VerifyJsonlCurrentGenerationAsync"/> 真入口喂一棵
/// 70 层的树，旧版递归比较在 <c>depth &gt; 64</c> 判「不一致」⇒ 报
/// "replay state disagrees"；两边明明逐字相等。
/// </para>
/// <para>
/// <b>三条按观察面拆开。</b> T1 只钉「超过旧上限的相等树要通过」、
/// T2 只钉「极深的差异仍被抓出来」（挡「一律返回真」）、
/// T3 只钉「256 层（旧上限的 4 倍）不触发上限」。每条配正对照，
/// 既有 <see cref="JsonlGenerationVerificationTests.KeepsCompleteAssistantStreamChecksInCurrentGenerationVerification"/>
/// 的浅值三支未改。
/// </para>
/// <para>
/// ⚠️ **§363 按实测更正**：下面 T2／T3 里「解码器 `SessionJsonRead.ToClr` 仍是递归、
/// 5,000 层会栈溢出」的措辞是 §362 时点状态；§363 已把读一侧改成显式栈，
/// 5,000 层现在能走完整条真入口（见新增的 T4）。旧措辞保留作历史，
/// 不再作为余账依据（按 §337 只加时效标注、不改写历史措辞）。
/// </para>
/// </remarks>
public sealed class DeepReplayStateVerificationTests
{
    private const int V = GenerationText.CurrentVersion;

    /// <summary>超过旧 64 层上限的相等重放状态必须通过隔离校验。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task ADeepReplayStateIsComparedPastSixtyFourLevels()
    {
        // 70 层 > 旧上限 64：两边逐字相等，旧版会误报 "replay state disagrees"。
        Assert.True((await VerifyAsync(70, 7, 7)).Bytes > 0);

        // 正对照：浅树照样通过（不是把校验整条废掉）。
        Assert.True((await VerifyAsync(2, 7, 7)).Bytes > 0);
    }

    /// <summary>只有最深一片叶子不同时，极深的两棵树仍必须判不一致。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 只判「相等树通过」时，"永远返回 true" 也全绿；这一支专挡它。
    /// 叶子用数值（7 / 8）而不是布尔，顺带钉住数值按数值比、不是按引用比。
    /// </remarks>
    [Fact]
    public async Task ADeepReplayStateThatDiffersOnlyAtItsLeafIsStillRejected()
    {
        await DisagreeAsync(70, 7, 8);

        // 256 层（旧上限的 4 倍）也要一路走到叶子：中途放弃、或只比前 64 层都会绿得有理。
        // ⚠️ 不取 5,000：解码器 `SessionJsonRead.ToClr` 自己仍是递归的，
        // 那个深度会先栈溢出（进程级，不可捕获）——那是另一条余账，不是本片要判的比较器。
        await DisagreeAsync(256, 7, 8);

        // 正对照：浅树叶子相等就放行（刻意不取 70，免得与 T1 的观察面重叠）。
        Assert.True((await VerifyAsync(2, 7, 7)).Bytes > 0);
    }

    /// <summary>256 层相等树既不触发上限、也不递归打穿栈。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 4 倍于旧上限；再深会撞上解码器自己的递归（见 T2 的注记），与本比较器无关。
    /// </remarks>
    [Fact]
    public async Task ATwoHundredFiftySixLevelReplayStateComparesWithoutADepthLimit()
    {
        var verified = await VerifyAsync(256, 7, 7);

        Assert.True(verified.Bytes > 0);
        // 这棵树真的有 256 层（不是被夹具悄悄压平成一个标量）：
        // 两侧各 256 个 `{"n":`，光这一层就有两千余字节。
        Assert.True(verified.Bytes > 256 * 8);
    }

    /// <summary>§363 / T4：5,000 层树经完整读路径（解码器 + 比较器）仍逐字自洽。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// <b>唯一同时压住两段的判据。</b> §362 时这个深度会先撞
    /// `SessionJsonRead.ToClr` 的递归栈溢出；§363 改成显式栈后，
    /// 相等树必须通过、只差最深数值叶子仍必须抛 "replay state disagrees"。
    /// 只判前半时「解码器把深层压平成 null」也全绿，所以后半不是可有可无的正对照。
    /// </remarks>
    [Fact]
    public async Task AFiveThousandLevelReplayStateSurvivesTheWholeReadPath()
    {
        Assert.True((await VerifyAsync(5_000, 7, 7)).Bytes > 0);
        await DisagreeAsync(5_000, 7, 8);

        // 正对照：浅树相等也通过，钉住不是「只对深树放行」。
        Assert.True((await VerifyAsync(2, 7, 7)).Bytes > 0);
    }

    private static async Task DisagreeAsync(int depth, long sourceLeaf, long streamLeaf)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => VerifyAsync(depth, sourceLeaf, streamLeaf));
        Assert.Contains("replay state disagrees", error.Message, StringComparison.Ordinal);
    }

    /// <summary>造一份当前世代：source 与内嵌流各带一棵指定深度的 replayState.response。</summary>
    private static async Task<JsonlVerifiedGeneration> VerifyAsync(int depth, long sourceLeaf, long streamLeaf)
    {
        var sourceReplay = "{\"response\":" + Nested(depth, sourceLeaf) + "}";
        var streamReplay = "{\"response\":" + Nested(depth, streamLeaf) + "}";
        var source = "{\"kind\":\"model\",\"provider\":\"mock\",\"model\":\"mock\","
            + "\"replayState\":" + sourceReplay + "}";
        var stream = "[{\"type\":\"text-chunks\",\"time0\":3,\"index\":0,\"dt\":[],\"texts\":[\"hello\"]},"
            + "{\"type\":\"chunk\",\"time\":4,\"chunk\":{\"type\":\"usage\",\"usage\":{\"inputTokens\":3,\"outputTokens\":2}}},"
            + "{\"type\":\"chunk\",\"time\":5,\"chunk\":{\"type\":\"finish\",\"reason\":{\"kind\":\"stop\"},"
            + "\"replayState\":" + streamReplay + "}}]";
        var data = "{\"turn\":1,\"step\":1,\"message\":{\"id\":\"assistant\",\"role\":\"assistant\","
            + "\"content\":[{\"type\":\"text\",\"text\":\"hello\"}],\"source\":" + source + "},"
            + "\"stream\":" + stream + ",\"usage\":{\"inputTokens\":3,\"outputTokens\":2}}";
        var events = new[]
        {
            """{"type":"turn/start","seq":0,"time":1,"data":{"turn":1}}""",
            """{"type":"step/start","seq":1,"time":2,"data":{"turn":1,"step":1}}""",
            $$"""{"type":"assistant/message","seq":2,"time":5,"surfaceOp":"append","data":{{data}}}""",
            """{"type":"step/end","seq":3,"time":6,"data":{"turn":1,"step":1}}""",
            """{"type":"turn/end","seq":4,"time":7,"data":{"turn":1,"reason":{"kind":"completed"}}}""",
        };

        using var root = GenerationTempRoot.Create();
        var path = GenerationText.GenerationPath(root.Path, V, JsonlCompression.None);
        await File.WriteAllTextAsync(path, GenerationText.Lines([GenerationText.Header(V), .. events]));

        return await JsonlGeneration.VerifyJsonlCurrentGenerationAsync(
            path, JsonlCompression.None, "generation-test", events.Length);
    }

    /// <summary>depth 层单键对象，最里层是一个数值叶子。</summary>
    private static string Nested(int depth, long leaf)
    {
        var text = leaf.ToString(CultureInfo.InvariantCulture);
        for (var index = 0; index < depth; index++)
        {
            text = "{\"n\":" + text + "}";
        }

        return text;
    }
}
