namespace Dsh.Desktop.Host;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 界面上看到的那一份状态（`C396` / P2.1）。
/// </summary>
/// <param name="Workspace">这次启动的工作区根。</param>
/// <param name="Tools">核心注册进来的工具名（按字典序）。</param>
/// <param name="Error">启动失败的原因；成功时为 <see langword="null"/>。</param>
/// <remarks>
/// <para>
/// <b>视图只认这个值，不认 <c>Context</c>。</b> 这不是洁癖：把核心上下文塞进窗口，
/// 界面就会开始"顺手读一点"，而那些读取没有判据保护。这里留一条窄口——**界面需要的
/// 每一样东西都得先被写成值**，于是"界面显示了什么"能在不起核心的情况下被判据钉住。
/// </para>
/// <para>
/// <b>它住在装配层而不是视图层。</b> 状态与"怎么得到状态"都能在**不引 Avalonia** 的判据里
/// 被钉住；反过来放进 `Dsh.Desktop`，任何一条判据都得先拉起一整套 UI。
/// </para>
/// <para>
/// 与 `22-octopus-reference.md` 的第三条同构：状态是**封闭并集**（这里只有"成功"与"失败"两支），
/// 界面按支渲染，不做 `if (某字段非空)` 的散点判断。
/// </para>
/// </remarks>
public sealed record DesktopStatus(string Workspace, IReadOnlyList<string> Tools, string? Error)
{
    /// <summary>启动失败的那一支：没有工作区、没有工具，只有一条能显示给人看的原因。</summary>
    /// <param name="error">失败原因。</param>
    /// <returns>状态。</returns>
    public static DesktopStatus Failed(string error) => new(string.Empty, [], error);

    /// <summary>是不是失败那一支。</summary>
    public bool HasError => Error is not null;
}

/// <summary>
/// 一次带会话的桌面启动（`C399` / P2.3）：状态给界面看，会话是**唯一**能发消息的对象。
/// </summary>
/// <param name="Status">界面要显示的状态。</param>
/// <param name="Session">装成功时有会话；失败时为 <see langword="null"/>。</param>
/// <remarks>
/// <b>两支互斥。</b> `Status.HasError` 真时 `Session` 必须是 null，反之亦然；
/// 两个都非空会让界面"显示着错误却还能发消息"，而那是最难解释的一种状态。
/// </remarks>
public sealed record DesktopBootState(DesktopStatus Status, DesktopSession? Session);

/// <summary>一次带多会话工作区的桌面启动（P3a）。</summary>
/// <param name="Status">界面要显示的状态。</param>
/// <param name="Workspace">工作区；失败启动为 <see langword="null"/>。</param>
public sealed record DesktopWorkspaceState(DesktopStatus Status, DesktopWorkspace? Workspace);

/// <summary>一次带项目集合的桌面启动（P3f）。</summary>
/// <param name="Status">界面要显示的状态。</param>
/// <param name="Projects">项目集合；失败启动为 <see langword="null"/>。</param>
public sealed record DesktopProjectsState(DesktopStatus Status, DesktopProjects? Projects);

/// <summary>
/// 进程启动时的核心装配（`C396` / P2.1）：把命令行与默认路径翻成一次 <see cref="DesktopHost"/> 启动。
/// </summary>
/// <remarks>
/// <b>启动失败不抛给 Avalonia。</b> 一个"双击没反应"的应用是最难查的形态；失败要变成
/// <see cref="DesktopStatus.Failed"/> 并显示在窗口里——用户至少看得到原因，也抄得下来。
/// </remarks>
public static class DesktopBoot
{
    /// <summary>工作区参数名。</summary>
    public const string WorkspaceArgument = "--workspace";

    /// <summary>配置文件参数名。</summary>
    public const string ConfigArgument = "--config";

    /// <summary>自检参数名：给一个路径，boot 完后把结果写进去并退出（不起界面）。</summary>
    /// <remarks>
    /// <b>为什么 AOT 车道需要它。</b> "AOT 编译得过"与"AOT 产物装得起来"是两件事：
    /// 裁剪掉的成员只在**运行时**炸，而桌面的失败形态恰恰是"双击没反应"。
    /// 有了这个开关，CI 能直接跑一次真装配并断言工具表——那是这条车道唯一能证明的事。
    /// </remarks>
    public const string BootCheckArgument = "--boot-check";

