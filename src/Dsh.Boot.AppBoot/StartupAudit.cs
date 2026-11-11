using System.Globalization;
using System.Text;
using Dsh.Loader;

namespace Dsh.Boot.AppBoot;

/// <summary>一个条目的失败形态：抛了，或者在等服务。</summary>
/// <remarks>
/// <b><see cref="Error"/> 是 <see cref="object"/> 而不是 <see cref="Exception"/></b>：
/// 上游这里装的是 fiber 抛出的任意值（可能是字符串、可能是 <c>42</c>），
/// 而渲染器对非异常值的处理是 <c>String(value)</c>——把它收窄成异常会丢掉一整类输入。
/// </remarks>
public sealed class StartupOutcome : IDiagnosticObject
{
    private StartupOutcome(bool pending, object? error, string? phase, IReadOnlyList<string> missing)
    {
        IsPending = pending;
        Error = error;
        Phase = phase;
        Missing = missing;
    }

    /// <summary>是不是"在等服务"。</summary>
    public bool IsPending { get; }

    /// <summary>失败值（非 pending 时有意义）。</summary>
    public object? Error { get; }

    /// <summary>失败发生在哪一步（可选）。</summary>
    public string? Phase { get; }

    /// <summary>缺的服务名（pending 时有意义）。</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>抛了。</summary>
    public static StartupOutcome Failed(object? error, string? phase = null) => new(false, error, phase, []);

    /// <summary>在等服务。</summary>
    public static StartupOutcome Pending(IReadOnlyList<string> missing) => new(true, null, null, missing);

    /// <summary>诊断里的样子：两种形态各自只带自己那几个键（上游 <c>{ kind, error }</c> / <c>{ kind, missing }</c>）。</summary>
    IEnumerable<KeyValuePair<string, object?>> IDiagnosticObject.DiagnosticObject
    {
        get
        {
            yield return new("kind", IsPending ? "pending" : "failed");
            if (Phase is not null) yield return new("phase", Phase);
            if (IsPending)
            {
                yield return new("missing", Missing);
            }
            else
            {
                yield return new("error", Error);
            }
        }
    }
}

/// <summary>一个没有激活的条目。</summary>
public sealed record InactiveEntry(IActivationAuditEntry Entry, StartupOutcome Outcome);

/// <summary>挂在 <see cref="StartupError"/> 上的每个条目的元数据。</summary>
/// <remarks>
/// <b>不持有 <c>Context</c> 与 <c>Fiber</c></b>：这个对象会被 <c>boot</c> 在拆掉启动树之后
/// 继续留在错误上（上游注释写死了这一点），留着运行时对象等于把拆掉的树拽住。
/// </remarks>
public sealed record StartupEntryDiagnostic(
    string Id,
    string Module,
    bool Required,
    int? FiberState,
    StartupOutcome Outcome) : IDiagnosticObject
{
    /// <summary>诊断里的样子；<c>fiberState</c> 没取到时**不写这个键**（上游那个字段恒有值）。</summary>
    IEnumerable<KeyValuePair<string, object?>> IDiagnosticObject.DiagnosticObject
    {
        get
        {
            yield return new("id", Id);
            yield return new("module", Module);
            yield return new("required", Required);
            if (FiberState is { } state) yield return new("fiberState", state);
            yield return new("outcome", Outcome);
        }
    }
}

