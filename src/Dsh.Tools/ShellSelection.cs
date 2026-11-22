namespace Dsh.Tools;

/// <summary>一个可执行的 shell 配置（上游 <c>TerminalShell</c>）。</summary>
/// <param name="Path">可执行文件路径（可能是待解析的原始写法）。</param>
/// <param name="Args">启动参数。</param>
/// <param name="Name">展示名。</param>
public sealed record TerminalShell(string Path, IReadOnlyList<string> Args, string Name)
{
    /// <summary>解构以便与上游三个字段同名比较。</summary>
    /// <param name="path">路径。</param>
    /// <param name="args">参数。</param>
    /// <param name="name">展示名。</param>
    public void Deconstruct(out string path, out IReadOnlyList<string> args, out string name)
    {
        path = Path;
        args = Args;
        name = Name;
    }
}

/// <summary>执行环境的平台与默认 shell（上游 <c>TerminalEnvironment</c> 的本仓投影）。</summary>
/// <param name="Platform">平台：<c>posix</c> 或 <c>windows</c>。</param>
/// <param name="DefaultShell">环境声明的默认 shell；缺席时按平台兜底。</param>
public sealed record TerminalEnvironment(string Platform, string? DefaultShell = null);

/// <summary>
/// 可执行文件解析不到（上游 <c>SubprocessExecutableNotFoundError</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 它必须是一个**可区分**的类型，而不是普通异常。</b>
/// <see cref="ShellSelection.DiscoverAsync"/> 只对这一种失败"忽略并继续"，
/// 其余失败（传输中断等）必须向上抛——把两者混成一种会让"某个候选不可用"
/// 悄悄吃掉"整个 provider 挂了"。
/// </remarks>
public sealed class SubprocessExecutableNotFoundException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">诊断文本。</param>
    public SubprocessExecutableNotFoundException(string message) : base(message)
    {
    }

    /// <summary>创建带内部异常的实例。</summary>
    /// <param name="message">诊断文本。</param>
    /// <param name="innerException">原因。</param>
    public SubprocessExecutableNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// shell 选择与可执行文件校验（上游 <c>api/terminal-controller/src/shells.ts</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 校验必须走目标执行 provider。</b> 选中的 shell 最终在那个环境里跑，
/// 用本机文件系统判"存在"会在远端执行时错得无声无息。
/// <para>
/// <b>⚠️ 声明了默认 shell 却解析不到时，直接拒绝，不回落到环境默认。</b>
/// 判据专门钉这一档：`configured` 存在时**不查环境**（`terminalEnvironment` 零调用），
/// 解析失败原样抛出。静默回落会让用户以为"我的配置生效了"，而实际跑的是别的 shell。
/// </para>
/// <para>
/// <b>⚠️ 交互参数按 shell 种类分派，判据逐档钉住</b>：<c>cmd</c> → 无参数；
/// <c>pwsh</c>／<c>powershell</c> → <c>-NoLogo</c>；其余 → <c>-i</c>。
/// </para>
/// </remarks>
public static class ShellSelection
{
    /// <summary>
    /// 解析配置的 shell，或执行环境的默认 shell。
    /// </summary>
    /// <param name="environment">目标执行环境（取平台与默认 shell）。</param>
    /// <param name="resolveExecutable">把可执行名/路径解析成绝对路径；解析不到抛 <see cref="SubprocessExecutableNotFoundException"/>。</param>
    /// <param name="configured">可选的 profile，覆盖环境默认。</param>
    /// <param name="signal">解析取消。</param>
    /// <returns>一个已校验的 shell；声明了却解析不到时拒绝。</returns>
    public static async Task<TerminalShell> ResolveAsync(
        Func<CancellationToken, Task<TerminalEnvironment>> environment,
        Func<string, CancellationToken, Task<string>> resolveExecutable,
        TerminalShell? configured = null,
        CancellationToken signal = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(resolveExecutable);

        var shell = configured;
        if (shell is null)
        {
            var resolvedEnvironment = await environment(signal).ConfigureAwait(false);
            var declared = resolvedEnvironment.DefaultShell
                ?? (resolvedEnvironment.Platform == "windows" ? "cmd.exe" : "/bin/sh");
            shell = Profile(declared);
        }

        var path = await resolveExecutable(shell.Path, signal).ConfigureAwait(false);
        return shell with { Path = path };
    }