    /// <summary>工具自检参数名：真跑 read/write/edit 并把结果写进文件。</summary>
    public const string ToolCheckArgument = "--tool-check";

    /// <summary>仿真模型自检参数名：用真 HTTP 请求发一句，把回显写进文件。</summary>
    public const string LlmCheckArgument = "--llm-check";

    /// <summary>仿真服务的 base URL（含 provider 命名空间）。</summary>
    public const string LlmUrlArgument = "--llm-url";

    /// <summary>仿真服务的 Bearer token。</summary>
    public const string LlmKeyArgument = "--llm-key";

    /// <summary>仿真服务的模型 id。</summary>
    public const string LlmModelArgument = "--llm-model";

    /// <summary>默认配置相对路径（放在本机的应用数据目录下）。</summary>
    public const string DefaultConfigRelativePath = "dsh-desktop/config.json";

    /// <summary>会话日志的默认落盘根（应用私有目录，不在工作区里）。</summary>
    public const string DefaultPersistenceRelativePath = "dsh-desktop/sessions";

    /// <summary>本机的默认会话日志根目录。</summary>
    /// <returns>绝对路径。</returns>
    public static string DefaultPersistencePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        DefaultPersistenceRelativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>按命令行装起核心。</summary>
    /// <param name="args">进程参数。</param>
    /// <returns>界面要显示的状态。</returns>
    public static DesktopStatus Run(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        try
        {
            var result = DesktopHost.StartAsync(WorkspaceOf(args), ConfigOf(args)).GetAwaiter().GetResult();
            return new DesktopStatus(result.Workspace, result.Tools, Error: null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 这里捕的是"装配失败"这一整类：路径不对、配置写错、服务缺失。
            // 把类型名带上——`InvalidOperationException: …` 与 `IOException: …` 的排查方向完全不同。
            return DesktopStatus.Failed($"{error.GetType().Name}: {error.Message}");
        }
    }

    /// <summary>按命令行装起核心，并交出一个可发消息的会话。</summary>
    /// <param name="args">进程参数。</param>
    /// <param name="options">装配的可注入部分（缺省用真实部署）。</param>
    /// <param name="provider">模型提供方路由。</param>
    /// <param name="model">模型名。</param>
    /// <returns>状态＋会话。</returns>
    /// <remarks>
    /// <b>不动 `Run`：判据与自检走的那条路要保持原样。</b> 新开一条入口，
    /// 让"能发消息"这条链只在真正需要它的路径上出现。
    /// </remarks>
    public static DesktopBootState RunSession(
        IReadOnlyList<string> args,
        DesktopHostOptions? options = null,
        string provider = "desktop",
        string model = "desktop")
    {
        ArgumentNullException.ThrowIfNull(args);

        try
        {
            var result = DesktopHost.StartAsync(
                WorkspaceOf(args), ConfigOf(args), options ?? new DesktopHostOptions())
                .GetAwaiter().GetResult();
            return new DesktopBootState(
                new DesktopStatus(result.Workspace, result.Tools, Error: null),
                new DesktopSession(result, provider, model));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new DesktopBootState(
                DesktopStatus.Failed($"{error.GetType().Name}: {error.Message}"), Session: null);
        }
    }

    /// <summary>按命令行装起核心，并交出一个可切换会话的工作区。</summary>
    /// <param name="args">进程参数。</param>
    /// <param name="options">装配的可注入部分。</param>
    /// <param name="provider">模型提供方路由。</param>
    /// <param name="model">模型名。</param>
    /// <returns>状态＋工作区。</returns>
    public static DesktopWorkspaceState RunWorkspace(
        IReadOnlyList<string> args,
        DesktopHostOptions? options = null,
        string provider = "desktop",
        string model = "desktop")
    {
        ArgumentNullException.ThrowIfNull(args);
        try
        {
            var effective = options ?? new DesktopHostOptions
            {
                // 真机缺省要落盘；判据都显式传 options，不会被写到用户目录里。
                PersistenceRoot = DefaultPersistencePath(),
            };
            var result = DesktopHost.StartAsync(
                WorkspaceOf(args), ConfigOf(args), effective)
                .GetAwaiter().GetResult();
            return new DesktopWorkspaceState(
                new DesktopStatus(result.Workspace, result.Tools, Error: null),
                DesktopWorkspace.CreateAsync(result, provider, model)
                    .GetAwaiter().GetResult());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new DesktopWorkspaceState(
                DesktopStatus.Failed($"{error.GetType().Name}: {error.Message}"), Workspace: null);
        }
    }

    /// <summary>按命令行装起核心，并交出带项目集合的桌面。</summary>
    /// <param name="args">进程参数。</param>
    /// <param name="options">装配的可注入部分。</param>
    /// <param name="provider">模型提供方路由。</param>
    /// <param name="model">模型名。</param>
    /// <returns>状态＋项目集合。</returns>
    public static DesktopProjectsState RunProjects(
        IReadOnlyList<string> args,
        DesktopHostOptions? options = null,
        string provider = "desktop",
        string model = "desktop")
    {
        ArgumentNullException.ThrowIfNull(args);
        try
        {
            var baseOptions = options ?? new DesktopHostOptions
            {
                PersistenceRoot = DefaultPersistencePath(),
            };

            // ⚠️ **`--llm-check` 能跑不等于 GUI 能发消息**：正常启动路径此前没有任何适配器，
            //    用户点"发送"只会失败。给了 --llm-url/--llm-key/--llm-model 就装真 HTTP 适配器，
            //    AppHost 传的那三格由此在 GUI 路径上生效。
            var adapters = baseOptions.LlmAdapters;
            if (ValueOf(args, LlmUrlArgument) is { } url
                && ValueOf(args, LlmKeyArgument) is { } key
                && ValueOf(args, LlmModelArgument) is { } modelId)
            {
                adapters = [.. adapters, new DesktopLlmAdapter(
                    "desktop-remote", new OpenAiCompatibleLlmAdapter(url, modelId, key))];
                provider = "desktop-remote";
                model = modelId;
            }

            var effective = baseOptions with { LlmAdapters = adapters };
            var result = DesktopHost.StartAsync(
                WorkspaceOf(args), ConfigOf(args), effective)
                .GetAwaiter().GetResult();
            return new DesktopProjectsState(
                new DesktopStatus(WorkspaceOf(args), result.Tools, Error: null),
                DesktopProjects.CreateAsync(
                    WorkspaceOf(args), ConfigOf(args), effective, provider, model, result)
                    .GetAwaiter().GetResult());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new DesktopProjectsState(
                DesktopStatus.Failed($"{error.GetType().Name}: {error.Message}"), Projects: null);
        }
    }

    /// <summary>从命令行取工作区；没给就是当前目录。</summary>
    /// <param name="args">进程参数。</param>
    /// <returns>工作区路径（可能是相对路径——那会在启动时被拒，这里不替用户补齐）。</returns>
    /// <remarks>
    /// <b>不在这里把相对路径转成绝对路径。</b> "给了一个非绝对路径"是一个应当被看见的错误，
    /// 悄悄补成绝对路径会让用户以为 `--workspace src` 是支持的。
    /// </remarks>
    public static string WorkspaceOf(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return ValueOf(args, WorkspaceArgument) ?? Environment.CurrentDirectory;
    }

    /// <summary>从命令行取配置文件路径；没给就落在本机应用数据目录。</summary>
    /// <param name="args">进程参数。</param>
    /// <returns>配置文件的绝对路径。</returns>
    public static string ConfigOf(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return ValueOf(args, ConfigArgument) ?? DefaultConfigPath();
    }

    /// <summary>本机的默认配置文件路径。</summary>
    /// <returns>绝对路径。</returns>
    public static string DefaultConfigPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        DefaultConfigRelativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>取自检参数的值（没给这个开关则返回 <see langword="null"/>）。</summary>
    /// <param name="args">进程参数。</param>
    /// <returns>要写入的结果文件路径；没开这个开关为 <see langword="null"/>。</returns>
    public static string? BootCheckPath(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return ValueOf(args, BootCheckArgument);
    }

    /// <summary>取工具自检的结果路径。</summary>
    /// <param name="args">进程参数。</param>
    /// <returns>路径；没给这个开关则为 <see langword="null"/>。</returns>
    public static string? ToolCheckPath(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return ValueOf(args, ToolCheckArgument);
    }

    /// <summary>跑一次装配，把结果写进文件，不起界面。</summary>
    /// <param name="args">进程参数。</param>
    /// <param name="path">结果文件路径。</param>
    /// <returns>成功为 0，失败为 1（供 CI 直接取退出码）。</returns>
    /// <remarks>
    /// <b>结果走文件而不是标准输出。</b> 这个工程是 `WinExe`，双击时没有控制台；
    /// `Console.WriteLine` 在那种情况下写进虚无，而 CI 里"什么都没打印"与"启动失败"
    /// 会长得一模一样。文件是两种场景下都成立的那一种。
    /// </remarks>
    public static int Check(IReadOnlyList<string> args, string path)
    {
        var status = Run(args);
        var text = status.HasError
            ? $"error {status.Error}{Environment.NewLine}"
            : $"ok{Environment.NewLine}workspace {status.Workspace}{Environment.NewLine}"
              + $"tools {string.Join(' ', status.Tools)}{Environment.NewLine}";

        File.WriteAllText(path, text);
        return status.HasError ? 1 : 0;
    }

    /// <summary>
    /// 在 AOT 产物上真跑三个文件工具（`C404`）：`--boot-check` 只证明核心装得起来，
    /// 而裁剪掉的成员可能只在**工具执行**时才炸。
    /// </summary>
    /// <param name="args">进程参数。</param>
    /// <param name="path">结果文件路径。</param>
    /// <returns>成功为 0，失败为 1。</returns>
    /// <remarks>
    /// <b>结果仍走文件不走标准输出。</b> 这个进程是 `WinExe`，双击时没有控制台。
    /// ⚠️ **无代理调用**：`Agent = null` ⇒ 路径交给后端自己的默认值（工作区）；
    /// 但 `AgentSession` 仍给一个稳定对象，否则"先读后写"的观测记不下来。
    /// </remarks>
    public static int ToolCheck(IReadOnlyList<string> args, string path)
    {
        ArgumentNullException.ThrowIfNull(args);
        var lines = new List<string>();
        try
        {
            var boot = DesktopHost.StartAsync(WorkspaceOf(args), ConfigOf(args)).GetAwaiter().GetResult();
            var tools = boot.Context.Get<ToolRuntime>(ToolRuntime.ServiceName)
                ?? throw new InvalidOperationException("tools service is missing");

            var name = $".dsh-tool-check-{Guid.NewGuid():N}.txt";
            var relative = name;
            File.WriteAllText(Path.Combine(boot.Workspace, name), "hello\n");
            object owner = new();
            var signal = new AbortController().Signal;

            try
            {
                RunTool(tools, "read", new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["file_path"] = relative,
                }, owner, signal, lines);

                RunTool(tools, "write", new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["file_path"] = relative,
                    ["content"] = "hello there\n",
                }, owner, signal, lines);

                RunTool(tools, "edit", new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["file_path"] = relative,
                    ["old_string"] = "there",
                    ["new_string"] = "world",
                }, owner, signal, lines);

                var final = File.ReadAllText(Path.Combine(boot.Workspace, name));
                if (!string.Equals(final, "hello world\n", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"unexpected file content after edit: {final}");
                }

                lines.Insert(0, "ok");
            }
            finally
            {
                File.Delete(Path.Combine(boot.Workspace, name));
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lines.Insert(0, $"error {error.GetType().Name}: {error.Message}");
        }