/// <summary>启动审计失败。</summary>
/// <remarks>
/// <para>
/// 上游的 <c>entries</c> 与 <c>startup</c> 都是 <b>不可枚举属性</b>（<c>defineProperties(…, {enumerable:false})</c>），
/// 于是 <c>util.inspect</c> 在默认深度下<b>不打印它们</b>，而 <c>showHidden</c> 时才打印。
/// C# 没有 <c>inspect</c>，对应物是 <see cref="Exception.ToString"/>：
/// 它只打印消息与栈、不打印数据属性，所以"普通检查里看不到、诊断里看得到"这条**自动成立**——
/// 判据就写在"<see cref="ToString"/> 里没有 <see cref="Entries"/> 的内容"上，而不是写成恒真。
/// </para>
/// <para>
/// 上游还有一页 <c>startup</c>（根配置路径 ＋ 启动日志），由 <c>boot</c> 在<b>拆树之后</b>挂上来。
/// 那条顺序是契约：拆树期间插件的异步清理还会写日志，先挂就等于把这些记录切掉
/// （<see cref="Startup"/> 的 remarks）。
/// </para>
/// <para>
/// <b>两页在诊断里都带方括号。</b> 上游把 <c>entries</c> 与 <c>startup</c> 定义成不可枚举属性，
/// <c>util.inspect</c> 于是把它们写成 <c>[entries]</c> / <c>[startup]</c>（**小写**——那两页的名字
/// 就是属性名）。本仓由 <see cref="IDiagnosticMembers"/> 承担同一件事，<b>下标顺序照 Node 实测</b>：
/// <c>[startup]</c> 在 <c>[entries]</c> 之前。
/// </para>
/// </remarks>
public sealed class StartupError : Exception, IDiagnosticMembers
{
    /// <summary>建一个启动失败。</summary>
    public StartupError(string message, IReadOnlyList<StartupEntryDiagnostic> entries)
        : base(message, CauseOf(entries)) => Entries = entries;

    /// <summary>每个未激活条目的元数据。</summary>
    public IReadOnlyList<StartupEntryDiagnostic> Entries { get; }

    /// <summary>根配置路径与本次启动收集到的告警/错误；由启动器在拆树之后挂上来。</summary>
    /// <remarks>
    /// <para>
    /// <b>可写且可空，是因为它只在 <c>boot</c> 的 <c>catch</c> 里才有值。</b> 上游把它声明成
    /// 可选属性（<c>startup?: {...}</c>），把"填它"这一步留给启动器；构造时不可能知道
    /// 根配置路径，也不知道这次启动攒了哪些日志。
    /// </para>
    /// <para>
    /// <b>不参与 <see cref="Exception.ToString"/>。</b> 与 <see cref="Entries"/> 同理：
    /// 普通检查打不出它，只有诊断工具显式读它。
    /// </para>
    /// </remarks>
    public StartupDiagnostic? Startup { get; set; }

    /// <summary>诊断里那两页（<c>[startup]</c> 在前，与上游实测同）。</summary>
    /// <remarks>
    /// <b><c>Startup</c> 缺席时整页不写</b>：它在 <c>boot</c> 的 <c>catch</c> 里才被挂上，
    /// 有些失败根本没有走到那一步。写一个 <c>null</c> 会让读者以为"这一页是空的"。
    /// </remarks>
    IEnumerable<KeyValuePair<string, object?>> IDiagnosticMembers.DiagnosticMembers
    {
        get
        {
            if (Startup is not null) yield return new("startup", Startup);
            yield return new("entries", Entries);
        }
    }

    /// <summary>把失败值收成一条 cause 链；没有失败值时为 <see langword="null"/>。</summary>
    /// <remarks>
    /// 上游是 <c>new AggregateError(failures, 'Plugin activation failures')</c>，<b>任意值都收</b>；
    /// <see cref="AggregateException"/> 只收 <see cref="Exception"/>，于是非异常的那些
    /// 只能留在 <see cref="StartupEntryDiagnostic.Outcome"/> 里（差异见 <c>C202</c>）。
    /// </remarks>
    private static Exception? CauseOf(IReadOnlyList<StartupEntryDiagnostic> entries)
    {
        var exceptions = new List<Exception>();
        foreach (var entry in entries)
        {
            if (!entry.Outcome.IsPending && entry.Outcome.Error is Exception failure)
            {
                exceptions.Add(failure);
            }
        }

        return exceptions.Count == 0
            ? null
            : new ActivationAggregateException("Plugin activation failures", exceptions);
    }
}

/// <summary>一条"聚合了多个激活失败"的异常，**消息就是给定的那一句**。</summary>
/// <remarks>
/// <b>不直接用 <see cref="AggregateException"/> 的带消息构造：它会把每个内层消息追加进自己的
/// <c>Message</c></b>——<c>new AggregateException("activation failed", leaf, leaf).Message</c>
/// 是 <c>"activation failed (leaf failure) (leaf failure)"</c>。上游的 <c>AggregateError</c>
/// 保留传入的那句，多出来的括号会污染用户看得见的那段诊断，也会让"同一个失败只出现一次"的
/// 判据数出三份。消息因此在这里被钉住。
/// </remarks>
internal sealed class ActivationAggregateException : AggregateException
{
    private readonly string _message;