    /// <summary>按路径推出一个 shell 配置（上游 <c>profile</c>）。</summary>
    /// <param name="path">可执行路径或名字。</param>
    internal static TerminalShell Profile(string path)
    {
        var kind = ShellKind(path);
        string[] args = kind switch
        {
            "cmd" => [],
            "pwsh" or "powershell" => ["-NoLogo"],
            _ => ["-i"],
        };
        return new TerminalShell(path, args, ExecutableName(path));
    }

    /// <summary>路径的最后一段（上游 <c>executableName</c>）。</summary>
    /// <param name="path">路径。</param>
    internal static string ExecutableName(string path)
    {
        var lastSlash = path.LastIndexOf('/');
        var lastBackslash = path.LastIndexOf('\\');
        return path[(Math.Max(lastSlash, lastBackslash) + 1)..];
    }

    /// <summary>按可执行名判断 shell 种类：忽略大小写、去掉 <c>.exe</c>（上游 <c>shellKind</c>）。</summary>
    /// <param name="path">路径。</param>
    internal static string ShellKind(string path)
    {
        var name = ExecutableName(path).ToLowerInvariant();
        return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;
    }

    /// <summary>
    /// 列出"配置/环境默认"之后的可选 shell，按可执行名去重（忽略大小写与 <c>.exe</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 上游对 <c>discoverShells</c> **零判据覆盖**。</b> 本仓照落其逻辑，但**不为它新增判据、
    /// 也不声明其行为已验证**——这与 `pathFromMeta` 的口径一致（见 §476）。
    /// 实现要点：默认 shell 排第一；首选名保留最早一条；PATH 可能通过别的目录解析到同一个 shell
    /// （如合并 <c>/usr</c> 的系统上 <c>/usr/bin/bash</c> 之于 <c>/bin/bash</c>），故按名字去重而非按路径。
    /// </remarks>
    /// <param name="environment">目标执行环境。</param>
    /// <param name="resolveExecutable">可执行解析器。</param>
    /// <param name="configured">可选默认 profile。</param>
    /// <param name="candidates">允许参与选择的候选可执行名或路径。</param>
    /// <param name="signal">发现取消。</param>
    /// <returns>默认在前的已安装 shell；传输类失败向上抛。</returns>
    public static async Task<IReadOnlyList<TerminalShell>> DiscoverAsync(
        Func<CancellationToken, Task<TerminalEnvironment>> environment,
        Func<string, CancellationToken, Task<string>> resolveExecutable,
        TerminalShell? configured,
        IEnumerable<string> candidates,
        CancellationToken signal = default)
    {
        var preferred = await ResolveAsync(environment, resolveExecutable, configured, signal).ConfigureAwait(false);

        var resolved = new List<TerminalShell?>();
        foreach (var candidate in candidates)
        {
            try
            {
                resolved.Add(await ResolveAsync(
                    environment, resolveExecutable, Profile(candidate), signal).ConfigureAwait(false));
            }
            catch (SubprocessExecutableNotFoundException)
            {
                resolved.Add(null);
            }
        }

        var shells = new Dictionary<string, TerminalShell>(StringComparer.Ordinal);
        foreach (var shell in resolved.Prepend(preferred))
        {
            if (shell is null) continue;
            var kind = ShellKind(shell.Path);
            if (!shells.ContainsKey(kind)) shells.Add(kind, shell);
        }

        return [.. shells.Values];
    }
}
