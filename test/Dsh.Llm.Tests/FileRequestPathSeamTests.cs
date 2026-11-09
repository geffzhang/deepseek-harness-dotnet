namespace Dsh.Llm.Tests;

using Dsh.Ai;

/// <summary>
/// 差异账 <c>C083</c> 的行为判据欠账：文件读路径解析未接，本仓当前组装体
/// **永远**走「没有可读路径」那一支。在 <c>LlmRuntime.FileRequestText</c> 与
/// <c>StreamAsync</c> 装配链两条真入口上逐格钉住，并把
/// 「只差一个 <c>resolvePath</c>」钉成可观察后果。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片（§198 第三十六次回头重判，差异账 <c>gap</c> 逐格复核第八片）。</b>
/// §318 后仍是 <b>404 条 = 361 accepted／29 gap／14 resolved</b>。
/// <c>C083</c> 的 <c>test</c> 写「（未闭合——<c>AdapterStreamTests.cs</c>
/// 只覆盖了无路径那一支）」，<c>decision</c> 写「等两个服务落地后要把它接上，
/// 并补一条『同一份引用在有无路径两种组装体下产出的文本不同』的测试」——
/// <b>但全仓 grep 后两条都已过期</b>：<c>AdapterStreamTests.cs</c> 里根本没有
/// 文件句柄判据；<c>Dsh.Ai.Tests/ContentProjectionTests.cs</c> 早已有
/// <c>FileHandleText_WhenPathIsUnavailable_…</c>／<c>…WhenPathIsAvailable_…</c>
/// 两档逐字断言，以及 <c>ProjectFilesToText</c> 的位置／原列表／多处替换三条。
/// 账本自相矛盾 ＋ 「等第二个消费者」的又一处 ⇒ 按 §198 回头重判它压住的这一族。
/// </para>
/// <para>
/// <b>⚠️ 判重逐一点名（判据单位＝观察点）。</b>
/// ① <c>ContentProjectionTests</c> 三条 <c>FileHandleText</c> 是**单元**判据
/// （直接传 <c>null</c>／路径），从不进 <c>LlmRuntime</c>；
/// ② 三条 <c>ProjectFilesToText</c> 只判「位置／<c>Assert.Same</c> 原列表／
/// 两个块都是 <c>TextBlock</c>」，**没有逐字比对文本、也没有两档对比**；
/// ③ <c>LlmRuntime.FileRequestText</c>（公开入口）与
/// <c>LlmRuntime.cs:919</c> 的 <c>ProjectFilesToText(projectedMessages, FileReadPath)</c>
/// 装配链在 <c>test/</c> 里**零引用**（单元判据 ≠ 入口判据）。
/// 全仓没有「文件块经 <c>StreamAsync</c> → 适配器收到的 <c>GenerateOptions</c>」
/// 这条真入口链，也没有把 <c>FileReadPath => null</c> 钉成
/// 「只差一个 resolver」的可观察后果。
/// </para>
/// <para>
/// <b>探针先于判据（§305）实测</b>（临时 <c>_Probe319.cs</c>，跑完即删、未进交付 diff）：
/// <c>FileRequestText</c> 逐字等于 <c>FileHandleText(ref, null)</c>；
/// 带引号的文件名被正确转义；<c>StreamAsync</c> dispatch 后
/// <c>FileBlock</c> 换成句柄 <c>TextBlock</c>、同消息里的 <c>TextBlock("keep")</c>
/// 逐字不动；无文件时 <c>GenerateOptions.Messages</c> 是**同一引用**；
/// resolver 给路径时产出的是另一句（只读副本）。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）。</b>
/// 上游 <c>fileReadPath</c> 走两步（<c>attachments.fileHostPath</c> →
/// <c>fs.processPathFromHostPath</c>），本仓两个服务都没移植，
/// <c>FileReadPath</c> 恒返回 <c>null</c> ⇒ 模型永远收到「没有可读路径」那句。
/// 这与上游「附件服务没挂载」的真实部署形态同形，但能力缺口仍在 ⇒
/// <c>C083</c> **保持 <c>gap</c>**，本片只收口「<c>test</c> 停在旧账」的行为
/// 判据欠账，不虚报形状一比一（<c>C363</c>／<c>C324</c>／<c>C357</c>／
/// <c>C361</c>／<c>C333</c> 同口径）。
/// 期望值逐字抄上游 <c>content.ts</c> 的整句，不拿
/// <c>ContentProjections.FileHandleText</c> 当独立 oracle。
/// </para>
/// </remarks>
public sealed class FileRequestPathSeamTests
{
    private static readonly AttachmentId Digest = new("sha256:0123456789abcdef0123456789abcdef");