    public ActivationAggregateException(string message, IEnumerable<Exception> failures)
        : base(message, failures) => _message = message;

    /// <inheritdoc />
    public override string Message => _message;
}

/// <summary>把未激活的条目渲染成人可读的几段文字。</summary>
public static class ActivationText
{
    /// <summary>渲染一次激活失败：本身、cause 链、聚合成员，每个异常只出现一次。</summary>
    /// <param name="error">失败值；非异常值按 <c>String(value)</c> 渲染。</param>
    /// <param name="stacks">是否带栈。重载那条走 <see langword="false"/>。</param>
    public static string Describe(object? error, bool stacks = true)
    {
        var parts = new List<string>();
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        Visit(error, stacks, parts, seen);
        return string.Join('\n', parts);
    }

    private static void Visit(object? value, bool stacks, List<string> parts, HashSet<Exception> seen)
    {
        if (value is not Exception error)
        {
            parts.Add(ScalarText(value));
            return;
        }

        if (!seen.Add(error))
        {
            return;
        }

        parts.Add(stacks ? Stacked(error) : Head(error));

        if (error.InnerException is { } cause)
        {
            Visit(cause, stacks, parts, seen);
        }

        if (error is AggregateException aggregate)
        {
            foreach (var member in aggregate.InnerExceptions)
            {
                Visit(member, stacks, parts, seen);
            }
        }
    }

    /// <summary>带栈的那一路：**没有栈时只剩消息**（与上游 <c>stack ?? message</c> 同）。</summary>
    /// <remarks>
    /// 栈里的换行统一成 <c>\n</c>：JS 的栈恒用 <c>\n</c>，而 .NET 在 Windows 上是 <c>\r\n</c>。
    /// 不归一化的话，<c>Startup</c> 那段按 <c>\n</c> 切开之后每行末尾都留一个 <c>\r</c>。
    /// </remarks>
    private static string Stacked(Exception error) =>
        error.StackTrace is { } stack
            ? $"{Head(error)}\n{stack.Replace("\r\n", "\n", StringComparison.Ordinal)}"
            : error.Message;

    /// <summary>不带栈的那一路：上游是 <c>String(value)</c>。</summary>
    private static string Head(Exception error) => $"{error.GetType().Name}: {error.Message}";

    /// <summary>非异常值的文本。</summary>
    /// <remarks>
    /// <b>这里不加引号</b>，而 <c>FailLoudDiagnostic</c> 给字符串加单引号——两个渲染器对同一份输入
    /// 输出不同，两个都是照上游抄的（那边是 <c>util.inspect</c>，这边是 <c>String()</c>）。
    /// 布尔值也按 JS 写成小写：<c>String(true)</c> 是 <c>true</c>，而
    /// <see cref="Convert.ToString(bool)"/> 给 <c>True</c>。
    /// </remarks>
    private static string ScalarText(object? value) => value switch
    {
        null => "null",
        bool flag => flag ? "true" : "false",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
    };

    /// <summary>一个失败条目的明细，前面的"哪一步"可有可无。</summary>
    public static string FailureDetail(StartupOutcome outcome, bool stacks = true) =>
        $"{(outcome.Phase is null ? "" : $"{outcome.Phase}: ")}{Describe(outcome.Error, stacks)}";

    /// <summary>一个条目的单行说明：<c>id (module): 明细</c>。</summary>
    public static string Inactive(IActivationAuditEntry entry, StartupOutcome outcome, bool stacks = true)
    {
        var detail = !outcome.IsPending
            ? FailureDetail(outcome, stacks)
            : $"pending (waiting for {(outcome.Missing.Count == 1 ? "service" : "services")}: {MissingText(outcome.Missing)})";

        return $"{entry.Id} ({entry.Module}): {detail}";
    }

    /// <summary>重载用的那份：不带栈。它会被 Web UI 与 agent 读，所以只留消息。</summary>
    public static string Reload(InactiveEntry failure) => Inactive(failure.Entry, failure.Outcome, stacks: false);

