namespace Dsh.WorkingDirectory.Tests;

using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// <c>WorkingDirectoryService.Set</c> 的判据（§610）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组补的是一个直到现在都不存在的方法。</b> 上游 <c>working-directory</c> 有三个方法
/// （<c>get</c>／<c>ensure</c>／<c>set</c>），本仓只有 <c>get</c>——于是
/// <c>session/working-directory/set</c> 这条 wire 一直是 <c>NotSupportedException</c>。
/// </para>
/// <para>
/// <b>⚠️ 每条判据只钉一道门。</b> 四道门（空路径／不是目录／改到原地／真的变更）各有独立后果，
/// 一条判据里验两件事会让"哪道门坏了"变成一次排查。
/// </para>
/// </remarks>
public sealed class WorkingDirectorySetTests
{
    [Fact]
    public async Task AnAbsoluteExistingDirectoryIsCommitted()
    {
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new FakeFileSystem(directories: [Harness.Moved]);

            var result = stack.Service.Set(session, Harness.Moved, fs);

            Assert.Equal(Harness.Moved, result);
            // 提交之后 `Get` 必须读到新值——事件真的落进去并折进了投影。
            Assert.Equal(Harness.Moved, stack.Service.Get(session));
            Assert.Equal(Harness.Moved, stack.Wire(session));
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ARelativePathResolvesAgainstTheCurrentDirectory()
    {
        // ⚠️ 相对路径按**当前**目录解析，不是按部署后备根。
        //    按后备根解析会让"cd child"在一个用户完全没预期的地方落地。
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var expected = Harness.Origin + "/child";
            var fs = new FakeFileSystem(directories: [expected]);

            var result = stack.Service.Set(session, "child", fs);

            Assert.Equal(expected, result);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnEmptyPathIsRejected()
    {
        // ⚠️ 空串会解析成当前目录 ⇒ "改到原地"看起来成功，而用户以为自己输了东西。
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new FakeFileSystem(directories: [Harness.Origin]);

            var failure = Assert.Throws<ArgumentException>(
                () => stack.Service.Set(session, string.Empty, fs));

            Assert.Contains("must not be empty", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ANonExistentDirectoryIsRejected()
    {
        // ⚠️ 接受一个不存在的路径会让后续每一步都在一个不存在的地方工作。
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new FakeFileSystem(directories: []);

            var failure = Assert.Throws<InvalidOperationException>(
                () => stack.Service.Set(session, "/nope/nowhere", fs));

            Assert.Contains("does not exist", failure.Message, StringComparison.Ordinal);
            // 拒绝之后目录**没变**——失败不能留下半截状态。
            Assert.Equal(Harness.Origin, stack.Service.Get(session));
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ChangingToTheSameDirectoryWritesNothing()
    {
        // ⚠️ 一次"改到原地"不是一次变更：不写事件、不投通知。
        //    记下来只会在日志里多一条没有信息量的记录，并让模型以为环境变了。
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new FakeFileSystem(directories: [Harness.Origin]);
            var notices = new List<string>();

            var result = stack.Service.Set(session, Harness.Origin, fs, notices.Add);

            Assert.Equal(Harness.Origin, result);
            Assert.Empty(notices);

            // 事件数没变：与"改之前"逐位一致。
            var before = session.OwnEvents().Count;
            stack.Service.Set(session, Harness.Origin, fs, notices.Add);
            Assert.Equal(before, session.OwnEvents().Count);
            Assert.Empty(notices);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ARealChangeAppendsOneEventAndOneNotice()
    {
        // ⚠️ 事件**先**、通知**后**：通知说"目录变成了 X"，若事件没落盘，
        //    重启后的投影仍是旧值、而通知已经在历史里了。
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new FakeFileSystem(directories: [Harness.Moved]);
            var notices = new List<string>();

            stack.Service.Set(session, Harness.Moved, fs, notices.Add);

            var change = Assert.Single(
                session.OwnEvents().OfType<WorkingDirectoryChangeEvent>());
            Assert.Equal(Harness.Moved, change.Cwd);
            var notice = Assert.Single(notices);
            Assert.Contains(Harness.Moved, notice, StringComparison.Ordinal);
            Assert.Contains(Harness.Origin, notice, StringComparison.Ordinal);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TheEventLandsBeforeTheNotice()
    {
        // ⚠️ 用"投通知的那一刻去读投影"来分辨顺序：如果通知先投，
        //    回调里读到的仍是旧目录——那是重启后不一致的根源。
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new FakeFileSystem(directories: [Harness.Moved]);
            string? seenDuringNotice = null;

            stack.Service.Set(session, Harness.Moved, fs, _ => seenDuringNotice = stack.Service.Get(session));

            Assert.Equal(Harness.Moved, seenDuringNotice);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnUnchangedDirectoryKeepsTheEarlierValue()
    {
        // 连续两次改到不同目录，第二次生效、第一次的事件仍在。
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var second = Harness.Origin + "/second";
            var fs = new FakeFileSystem(directories: [Harness.Moved, second]);

            stack.Service.Set(session, Harness.Moved, fs);
            stack.Service.Set(session, second, fs);

            Assert.Equal(second, stack.Service.Get(session));
            Assert.Equal(2, session.OwnEvents().OfType<WorkingDirectoryChangeEvent>().Count());
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task RejectsNullArguments()
    {
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new FakeFileSystem(directories: []);

            Assert.Throws<ArgumentNullException>(() => stack.Service.Set(null!, "/x", fs));
            Assert.Throws<ArgumentNullException>(() => stack.Service.Set(session, null!, fs));
            Assert.Throws<ArgumentNullException>(() => stack.Service.Set(session, "/x", null!));
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>只回答"这个路径是不是一个已存在的目录"的文件系统替身。</summary>
    /// <param name="directories">报告为存在的目录集合。</param>
    /// <remarks>
    /// <b>⚠️ 其余成员一律抛。</b> <c>Set</c> 只需要 <c>DirectoryExists</c>；
    /// 如果它顺手碰了别的东西，会变成一次响亮的失败，而不是静默通过。
    /// </remarks>
    private sealed class FakeFileSystem(params string[] directories) : IFileSystem
    {
        private readonly HashSet<string> _directories = new(directories, StringComparer.Ordinal);

        public bool DirectoryExists(string path) => _directories.Contains(path);

        public bool FileExists(string path) => throw new NotSupportedException("Set never asks for files");

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Set never reads");

        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Set never writes");

        public Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Set never appends");

        public void DeleteFile(string path) => throw new NotSupportedException("Set never deletes");

        public void CreateDirectory(string path) => throw new NotSupportedException("Set never creates");

        public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive) =>
            throw new NotSupportedException("Set never enumerates");

        public Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Set never replaces");

        public Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Set never probes writability");
    }
}
