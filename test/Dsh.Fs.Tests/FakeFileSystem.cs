namespace Dsh.Fs.Tests;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Sandbox;

/// <summary>
/// 上游 <c>service.spec.ts</c> 里那个最小内存后端，逐条照抄。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的意义是"证明这个接缝可以被实现"，不是"验证后端"。</b> 上游注释原话：
/// *"a minimal fake backend exercises it"*——这一片只拥有抽象契约，真正的语义在
/// <c>fs-local</c>（1271 行）与 <c>fs-sandbox</c>。所以下面那些判据里有相当一部分
/// 观察的是**这个假后端自己的行为**，它们的价值是"契约可表达、形状可用"，不是"我们的实现对不对"。
/// 挑明这一点，比假装它们在同一条强度上重要得多。
/// </para>
/// <para>
/// <b>装载走一个插件声明，而不是裸 <c>new</c>。</b> 上游 <c>ctx.plugin(FakeFileSystem)</c> 用的是
/// "可调用对象"那第三种插件形态；本仓没有类插件（<c>C036</c>），于是用 <see cref="Plugin"/> 委托
/// 在加载期构造它。差别只在装载语法，服务注册与清理归属完全一致。
/// </para>
/// </remarks>
internal sealed class FakeFileSystem : FileSystem
{
    /// <summary>上游 fake 的插件声明。</summary>
    public static readonly Plugin Plugin = new(
        static (ctx, _) =>
        {
            _ = new FakeFileSystem(ctx);
            return Effect.None.Instance;
        },
        "fake-fs");

    /// <summary>内存里的文件表：目标键 → 文本内容。</summary>
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>装载一个假后端。</summary>
    /// <param name="ctx">装载上下文。</param>
    public FakeFileSystem(Context ctx)
        : base(ctx)
    {
    }

    /// <inheritdoc />
    public override Task<FsTarget> ResolveAsync(string path, FsResolveOptions? opts = null) =>
        Task.FromResult(new FsTarget(FsTargetKey.Of(path), path));

    /// <inheritdoc />
    public override string ProcessPath(FsTarget target) => target.TargetKey.Value;

    /// <inheritdoc />
    public override string FileUrl(FsTarget target) =>
        "file:///" + Uri.EscapeDataString(target.TargetKey.Value);

    /// <inheritdoc />
    public override bool Contains(FsTarget parent, FsTarget child) =>
        string.Equals(child.TargetKey.Value, parent.TargetKey.Value, StringComparison.Ordinal)
        || child.TargetKey.Value.StartsWith(parent.TargetKey.Value + "/", StringComparison.Ordinal);

    /// <inheritdoc />
    public override Task<FsInfo?> StatAsync(FsTarget target, AbortSignal? signal = null) =>
        Task.FromResult(Files.TryGetValue(target.TargetKey.Value, out var content)
            ? new FsInfo(FsVersion.Of("v1"), FsEntryType.File, content.Length)
            : null);

    /// <inheritdoc />
    public override Task<FsPathInfo?> LstatAsync(
        string path,
        FsLstatOptions? opts = null,
        AbortSignal? signal = null) =>
        Task.FromResult(Files.TryGetValue(path, out var content)
            ? new FsPathInfo(FsVersion.Of("v1"), FsPathEntryType.File, content.Length)
            : null);

    /// <inheritdoc />
    public override Task<string> ReadTextAsync(FsTarget target, AbortSignal? signal = null) =>
        Files.TryGetValue(target.TargetKey.Value, out var content)
            ? Task.FromResult(content)
            : throw new FsError($"not found: {target.DisplayPath}", FsErrorCodes.NotFound);

    /// <inheritdoc />
    public override Task<IAsyncEnumerable<string>> StreamTextAsync(
        FsTarget target,
        AbortSignal? signal = null) =>
        ReadTextAsync(target, signal)
            .ContinueWith(
                static read => (IAsyncEnumerable<string>)SingleChunk(read.Result),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);

    /// <inheritdoc />
    public override async Task<byte[]> ReadBytesAsync(
        FsTarget target,
        AbortSignal? signal,
        long maxBytes)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(await ReadTextAsync(target, signal));
        return bytes.LongLength > maxBytes
            ? throw new FsError($"too large: {target.DisplayPath}", FsErrorCodes.TooLarge)
            : bytes;
    }

    /// <inheritdoc />
    public override async Task<byte[]> ReadByteRangeAsync(
        FsTarget target,
        FsByteRange range,
        AbortSignal? signal = null)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(await ReadTextAsync(target, signal));
        if (range.Offset >= bytes.LongLength)
        {
            return [];
        }

        var start = (int)range.Offset;
        var length = (int)Math.Min(range.Length, bytes.LongLength - start);
        return bytes[start..(start + length)];
    }

    /// <inheritdoc />
    public override Task<IReadOnlyList<FsDirEntry>> ListDirAsync(
        FsTarget target,
        AbortSignal? signal = null) =>
        string.Equals(target.TargetKey.Value, "skills", StringComparison.Ordinal)
            ? Task.FromResult<IReadOnlyList<FsDirEntry>>(
            [
                new FsDirEntry(
                    "alpha.md",
                    FsEntryType.File,
                    new FsTarget(FsTargetKey.Of("skills/alpha.md"), "skills/alpha.md"),
                    FsVersion.Of("v1"),
                    2),
            ])
            : throw new FsError($"not a directory: {target.DisplayPath}", FsErrorCodes.NotDirectory);

    /// <inheritdoc />
    public override Task<FsWriteOutcome> WriteTextAsync(
        FsTarget target,
        string content,
        FsWriteIntent? expected = null,
        AbortSignal? signal = null,
        SandboxExecutionPolicy? sandboxPolicy = null)
    {
        string? before = Files.TryGetValue(target.TargetKey.Value, out var existing) ? existing : null;
        Files[target.TargetKey.Value] = content;
        return Task.FromResult(new FsWriteOutcome(
            before is null ? FsWriteOperation.Create : FsWriteOperation.Update,
            FsVersion.Of("v2"),
            before,
            content));
    }

    /// <inheritdoc />
    public override Task<FsEditOutcome> EditTextAsync(
        FsTarget target,
        FsEditRequest edit,
        FsVersionGuard? expected = null,
        AbortSignal? signal = null,
        SandboxExecutionPolicy? sandboxPolicy = null)
    {
        var content = Files.TryGetValue(target.TargetKey.Value, out var existing) ? existing : string.Empty;
        var after = content.Replace(edit.OldString, edit.NewString, StringComparison.Ordinal);
        Files[target.TargetKey.Value] = after;
        return Task.FromResult(new FsEditOutcome(FsVersion.Of("v3"), content, after));
    }

    /// <summary>一个只吐单块的异步序列（假后端的 <c>streamText</c>）。</summary>
    private static async IAsyncEnumerable<string> SingleChunk(string text)
    {
        await Task.Yield();
        yield return text;
    }
}