    /// <summary>上游「无路径」那一句，逐字。</summary>
    private const string NoPathText =
        "[File \"notes.md\" (12 bytes, sha256:01234567) was uploaded, but the current execution environment"
        + " cannot access a readable path. Report that limitation if its contents are needed;"
        + " do not claim to have read it.]";

    /// <summary>上游「有路径」那一句，逐字。</summary>
    private const string PathText =
        "[File \"notes.md\" (12 bytes, sha256:01234567): verbatim read-only copy saved at \"/x/a.bin\"."
        + " Read that path with your file tools when its contents are needed;"
        + " copy it to a writable location before modifying it."
        + " When delegating file work, include this saved path in the delegation prompt;"
        + " only subagents sharing this execution environment can read it.]";

    private static FileAttachmentRef Ref(string name, long bytes) => new(Digest, name, bytes);

    private static async IAsyncEnumerable<StreamChunk> OneStop()
    {
        yield return new FinishChunk(StopFinish.Instance);
        await Task.CompletedTask;
    }

    /// <summary>装一个真运行时与一个会记下 dispatch 请求的适配器。</summary>
    private static (LlmFixture Fixture, ScriptedAdapter Adapter) Mount()
    {
        var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter { StreamHook = _ => OneStop() };
        fixture.Runtime.RegisterAdapter(["p"], adapter);
        return (fixture, adapter);
    }

    /// <summary>
    /// <c>LlmRuntime.FileRequestText</c> 公开入口对两个不同引用都产出逐字「无路径」句柄：
    /// 身份插值与引号转义正确，且与单元 helper 的 null 档逐字一致；
    /// 配「同一引用给路径时是另一句」的正对照，排除恒真模板。
    /// </summary>
    [Fact]
    public void TheLiveRuntimeHandsEveryReferenceTheSameNoPathHandleText()
    {
        using var fixture = new LlmFixture();
        var notes = Ref("notes.md", 12);
        var quoted = Ref("a\"b.md", 1);

        Assert.Equal(NoPathText, fixture.Runtime.FileRequestText(notes));
        Assert.Equal(NoPathText, ContentProjections.FileHandleText(notes, null));
        Assert.DoesNotContain("read-only copy", NoPathText);

        // 带引号的名字在公开入口这一层也被逐字转义（既有单元判据只判过 helper）。
        var quotedText = fixture.Runtime.FileRequestText(quoted);
        Assert.Contains("File \"a\\\"b.md\" (1 bytes", quotedText, StringComparison.Ordinal);
        Assert.Contains("cannot access a readable path", quotedText, StringComparison.Ordinal);
        Assert.DoesNotContain("read-only copy", quotedText);

        // 正对照：同一份引用在「有路径」档下是另一句，不是共用一句模板。
        Assert.Equal(PathText, ContentProjections.FileHandleText(notes, "/x/a.bin"));
        Assert.Contains("verbatim read-only copy saved at", PathText, StringComparison.Ordinal);
        Assert.False(string.Equals(NoPathText, PathText, StringComparison.Ordinal));
    }

