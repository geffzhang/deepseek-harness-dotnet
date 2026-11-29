namespace Dsh.WorkingDirectory.Tests;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// `C315` 全量的服务本体：`ensure` 的存在性校验／恢复、逐会话串行、装配期前置钩子。
/// </summary>
/// <remarks>
/// <b>这里判的是等价后果，不是逐字代码结构。</b> 上游 `fs.resolve/stat/processPath` 是异步
/// 不透明目标模型；本仓用同步 `IFileSystem.DirectoryExists` 加纯路径拼接表达同一组可观察后果
/// （目录在不在、恢复到哪个目录、先写事件后投通知、并发按会话排队）。形状差记在 `N024`。
///</remarks>
public sealed class WorkingDirectoryEnsureTests
{
    [Fact]
    public async Task T2429EnsureRecordsTheFallbackWhenTheSessionHasNoHistory()
    {
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s");
            var fs = new MutableFileSystem([Harness.Fallback]);
            var notices = new List<string>();

            var result = stack.Service.Ensure(session, fs, notify: notices.Add);

            Assert.Equal(Harness.Fallback, result);
            Assert.Equal(Harness.Fallback, stack.Service.Get(session));
            var change = Assert.Single(session.OwnEvents().OfType<WorkingDirectoryChangeEvent>());
            Assert.Equal(Harness.Fallback, change.Cwd);
            // 补记默认值不是一次用户切换：不投通知。
            Assert.Empty(notices);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2430EnsureRestoresTheOriginalProjectAndSendsTheUnavailableNotice()
    {
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new MutableFileSystem([Harness.Origin, Harness.Moved]);
            stack.Service.Set(session, Harness.Moved, fs);
            fs.Directories.Remove(Harness.Moved);
            var notices = new List<string>();

            var result = stack.Service.Ensure(session, fs, notify: notices.Add);

            Assert.Equal(Harness.Origin, result);
            Assert.Equal(Harness.Origin, stack.Service.Get(session));
            Assert.Equal(2, session.OwnEvents().OfType<WorkingDirectoryChangeEvent>().Count());
            Assert.Equal(
                WorkingDirectoryService.UnavailableNotice(Harness.Moved, Harness.Origin),
                Assert.Single(notices));
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2431ConcurrentRelativeChangesAreSerialized()
    {
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var first = Harness.Origin + "/a";
            var second = first + "/b";
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim(false);
            var fs = new MutableFileSystem([Harness.Origin, first, second])
            {
                Probe = path =>
                {
                    if (string.Equals(path, first, StringComparison.Ordinal))
                    {
                        entered.TrySetResult();
                        release.Wait();
                    }
                },
            };

            var t1 = Task.Run(() => stack.Service.Set(session, "a", fs));
            await entered.Task;
            var t2 = Task.Run(() => stack.Service.Set(session, "b", fs));

            Assert.False(t2.IsCompleted, "第二次调用必须排在第一次后面，不能并行解析同一个 cwd");
            release.Set();

            Assert.Equal(first, await t1);
            Assert.Equal(second, await t2);
            Assert.Equal(second, stack.Service.Get(session));
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2432AssemblyEnsuresBeforeRefreshingTheRequiredContext()
    {
        var fs = new MutableFileSystem([Harness.Origin, Harness.Moved]);
        var stack = await PromptHarness.MountAsync(fileSystem: fs);
        try
        {
            var session = stack.Create("s", Harness.Origin);
            stack.Service.Set(session, Harness.Moved, fs);
            fs.Directories.Remove(Harness.Moved);

            var assembly = stack.Assembly(session);

            Assert.Equal(Harness.Origin, stack.Service.Get(session));
            var entry = Assert.Single(
                assembly.Contexts,
                c => c.Name == WorkingDirectoryService.ContextName);
            Assert.Equal(WorkingDirectoryService.ContextText(Harness.Origin), entry.Text);
            Assert.False(entry.Interpolate);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2433ThePrependHookRepairsADownstreamRemoval()
    {
        var fs = new MutableFileSystem([Harness.Origin, Harness.Moved]);
        WorkingDirectoryService? service = null;
        Session? subject = null;
        string? seenByDownstream = null;

        var stack = await PromptHarness.MountAsync(
            fileSystem: fs,
            beforeWorkingDirectory: ctx =>
            {
                // ⚠️ 这个监听器**先于**工作目录插件注册。只有 prepend 把钩子插到它前面，
                //    它跑的那一刻才看得到 ensure 已经恢复过的目录。
                _ = ctx.On(
                    PromptService.AssembleEvent,
                    args =>
                    {
                        if (subject is not null && service is not null)
                        {
                            seenByDownstream = service.Get(subject);
                        }

                        if (args.Length > 0 && args[0] is PromptAssembly downstream)
                        {
                            downstream.Contexts.RemoveAll(
                                c => c.Name == WorkingDirectoryService.ContextName);
                        }

                        return args.Length > 0 && args[^1] is Func<object?> next ? next() : null;
                    });
            });
        try
        {
            service = stack.Service;
            var session = stack.Create("s", Harness.Origin);
            subject = session;
            stack.Service.Set(session, Harness.Moved, fs);
            fs.Directories.Remove(Harness.Moved);

            var assembly = stack.Assembly(session);

            Assert.Equal(Harness.Origin, seenByDownstream);
            var entry = Assert.Single(
                assembly.Contexts,
                c => c.Name == WorkingDirectoryService.ContextName);
            Assert.Equal(WorkingDirectoryService.ContextText(Harness.Origin), entry.Text);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2434ANoticeFailureIsLoggedWithoutRollingBackTheCommit()
    {
        var stack = await Harness.MountAsync();
        try
        {
            var session = stack.Create("s", Harness.Origin);
            var fs = new MutableFileSystem([Harness.Origin, Harness.Moved]);
            var before = stack.Ctx.Logger.Errors.Count;

            stack.Service.Set(
                session,
                Harness.Moved,
                fs,
                _ => throw new InvalidOperationException("inbox unavailable"));

            Assert.Equal(Harness.Moved, stack.Service.Get(session));
            var logged = Assert.Single(stack.Ctx.Logger.Errors.Skip(before));
            Assert.Equal(LogLevel.Warning, logged.Level);
            Assert.Contains("could not queue its notice", logged.Message, StringComparison.Ordinal);
        }
        finally
        {
            await stack.Ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>可变目录表；额外暴露一次探针，用来把并发调用卡在指定的那道门上。</summary>
    private sealed class MutableFileSystem(params string[] directories) : IFileSystem
    {
        public HashSet<string> Directories { get; } = new(directories, StringComparer.Ordinal);

        public Action<string>? Probe { get; init; }

        public bool DirectoryExists(string path)
        {
            Probe?.Invoke(path);
            return Directories.Contains(path);
        }

        public bool FileExists(string path) => false;

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("ensure never reads");

        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("ensure never writes");

        public Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("ensure never appends");

        public void DeleteFile(string path) => throw new NotSupportedException("ensure never deletes");

        public void CreateDirectory(string path) => throw new NotSupportedException("ensure never creates");

        public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive) =>
            throw new NotSupportedException("ensure never enumerates");

        public Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("ensure never replaces");

        public Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("ensure never probes writability");
    }
}
