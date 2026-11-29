namespace Dsh.Tools.Fs.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.Tools;
using Dsh.Tools.Fs;
using Dsh.WorkingDirectory;

/// <summary>
/// <c>working_directory</c> 工具的判据（上游 <c>tool-working-directory</c>）。
/// </summary>
/// <remarks>
/// <b>读和写走两条不同的路。</b> 读走工具层接缝（与 <c>run_code</c> 同一条 ensure），
/// 写走强类型服务的 <c>Set</c>。只判"结果里有 cwd"会把两条路合成一条，
/// 于是"读没真的 ensure"和"写没落事件"都看不出来。
///</remarks>
public sealed class WorkingDirectoryToolTests
{
    private const string Origin = "/origin/project";
    private const string Moved = "/origin/project/child";

    [Fact]
    public async Task T2435TheToolHasOneOptionalParameter()
    {
        var (_, _, _, _, tool) = await BuildAsync();

        Assert.Equal("working_directory", tool.Name);
        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            tool.Schema.Parameters["properties"]);
        Assert.Equal(["cd"], properties.Keys);
        // 没有必填参数时上游不写 required 键；本仓的编译结果同样不写。
        Assert.False(tool.Schema.Parameters.ContainsKey("required"));
    }

    [Fact]
    public async Task T2436ACallWithoutAnAgentFailsLoudly()
    {
        var (_, _, _, _, tool) = await BuildAsync();
        var run = Run(new Dictionary<string, object?>(StringComparer.Ordinal), agent: null);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => tool.Execute(run.Execution.Arguments, run));

        Assert.Equal("working_directory requires an agent Session", failure.Message);
    }

    [Fact]
    public async Task T2437OmittingCdUsesTheEnsureSeamWithTheSameAgentAndSignal()
    {
        var (_, _, _, seam, tool) = await BuildAsync();
        var agent = new object();
        var run = Run(new Dictionary<string, object?>(StringComparer.Ordinal), agent);

        var result = await tool.Execute(run.Execution.Arguments, run);

        Assert.Equal(Moved, Value(result));
        Assert.Same(agent, seam.Agent);
        Assert.Same(run.Signal, seam.Signal);
    }

    [Fact]
    public async Task T2438PassingCdCommitsAndNotifiesThroughTheSeams()
    {
        var (ctx, session, _, seam, tool) = await BuildAsync();
        var args = new Dictionary<string, object?>(StringComparer.Ordinal) { ["cd"] = Moved };
        var run = Run(args, new object());

        var result = await tool.Execute(args, run);

        Assert.Equal(Moved, Value(result));
        Assert.Equal(Moved, ctx.Get<WorkingDirectoryService>(WorkingDirectoryService.ServiceName)!.Get(session));
        var change = Assert.Single(session.OwnEvents().OfType<WorkingDirectoryChangeEvent>());
        Assert.Equal(Moved, change.Cwd);
        Assert.Equal(
            WorkingDirectoryService.ChangedNotice(Origin, Moved),
            Assert.Single(seam.Notices));
    }

    private static ToolRunContext Run(IReadOnlyDictionary<string, object?> args, object? agent) =>
        new(new ToolExecution(
            new ToolCallId("call-1"),
            new ToolCallId("root-1"),
            WorkingDirectoryToolDefinition.ToolName,
            args,
            new AbortController().Signal,
            agent));

    private static string Value(object? result) =>
        result is IReadOnlyDictionary<string, object?> map
        && map.TryGetValue("cwd", out var raw)
        && raw is string text
            ? text
            : throw new InvalidOperationException("the tool did not return a cwd string");

    private static async Task<(
        Context Ctx,
        Session Session,
        MutableFileSystem Fs,
        RecordingSeam Seam,
        ToolDefinition Tool)> BuildAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();

        var store = ctx.Get<SessionStore>(SessionStore.ServiceName)!;
        var session = store.Create(
            id: new SessionId("s"),
            options: new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = Origin } });

        var fs = new MutableFileSystem([Origin, Moved]);
        ctx.Provide(WorkingDirectoryService.FileSystemServiceName, fs);
        ctx.Provide(ToolRuntime.AgentSessionServiceName, new FixedSessionSeam(session));
        var seam = new RecordingSeam(Moved);
        ctx.Provide(ToolRuntime.WorkingDirectorySeamName, seam);

        await ctx.Plugin(
            WorkingDirectoryService.Plugin,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [WorkingDirectoryService.DefaultDirectoryKey] = Origin,
            }).AwaitAsync();

        return (ctx, session, fs, seam, WorkingDirectoryToolDefinition.Create(ctx));
    }

    private sealed class FixedSessionSeam(Session session) : IAgentSessionSeam
    {
        public Session SessionOf(object agent) => session;
    }

    private sealed class RecordingSeam(string cwd) : IWorkingDirectorySeam, IWorkingDirectoryNoticeSeam
    {
        public object? Agent { get; private set; }

        public AbortSignal? Signal { get; private set; }

        public List<string> Notices { get; } = [];

        public Task<string> EnsureAsync(object agent, AbortSignal signal)
        {
            Agent = agent;
            Signal = signal;
            return Task.FromResult(cwd);
        }

        public void Notify(object agent, string text) => Notices.Add(text);
    }

    private sealed class MutableFileSystem(params string[] directories) : IFileSystem
    {
        private readonly HashSet<string> _directories = new(directories, StringComparer.Ordinal);

        public bool DirectoryExists(string path) => _directories.Contains(path);

        public bool FileExists(string path) => false;

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("the tool never reads files");

        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("the tool never writes files");

        public Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("the tool never appends files");

        public void DeleteFile(string path) => throw new NotSupportedException("the tool never deletes files");

        public void CreateDirectory(string path) => throw new NotSupportedException("the tool never creates directories");

        public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive) =>
            throw new NotSupportedException("the tool never enumerates files");

        public Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("the tool never replaces files");

        public Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("the tool never probes writability");
    }
}