    /// <summary>可选条目失败时的那一条告警。</summary>
    public static string Warning(string binName, IReadOnlyList<InactiveEntry> failures, bool stacks = true)
    {
        var noun = failures.Count == 1 ? "entry" : "entries";
        var lines = string.Join('\n', failures.Select(failure => Inactive(failure.Entry, failure.Outcome, stacks)));
        return $"{FormattableString.Invariant($"{binName}: warning: {failures.Count} {noun} did not activate")}\n{lines}\n";
    }

    /// <summary>必需条目失败时的那份诊断：失败一段、等服务一段。</summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="failures">全部未激活条目（**含可选**，上游注释写死了它们也进这份诊断）。</param>
    /// <param name="required">其中哪些是必需的。</param>
    public static string Startup(
        string binName,
        IReadOnlyList<InactiveEntry> failures,
        IReadOnlySet<IActivationAuditEntry> required)
    {
        var lines = new List<string>
        {
            FormattableString.Invariant(
                $"{binName}: startup failed: {required.Count} required {(required.Count == 1 ? "plugin" : "plugins")} did not activate"),
        };

        Label label = entry =>
            $"{entry.Id}{(required.Contains(entry) ? " (required)" : "")}";

        var failed = failures.Where(failure => !failure.Outcome.IsPending).ToList();
        var pending = failures.Where(failure => failure.Outcome.IsPending).ToList();

        // 必需的一律排在前面；OrderBy 在 .NET 上是稳定排序，与上游的 sort 同。
        pending = [.. pending.OrderBy(failure => required.Contains(failure.Entry) ? 0 : 1)];

        if (failed.Count > 0)
        {
            lines.Add("");
            lines.Add(FormattableString.Invariant($"Failed plugins ({failed.Count}):"));
            foreach (var failure in failed)
            {
                lines.Add($"  {label(failure.Entry)}");
                lines.Add($"    Package: {failure.Entry.Module}");
                foreach (var line in FailureDetail(failure.Outcome).Split('\n'))
                {
                    lines.Add($"    {line}");
                }
            }
        }

        if (pending.Count > 0)
        {
            var width = Math.Max("Plugin".Length, pending.Max(failure => label(failure.Entry).Length)) + 2;
            var heading = "Plugin".PadRight(width);
            lines.Add("");
            lines.Add(FormattableString.Invariant($"Plugins waiting for services ({pending.Count}):"));
            lines.Add($"  {heading}Missing services");
            foreach (var failure in pending)
            {
                lines.Add($"  {label(failure.Entry).PadRight(width)}{MissingText(failure.Outcome.Missing)}");
            }
        }

        return string.Join('\n', lines);
    }

    private delegate string Label(IActivationAuditEntry entry);

    /// <summary>缺的服务名列表；空的时候写 <c>unknown</c>（上游 <c>|| 'unknown'</c>）。</summary>
    private static string MissingText(IReadOnlyList<string> missing) =>
        missing.Count == 0 ? "unknown" : string.Join(", ", missing);
}

/// <summary>启动审计：哪些条目没起来，以及这算不算启动失败。</summary>
public static class StartupAudit
{
    /// <summary>条目 id 在表里就定义"这是一个能用的 DSH 应用"。</summary>
    /// <remarks>
    /// <b>缺了或禁用了都不影响启动</b>，只有"列在这里、而且启用着、却没起来"才算。
    /// 这张表是全局的而不是 profile 元数据（上游注释写死了这一点）。
    /// </remarks>
    public static IReadOnlySet<string> RequiredStartupEntryIds { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "agent-loop",
        "webserver",
        "web-runtime",
        "modules",
        "connection",
        "headless-runner",
        "acp",
        "sdk-jsonrpc-server",
    };

    // Cordis 的 FiberState 数值（`packages/client/web/src/loader-status.ts` 同源）。
    private const int Pending = 0;
    private const int Active = 2;
    private const int Failed = 3;
    private const int Disposed = 4;