        File.WriteAllText(path, string.Join(Environment.NewLine, lines) + Environment.NewLine);
        return lines[0] == "ok" ? 0 : 1;
    }

    private static void RunTool(
        ToolRuntime tools,
        string name,
        Dictionary<string, object?> arguments,
        object owner,
        AbortSignal signal,
        List<string> lines)
    {
        var result = tools.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId($"check-{name}"), name, arguments, signal,
            AgentSession: owner)).GetAwaiter().GetResult();

        if (result is not ToolExecutionResult.Success success || success.IsError)
        {
            throw new InvalidOperationException($"{name} failed: {result}");
        }

        var definition = tools.Get(name)
            ?? throw new InvalidOperationException($"{name} definition is missing");
        var card = definition.PresentResult?.Invoke(arguments, new ToolResult([], false, success.Meta));
        lines.Add($"{name} {card?.GetType().Name ?? "no-card"}");
    }

    /// <summary>取仿真模型自检的结果路径。</summary>
    /// <param name="args">进程参数。</param>
    /// <returns>路径；没给这个开关则为 <see langword="null"/>。</returns>
    public static string? LlmCheckPath(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return ValueOf(args, LlmCheckArgument);
    }

    /// <summary>
    /// 用**真 HTTP 请求**向仿真模型服务发一句，把回显写进文件（§697）。
    /// </summary>
    /// <param name="args">进程参数。</param>
    /// <param name="path">结果文件路径。</param>
    /// <returns>成功为 0，失败为 1。</returns>
    public static int LlmCheck(IReadOnlyList<string> args, string path)
    {
        ArgumentNullException.ThrowIfNull(args);
        var lines = new List<string>();
        try
        {
            var url = ValueOf(args, LlmUrlArgument)
                ?? throw new InvalidOperationException($"missing {LlmUrlArgument}");
            var key = ValueOf(args, LlmKeyArgument)
                ?? throw new InvalidOperationException($"missing {LlmKeyArgument}");
            var model = ValueOf(args, LlmModelArgument)
                ?? throw new InvalidOperationException($"missing {LlmModelArgument}");

            const string provider = "sim";
            var boot = DesktopHost.StartAsync(
                WorkspaceOf(args),
                ConfigOf(args),
                new DesktopHostOptions
                {
                    LlmAdapters = [new DesktopLlmAdapter(
                        provider, new OpenAiCompatibleLlmAdapter(url, model, key))],
                }).GetAwaiter().GetResult();

            var agents = boot.Context.Get<AgentRegistry>(AgentRegistry.ServiceName)
                ?? throw new InvalidOperationException("agents is not mounted");
            var handle = agents.CreateAsync(boot.Context, new CreateAgentOptions
            {
                SessionId = new SessionId("desk-llm-check"),
                AgentOptions = new AgentOptions { Provider = provider, Model = model },
            }).GetAwaiter().GetResult();

            var events = new List<string>();
            using var subscription = boot.Context.On(
                AgentEventNames.AssistantStream,
                wire =>
                {
                    if (wire[0] is AgentAssistantStreamPayload payload
                        && payload.Frame is AssistantStreamFrame.Delta delta
                        && delta.Chunk is TextDeltaChunk text)
                    {
                        events.Add(text.Text);
                    }

                    return null;
                });

            handle.Agent.Followup(Messages.CreateUserMessage([new TextBlock("say hello")]));
            handle.Agent.WhenIdleAsync().GetAwaiter().GetResult();

            var reply = string.Concat(events);
            if (string.IsNullOrEmpty(reply))
            {
                throw new InvalidOperationException("the simulated model returned no text delta");
            }

            lines.Add("ok");
            lines.Add($"model {model}");
            lines.Add($"reply {reply}");
            // 帧数要看得见：只回显拼好的文本，无法区分"真流式"与"攒整条再切一帧"。
            lines.Add($"frames {events.Count}");
            handle.Dispose().GetAwaiter().GetResult();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lines.Add($"error {error.GetType().Name}: {error.Message}");
        }

        File.WriteAllText(path, string.Join(Environment.NewLine, lines) + Environment.NewLine);
        return lines[0] == "ok" ? 0 : 1;
    }

    /// <summary>取 `--name value` 或 `--name=value` 的值。</summary>
    /// <param name="args">进程参数。</param>
    /// <param name="name">参数名（含前导 `--`）。</param>
    /// <returns>值；没给则为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>两种写法都要认。</b> 上游 CLI 两种都收；桌面这边是同一个进程，用户很可能会
    /// 把已经在用的 CLI 写法直接搬过来。
    /// </remarks>
    private static string? ValueOf(IReadOnlyList<string> args, string name)
    {
        for (var index = 0; index < args.Count; index++)
        {
            var arg = args[index];
            if (string.Equals(arg, name, StringComparison.Ordinal))
            {
                return index + 1 < args.Count ? args[index + 1] : null;
            }

            var prefix = name + "=";
            if (arg.StartsWith(prefix, StringComparison.Ordinal))
            {
                return arg[prefix.Length..];
            }
        }

        return null;
    }
}