    /// <summary>
    /// <c>StreamAsync</c> 装配链只替换文件块：适配器收到的请求里
    /// <c>FileBlock</c> 变成与 <c>FileRequestText</c> 逐字一致的句柄文本，
    /// 同消息里的其它块与顺序逐字不动；没有文件时整个消息列表是同一引用。
    /// </summary>
    [Fact]
    public async Task TheDispatchChainReplacesOnlyFileBlocksBeforeTheAdapterSeesTheRequest()
    {
        var (fixture, adapter) = Mount();
        using (fixture)
        {
            var notes = Ref("notes.md", 12);
            var withFile = LlmFixture.Request(messages:
            [
                new RequestUserInput([new FileBlock(notes), new TextBlock("keep")]),
            ]);
            _ = await Streams.CollectAsync(fixture.Runtime.StreamAsync(withFile));

            var dispatched = Assert.Single(adapter.Calls);
            var input = Assert.IsType<RequestUserInput>(Assert.Single(dispatched.Messages));
            Assert.Equal(2, input.Content.Count);
            var handle = Assert.IsType<TextBlock>(input.Content[0]);
            Assert.Equal(NoPathText, handle.Text);
            Assert.Equal(handle.Text, fixture.Runtime.FileRequestText(notes));
            Assert.Equal(new TextBlock("keep"), Assert.IsType<TextBlock>(input.Content[1]));
            Assert.DoesNotContain(input.Content, block => block is FileBlock);

            // 正对照：没有文件块时列表原引用交出去、内容逐字不变。
            var plainMessages = new IRequestMessage[]
            {
                new RequestUserInput([new TextBlock("hi")]),
            };
            _ = await Streams.CollectAsync(
                fixture.Runtime.StreamAsync(LlmFixture.Request(messages: plainMessages)));

            var plain = adapter.Calls[^1];
            Assert.Same(plainMessages, plain.Messages);
            Assert.Equal(
                new TextBlock("hi"),
                Assert.IsType<TextBlock>(
                    Assert.Single(Assert.IsType<RequestUserInput>(Assert.Single(plain.Messages)).Content)));
        }
    }

    /// <summary>
    /// 同一份引用在「resolver 给 null」与「resolver 给路径」两档下产出逐字不同的两句；
    /// null 档与 <c>LlmRuntime.FileRequestText</c> 逐字一致 ⇒
    /// 本仓当前组装体只差 <c>FileReadPath</c> 这一个 resolver，产文本那一半完全可达。
    /// </summary>
    [Fact]
    public void TheMissingResolverIsTheOnlyDifferenceBetweenTheTwoHandleTexts()
    {
        using var fixture = new LlmFixture();
        var notes = Ref("notes.md", 12);
        var messages = new IRequestMessage[] { new RequestUserInput([new FileBlock(notes)]) };

        var noPath = ContentProjections.ProjectFilesToText(messages, static _ => null);
        var withPath = ContentProjections.ProjectFilesToText(messages, static _ => "/x/a.bin");

        var noPathText = Assert.IsType<TextBlock>(
            Assert.Single(Assert.IsType<RequestUserInput>(Assert.Single(noPath)).Content)).Text;
        var pathText = Assert.IsType<TextBlock>(
            Assert.Single(Assert.IsType<RequestUserInput>(Assert.Single(withPath)).Content)).Text;

        Assert.Equal(NoPathText, noPathText);
        Assert.Equal(PathText, pathText);
        Assert.Equal(fixture.Runtime.FileRequestText(notes), noPathText);
        Assert.False(string.Equals(noPathText, pathText, StringComparison.Ordinal));

        // 身份前缀两档逐字相同；差别只在「有没有可读路径」那一段。
        const string Identity = "[File \"notes.md\" (12 bytes, sha256:01234567)";
        Assert.StartsWith(Identity, noPathText, StringComparison.Ordinal);
        Assert.StartsWith(Identity, pathText, StringComparison.Ordinal);
        Assert.Contains("cannot access a readable path", noPathText, StringComparison.Ordinal);
        Assert.Contains("do not claim to have read it", noPathText, StringComparison.Ordinal);
        Assert.DoesNotContain("verbatim read-only copy", noPathText);
        Assert.Contains("verbatim read-only copy saved at \"/x/a.bin\"", pathText, StringComparison.Ordinal);
        Assert.DoesNotContain("cannot access a readable path", pathText);

        // 正对照：两档都不抛、消息数与块数不变（整条投影没被废掉）。
        Assert.Single(noPath);
        Assert.Single(withPath);
    }
}