    /// <summary>收集没有激活的条目。</summary>
    /// <param name="source">已经稳定的树。</param>
    /// <param name="importNow">
    /// 对"没有 fiber"的条目要不要真的再解析一次模块。为假时一律报 <c>failed to import</c> 而不带那个错。
    /// </param>
    public static async Task<IReadOnlyList<InactiveEntry>> InactiveAsync(
        IActivationAuditSource source,
        bool importNow = true)
    {
        ArgumentNullException.ThrowIfNull(source);

        var failures = new List<InactiveEntry>();
        foreach (var entry in source.AuditEntries())
        {
            try
            {
                if (entry.Disabled)
                {
                    continue;
                }
            }
            catch (Exception error)
            {
                failures.Add(new InactiveEntry(entry, StartupOutcome.Failed(error, "disabled expression failed")));
                continue;
            }

            if (!entry.HasFiber || entry.FiberState == Disposed)
            {
                object? importError = null;
                if (importNow)
                {
                    try
                    {
                        await entry.ImportAsync().ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        importError = error;
                    }
                }

                failures.Add(new InactiveEntry(
                    entry,
                    importError is null
                        ? StartupOutcome.Failed(entry.HasFiber
                            ? FormattableString.Invariant($"fiber state {entry.FiberState}")
                            : "failed to import")
                        : StartupOutcome.Failed(importError, "failed to import")));
                continue;
            }

            var state = entry.FiberState;
            if (state == Active)
            {
                continue;
            }

            if (state == Failed)
            {
                try
                {
                    await entry.AwaitAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    failures.Add(new InactiveEntry(entry, StartupOutcome.Failed(error)));
                }

                continue;
            }

            if (state == Pending)
            {
                var missing = entry.Inject.Keys.Where(name => entry.GetService(name) is null).ToList();
                failures.Add(new InactiveEntry(entry, StartupOutcome.Pending(missing)));
                continue;
            }

            failures.Add(new InactiveEntry(
                entry,
                StartupOutcome.Failed(FormattableString.Invariant($"fiber state {state}"))));
        }

        return failures;
    }

    /// <summary>对一棵稳定的树施加启动策略。</summary>
    /// <param name="source">已经稳定的树。</param>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="warn">可选条目失败的告警去处；默认写 stderr。</param>
    /// <param name="bootstrapInclude">
    /// 那个承载根配置的 Include 条目。上游从一张影子表 `bootstrapIncludes.get(ctx)` 里取，
    /// 而那张表是 `mountRootInclude` 建的（还没移植）⇒ 这里改成显式参数（`C201`）。
    /// 它在这一层是**必需**的：根配置读不出来必须是致命错误，不能算"一个可选插件没起来"。
    /// </param>
    /// <exception cref="StartupError">有必需条目没激活，或禁用表达式抛了。</exception>
    public static async Task AuditAsync(
        IActivationAuditSource source,
        string binName,
        Action<string>? warn = null,
        IActivationAuditEntry? bootstrapInclude = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(binName);

        warn ??= line => Console.Error.Write(line);

        var failures = await InactiveAsync(source).ConfigureAwait(false);

        // ⚠️ **§366 / `C196` 结账**：把已经折进启动诊断的失败原因按引用登记，
        // 覆盖"这次审计结束之前"的那段窗口。上游在 `collectInactiveEntries` 末尾
        // `await observeLoaderRejectionCheckpoint(rejectionReasons)`，让进程守卫能
        // 合并这些被 Loader 派生并丢掉的 rejected promise；本仓用 `using` 租约表达
        // 同一个边界（返回或抛 `StartupError` 时都会释放），见
        // `AssembledActivationRejections` 的类型注释。
        using var assembled = AssembledActivationRejections.Retain(
            failures.Select(failure => failure.Outcome.Error));

        var required = failures
            .Select(failure => failure.Entry)
            .Where(entry => ReferenceEquals(entry, bootstrapInclude) || RequiredStartupEntryIds.Contains(entry.Id))
            // 默认比较器就是引用相等：`EntryAudit` 是普通类，没有值相等。
            // 这条集合的用途是"这几行是必需的"，值相等会把"两行恰好 id 相同"
            // 当成同一行（组内子行与顶层行可以撞 id）。
            .ToHashSet();

        if (required.Count > 0)
        {
            throw new StartupError(
                ActivationText.Startup(binName, failures, required),
                [.. failures.Select(failure => new StartupEntryDiagnostic(
                    failure.Entry.Id,
                    failure.Entry.Module,
                    required.Contains(failure.Entry),
                    failure.Entry.HasFiber ? failure.Entry.FiberState : null,
                    failure.Outcome))]);
        }

        if (failures.Count > 0)
        {
            warn(ActivationText.Warning(binName, failures));
        }
    }
}
