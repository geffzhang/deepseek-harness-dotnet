using System.Text.RegularExpressions;

namespace Dsh.Tools;

/// <summary>
/// 结构化 runner 失败规则：非零退出 + 可选退出码闸门 + 某行 stderr 上的致命签名。
/// </summary>
/// <remarks>
/// 一比一上游 <c>RunnerFailureRule</c>（<c>sandbox/src/index.ts</c>）。
/// <c>informationalLines</c> 按**整行精确相等**排除（大小写不敏感），
/// <c>fatalSignatures</c> 按**子串**匹配；两者不是同一种比较，不能合并。
/// </remarks>
public sealed record RunnerFailureRule(
    IReadOnlyList<int>? AllowedExitCodes,
    IReadOnlyList<string> FatalSignatures,
    IReadOnlyList<string>? InformationalLines = null);

/// <summary>保留下来做基础设施错误明细的原始 stderr 行。</summary>
public sealed record RunnerFailureMatch(string Detail);

/// <summary>
/// 一次 spawn 拒绝的可观测字段。
/// </summary>
/// <remarks>
/// <b>⚠️ 形状差：上游的 <c>unknown</c> 属性对象在这里是强类型记录。</b>
/// 上游用 <c>Object.assign(new Error(...), { code, syscall, path })</c> 造出带任意类型字段的错误；
/// 本仓没有「给异常挂任意属性」的约定，也不该让诊断函数去反射任意对象。
/// 字段用 <see cref="object"/> 而不是 <see cref="string"/> 是有意的：
/// 判据要能造 <c>code: 2</c>／<c>path: 1</c> 这种**非字符串**的失败，
/// 那是「拒绝把不可信字段当成证据」的一部分。
/// </remarks>
public sealed record RunnerSpawnError(object? Code, object? Path, object? Syscall);

/// <summary>
/// 平台无关的沙箱 runner 诊断：把观察到的失败归因到「启动器本身」还是「普通命令」。
/// </summary>
/// <remarks>
/// 这一层只做**归因**，不做处置：它不决定要不要放行、也不改 stderr。
/// 调用方拿 <see cref="RunnerFailureMatch.Detail"/> 拼基础设施错误明细。
/// </remarks>
public static class SandboxDiagnostics
{
    /// <summary>已经被证明标识「可执行文件解析／执行权限失败」的 Node 本地 spawn 码。</summary>
    private static readonly HashSet<string> ExecutableSpawnCodes = new(StringComparer.Ordinal) { "EACCES", "ENOENT" };

    /// <summary>
    /// 调用方自有的 spawn cwd 能否进入。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 形状差：只判「存在且是目录」。</b> 上游还做 <c>accessSync(path, X_OK)</c>；
    /// POSIX 的 execute 权限位在 Windows 没有对等语义，而本片判据只钉
    /// 「cwd 不存在」与「cwd 是文件」两种情形。X_OK 那一半等真 spawn 面落地后再按平台补。
    /// 这个检查发生在归因时、不与 spawn 原子化：并发替换路径可能改变归因，
    /// 但**不会**让一个未受限的执行被误判成受限。
    /// </remarks>
    private static bool IsUsableWorkdir(string workdir)
    {
        try
        {
            return Directory.Exists(workdir);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 只在「独立的 cwd 可用性检查」排除歧义之后，把 Node 的 ENOENT/EACCES 归因到 argv[0]。
    /// </summary>
    /// <param name="error">原始 spawn 拒绝。</param>
    /// <param name="runnerProgram">provider 的 argv[0]——真正建立沙箱的那个可执行文件。</param>
    /// <param name="workdir">调用方自有的 spawn cwd，单独检查是否可用。</param>
    /// <returns>这次拒绝是否带有「runner 可执行文件专属」的证据。</returns>
    /// <remarks>
    /// 必须**同时**排除 cwd 歧义与 argv[0] 误认：
    /// - cwd 不可用时，ENOENT 可能说的是工作目录，不是 runner；
    /// - 给出的 error path 必须**正好**是 runnerProgram，否则不能把别人的缺失算到 runner 头上；
    /// - 没有 path 时只能靠 syscall 里那个完整的 <c>spawn &lt;program&gt;</c> 指名。
    /// </remarks>
    public static bool IsRunnerSpawnFailure(object? error, string? runnerProgram, string workdir)
    {
        if (runnerProgram is null || !IsUsableWorkdir(workdir)) return false;
        if (error is not RunnerSpawnError failure) return false;

        if (failure.Code is not string code || !ExecutableSpawnCodes.Contains(code)) return false;
        if (failure.Syscall is not string syscall) return false;

        var exactSyscall = $"spawn {runnerProgram}";
        if (failure.Path is null) return syscall == exactSyscall;
        if (failure.Path is not string path || path.Length == 0 || path != runnerProgram) return false;
        return syscall == "spawn" || syscall == exactSyscall;
    }

    /// <summary>
    /// 把一次已结算的进程对照所选后端的规则分类。
    /// </summary>
    /// <param name="exitCode">进程退出码；<see langword="null"/> 表示被信号终止。</param>
    /// <param name="stderr">收集到的 stderr，原样保留。</param>
    /// <param name="rules">当前 wrap 的结构化 runner 失败规则。</param>
    /// <returns>第一条匹配的致命行；证据不足时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 三条闸门缺一不可：非零退出、可选的退出码闸门、**排除信息行之后**的致命签名。
    /// 空白签名（<c>''</c>／<c>' '</c>／<c>'\t'</c>）必须丢掉——否则任何非空 stderr 行都会命中，
    /// 于是「退出码 125 + 一行无害通知」被当成沙箱基础设施故障。
    /// 但丢掉空白签名时**不能**把整条规则一起丢掉：旁边那条有效签名仍然要生效。
    /// </remarks>
    public static RunnerFailureMatch? ClassifyRunnerFailure(
        int? exitCode,
        string stderr,
        IReadOnlyList<RunnerFailureRule> rules)
    {
        if (exitCode is null or 0) return null;

        // JS 的 /\r?\n/ 保留空行；Regex.Split 与之逐位一致（不能用 RemoveEmptyEntries）。
        var lines = Regex.Split(stderr, "\r?\n");
        foreach (var rule in rules)
        {
            if (rule.AllowedExitCodes is not null && !rule.AllowedExitCodes.Contains(exitCode.Value)) continue;

            var informational = new HashSet<string>(
                (rule.InformationalLines ?? []).Select(line => line.ToLowerInvariant()),
                StringComparer.Ordinal);
            var fatal = (rule.FatalSignatures ?? [])
                .Where(signature => signature.Trim().Length > 0)
                .Select(signature => signature.ToLowerInvariant())
                .ToArray();

            foreach (var line in lines)
            {
                var lowered = line.ToLowerInvariant();
                if (informational.Contains(lowered)) continue;
                if (fatal.Any(signature => lowered.Contains(signature, StringComparison.Ordinal)))
                {
                    // 返回**原始行**，不是小写后的那一行：明细要给人看。
                    return new RunnerFailureMatch(line);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 非零退出且 stderr 命中大小写不敏感的签名子串。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="ClassifyRunnerFailure"/> 的区别：这里没有信息行排除、没有退出码闸门，
    /// 是各后端 denial DIALECT 的**共享**匹配器。
    /// </remarks>
    public static bool MatchesSignature(int? exitCode, string stderr, IReadOnlyList<string> signatures)
    {
        if (exitCode is null or 0) return false;
        var lowered = stderr.ToLowerInvariant();
        return signatures.Any(signature => lowered.Contains(signature.ToLowerInvariant(), StringComparison.Ordinal));
    }
}
