namespace Dsh.Cmdline;

/// <summary>解析的两类结局：一个有意义的调用，或者"打印过东西、该退出了"。</summary>
/// <remarks>
/// <para>
/// <b>退出码是返回值，不是 <see cref="Environment.Exit(int)"/>。</b> 上游是
/// <c>return process.exit(code)</c>；本仓若照抄，解析器就无法被用例驱动——
/// 一次"期望它退 1"的断言会把测试进程杀掉。所以把结局做成返回值，
/// 由启动器决定要不要真的退（B4 的 `apps/cli` 那一层）。
/// </para>
/// <para>
/// <b>这里是 <c>union</c>，不是 <c>abstract record</c>。</b> 本类型没有任何成员、没有共享行为，
/// 存在的唯一目的就是"把这三种结局分组，让消费方按情形分别处理"——正是 C# 15 联合文档里那句
/// "如果只用接口或抽象类来分组类型进行模式匹配，联合会给你穷尽检查"所指的场合。
/// 换成联合之后，漏掉一支的 <c>switch</c> **表达式**是编译错误（<c>CS8509</c>），
/// 而不再是运行期才发现的 `default` 分支。清单本身由
/// <c>Dsh.Architecture.Tests.UnionShapeTests</c> 按元数据钉住。
/// </para>
/// <para>
/// <b>代价一条，写在这里：</b> 联合是值类型，<c>default</c> 的 <see cref="Value"/> 是
/// <see langword="null"/>。所以每个 <c>switch</c> 表达式都要有 <c>null</c> 臂
/// （写 <c>null</c> 而不是 <c>_</c>——丢弃臂会把"以后新增一种结局"的报警一起丢掉）。
/// </para>
/// </remarks>
public union DshParseResult(DshParseResult.Invocation, DshParseResult.Exit)
{
    /// <summary>解析出的一次调用。</summary>
    /// <param name="Value">调用本身。</param>
    public sealed record Invocation(DshInvocation Value);

    /// <summary>已经把该打印的东西打印完了，进程应当以这个码退出。</summary>
    /// <param name="Code">退出码。</param>
    public sealed record Exit(int Code);
}

/// <summary>解析器唯一的输出通道（帮助、版本、错误文案都从这里出去）。</summary>
/// <remarks>
/// <b>为什么是接缝而不是直接写 <see cref="Console"/>。</b> 语料要对 <c>stdout</c>/<c>stderr</c>
/// 逐字节比对；直接写进程流的话，一条用例只能靠重定向进程来观察，而 415 条语料不可能一条一个进程。
/// 这也是 B4 判据⑤（输出通道为纯文本 LF、无 ANSI/装饰）的落点：谁是通道，就在谁那里判。
/// </remarks>
public interface IDshOutput
{
    /// <summary>写 <c>stdout</c>。</summary>
    /// <param name="text">要写的文本（已经含换行）。</param>
    void WriteOut(string text);

    /// <summary>写 <c>stderr</c>。</summary>
    /// <param name="text">要写的文本（已经含换行）。</param>
    void WriteErr(string text);
}

/// <summary>把输出通道接到两个 <see cref="TextWriter"/> 上的实现。</summary>
/// <param name="Standard">标准输出。</param>
/// <param name="Error">标准错误。</param>
public sealed class TextWriterDshOutput(TextWriter Standard, TextWriter Error) : IDshOutput
{
    /// <inheritdoc />
    public void WriteOut(string text) => Standard.Write(text);

    /// <inheritdoc />
    public void WriteErr(string text) => Error.Write(text);
}

/// <summary>启动器的参数解析（上游 <c>apps/cli/src/args.ts</c> 的 <c>parseDshArgs</c>）。</summary>
/// <remarks>
/// <para>
/// <b>核心规则只有一条：启动器的选项在前，遇到第一个它不认识的 token 就停，剩下的原样交付。</b>
/// 这一条让被启动的应用拥有自己的 <c>-h</c>：`dsh web -h` 打的是 web 应用的帮助，
/// 因为 <c>-h</c> 对启动器来说是"不认识的 token"。
/// </para>
/// <para>
/// <b>选项的值就是下一个 token，无论它长什么样。</b> `--profile --dump-config` 把
/// `"--dump-config"` 当作 profile 名（实测如此），"缺值"只在**末尾没有下一个 token**时发生。
/// 这一条与直觉相反，是本层最容易实现错的地方。
/// </para>
/// <para>
/// <b>`--profile` 只能选一次，`--from-default-profile` 后写覆盖前写。</b> 两者不对称是上游刻意的：
/// 前者决定"启动哪个 profile"，重复一定是用户搞错了；后者只是"从哪个模板重建"，后一个才是本意。
/// </para>
/// <para>
/// <b>本层不做的事：</b> 不读 profile、不查文件、不判断 profile 是否存在。它只把 argv 分类，
/// 所以 `dsh nosuchprofile` 在这里是合法的，会在启动时失败。
/// </para>
/// </remarks>
public static class DshArgs
{
    /// <summary>启动器的退出码：只有 0（正常/打印后退出）与 1（用法错误）。</summary>
    private const int UsageError = 1;

    /// <summary>把 argv 解析成一次调用，或在打印之后返回退出码。</summary>
    /// <param name="argv">Node 二进制与脚本名之后的参数。</param>
    /// <param name="version">`--version` 要打印的版本串。</param>
    /// <param name="output">帮助、版本与错误文案的去处。</param>
    /// <param name="manageDesktopProfile">
    /// 是否允许 Desktop 的安装载体管理它保留的那个 profile 的插件（上游同名的第三个参数）。
    /// **只在 <c>plugin</c> 分支起作用**：根命令对 `desktop` 一律拒绝，不看这个开关。
    /// </param>
    /// <returns>解析结局。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    public static DshParseResult Parse(
        IReadOnlyList<string> argv,
        string version,
        IDshOutput output,
        bool manageDesktopProfile = false)
    {
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(output);

        // 上游先看 argv[0] 是不是 `plugin`：是就整体换成子命令解析（简写展开也不做）。
        if (argv.Count > 0 && string.Equals(argv[0], "plugin", StringComparison.Ordinal))
        {
            return ParsePlugin(argv, output, manageDesktopProfile);
        }

        var expanded = Expand(argv);
        var scan = Scan(expanded);
        if (scan.ExitCode is { } code)
        {
            output.WriteOut(version + "\n");
            return new DshParseResult.Exit(code);
        }

        if (scan.Error is { } scanError)
        {
            return Fail(output, scanError);
        }

        // 上游在 action 里先判 profile 的三种情形，再交给 resolveBoot。顺序是判据：
        // `dsh --dump-config web` 报的是"缺 profile"，不是"dump 不接受应用参数"。
        if (scan.Profile is null)
        {
            // 没有 profile 可交付时，`-h` 才归启动器自己——这是"应用拥有自己的 -h"的补集。
            if (scan.Tail.Any(static token => token is "-h" or "--help"))
            {
                output.WriteOut(DshHelpText.Launcher);
                return new DshParseResult.Exit(0);
            }

            return Fail(output, "--profile <name> is required");
        }

        if (scan.Profile.Length == 0)
        {
            return Fail(output, "--profile needs a name");
        }

        if (string.Equals(scan.Profile, "desktop", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(
                output,
                "profile \"desktop\" is managed exclusively by the Electron application");
        }

        return ResolveBoot(scan, output);
    }

    /// <summary>`dsh plugin` 子命令的解析（上游同一个 <c>parseDshArgs</c> 里的 <c>if (first === 'plugin')</c> 分支）。</summary>
    /// <param name="argv">原始参数，<c>argv[0]</c> 必为 <c>"plugin"</c>。</param>
    /// <param name="output">输出通道。</param>
    /// <param name="manageDesktopProfile">是否允许管理 <c>desktop</c> 这个保留 profile。</param>
    /// <returns>解析结局。</returns>
    /// <remarks>
    /// <para>
    /// <b>这一支的规则不是"照抄根命令加几条"，而是 commander 三个开关的合成效果。</b>
    /// 上游给子命令挂了 <c>passThroughOptions()</c> + <c>allowUnknownOption()</c> +
    /// <c>requiredOption('--profile')</c>，并把父命令为了把 <c>-h</c> 让给应用而关掉的
    /// <c>helpOption</c> **重新打开**。三件事叠起来才有那几条反直觉的行为：
    /// </para>
    /// <list type="bullet">
    /// <item><b>第一个操作数之后的一切都是 pnpm 参数</b>（<c>passThroughOptions</c>）——
    /// 所以 `plugin add x --profile tui` 里的 `--profile` 不算数，报的是"缺 profile"。</item>
    /// <item><b>第一个未知选项之后的一切也都进转发</b>——`plugin --profile tui --filter x --profile y add z`
    /// 里第二个 `--profile` 因此既没被解析、也没触发"只能选一次"。</item>
    /// <item><b><c>--help</c> 打不打帮助，看它落在哪个桶里。</b> commander 只对自己
    /// <c>unknown</c> 桶里的 <c>--help</c> 打帮助（<c>_outputHelpIfRequested(parsed.unknown)</c>），
    /// 而 <c>unknown</c> 桶只在"已经出现过未知选项"之后才有东西。于是
    /// `plugin --profile tui --filter x add --help` **打帮助**（`--filter` 先把桶打开了），
    /// `plugin --profile tui add --help` **不打**（`--help` 进的是操作数桶，转给 pnpm）。
    /// 这一条是最容易实现错的地方，语料里两种情形都有。
    /// </item>
    /// </list>
    /// <para>
    /// <b>检查顺序即判据：</b> 帮助 → `--profile` 是否给了（required）→ 是否为空 →
    /// 是否 `desktop` → 有没有 pnpm 参数。
    /// </para>
    /// </remarks>
    private static DshParseResult ParsePlugin(
        IReadOnlyList<string> argv,
        IDshOutput output,
        bool manageDesktopProfile)
    {
        string? profile = null;
        var operands = new List<string>();
        var unknown = new List<string>();

        var index = 1;
        while (index < argv.Count)
        {
            var token = argv[index];

            if (string.Equals(token, "--", StringComparison.Ordinal))
            {
                // `--` 本身不转发。上游在 unknown 已开时会连 `--` 一起塞进 unknown，但那时
                // 循环已经在第一个未知选项处 break 了，所以那一行对本支不可达。
                for (index++; index < argv.Count; index++)
                {
                    operands.Add(argv[index]);
                }

                break;
            }

            // 子命令把 helpOption 重新打开了，所以 `-h` 在这里**是**被认识的选项。
            if (token is "-h" or "--help")
            {
                output.WriteOut(DshHelpText.Plugin);
                return new DshParseResult.Exit(0);
            }

            if (TryTake(argv, ref index, token, "--profile", "<name>", out var value, out var takeError))
            {
                if (takeError is not null)
                {
                    return Fail(output, takeError);
                }

                if (profile is not null)
                {
                    return Fail(output, ProfileSelectedTwice(value));
                }

                profile = value;
                continue;
            }

            // 第一个不认识的 token：`-` 开头的进 unknown 桶，其余进操作数桶；
            // 两种情形下**它之后的全部**都原样转发（passThroughOptions）。
            var bucket = IsOptionLike(token) ? unknown : operands;
            for (; index < argv.Count; index++)
            {
                bucket.Add(argv[index]);
            }

            break;
        }

        // 只对 unknown 桶里的 help 打帮助——落在操作数桶里的是转给 pnpm 的参数。
        if (unknown.Exists(static item => item is "-h" or "--help"))
        {
            output.WriteOut(DshHelpText.Plugin);
            return new DshParseResult.Exit(0);
        }

        if (profile is null)
        {
            return Fail(output, "required option '--profile <name>' not specified");
        }

        if (profile.Length == 0)
        {
            return Fail(output, "--profile needs a name");
        }

        var isDesktop = string.Equals(profile, "desktop", StringComparison.OrdinalIgnoreCase);
        if (isDesktop && !manageDesktopProfile)
        {
            return Fail(output, "profile \"desktop\" is managed exclusively by the Electron application");
        }

        var tail = operands.Count > 0 ? operands : unknown;
        if (tail.Count == 0)
        {
            return Fail(output, "plugin needs pnpm arguments to forward (e.g. add <package>)");
        }

        // 只有这一支把 profile 名规范化：`Desktop`/`DESKTOP` 一律落成 `desktop`（目录名）。
        return new DshParseResult.Invocation(new DshInvocation.PluginForward(
            isDesktop ? "desktop" : profile,
            tail));
    }

    /// <summary>这个 token 会不会被 commander 当成"选项"。</summary>
    /// <param name="token">token。</param>
    /// <returns>是则 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>等价于 commander 的 <c>maybeOption</c> 再减去负数例外。</b> 它的定义是
    /// <c>arg.length &gt; 1 &amp;&amp; arg[0] === '-'</c>；但在**没有子命令**的命令上，
    /// 长得像负数的 token 不算未知选项（<c>negativeNumberArg</c>）。<c>plugin</c> 子命令正是
    /// "没有子命令"的那一档，所以 `dsh plugin --profile tui -5` 里的 <c>-5</c> 进**操作数**桶。
    /// </para>
    /// <para>
    /// <b>为什么这个区别看得见。</b> 桶决定"后面那个 <c>-h</c> 打不打帮助"：进操作数桶的
    /// <c>-h</c> 是转给 pnpm 的参数，进 unknown 桶的才触发帮助。所以 `-5 -h` 与 `-x -h`
    /// 是两条不同的行为，不能合并成"`-` 开头一律算未知选项"。
    /// </para>
    /// <para>
    /// 根命令**不**走这条：它挂了 <c>plugin</c> 子命令，<c>negativeNumberArg</c> 的前置条件
    /// （`this.commands.length === 0`）不成立，负数在那里就是未知选项、进交付段。
    /// </para>
    /// </remarks>
    private static bool IsOptionLike(string token) =>
        token.Length > 1 && token[0] == '-' && !IsNegativeNumber(token);

    /// <summary>token 是否匹配上游的负数正则 <c>^-(\d+|\d*\.\d+)(e[+-]?\d+)?$</c>。</summary>
    /// <param name="token">token。</param>
    /// <returns>是则 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>手写而不用 <see cref="double.TryParse(string, out double)"/>。</b> 后者的接受集合宽得多
    /// （`+5`、`Infinity`、前导空白、`1e5`），而这些恰好都不该算负数 token；
    /// 它也不接受 `-5.`（正则也不接受），却接受 `-.5`。逐字符照正则走，没有惊喜。
    /// <b>只有小写 <c>e</c></b>：上游正则没有 <c>i</c> 标志。
    /// </remarks>
    private static bool IsNegativeNumber(string token)
    {
        if (token.Length < 2 || token[0] != '-')
        {
            return false;
        }

        var index = 1;
        var integerDigits = 0;
        while (index < token.Length && char.IsAsciiDigit(token[index]))
        {
            integerDigits++;
            index++;
        }

        if (index < token.Length && token[index] == '.')
        {
            index++;
            var fractionDigits = 0;
            while (index < token.Length && char.IsAsciiDigit(token[index]))
            {
                fractionDigits++;
                index++;
            }

            // `-5.` 不合正则：小数点后必须有数字。
            if (fractionDigits == 0)
            {
                return false;
            }
        }
        else if (integerDigits == 0)
        {
            // 既没有整数位也没有小数点：`-`、`-e5` 都不合。
            return false;
        }

        if (index < token.Length)
        {
            if (token[index] != 'e')
            {
                return false;
            }

            index++;
            if (index < token.Length && (token[index] == '+' || token[index] == '-'))
            {
                index++;
            }

            var exponentDigits = 0;
            while (index < token.Length && char.IsAsciiDigit(token[index]))
            {
                exponentDigits++;
                index++;
            }

            if (exponentDigits == 0)
            {
                return false;
            }
        }

        return index == token.Length;
    }

    /// <summary>`dsh <name>` 是 `dsh --profile <name>` 的简写；`plugin` 保留给子命令。</summary>
    /// <param name="argv">原始参数。</param>
    /// <returns>展开后的参数。</returns>
    /// <remarks>
    /// <b>只展开第一个 token，且只在它不以 <c>-</c> 开头时展开。</b> 所以
    /// `dsh --patch a.yml tui` 里的 `tui` 不会被当成 profile——那时第一个 token 是
    /// `--patch`，简写不成立，`tui` 只是位置参数（上游因此报"缺 profile"）。
    /// 空串也算 token：`dsh ""` 展开成 `--profile ""`，随后报"needs a name"。
    /// </remarks>
    private static string[] Expand(IReadOnlyList<string> argv)
    {
        if (argv.Count == 0)
        {
            return [];
        }

        var first = argv[0];
        var isShorthand = !string.Equals(first, "plugin", StringComparison.Ordinal)
            && (first.Length == 0 || first[0] != '-');
        if (!isShorthand)
        {
            return [.. argv];
        }

        var expanded = new string[argv.Count + 1];
        expanded[0] = "--profile";
        expanded[1] = first;
        for (var index = 1; index < argv.Count; index++)
        {
            expanded[index + 1] = argv[index];
        }

        return expanded;
    }

    /// <summary>把参数切成启动器的选项与"剩下的那一段"。</summary>
    /// <param name="expanded">展开后的参数。</param>
    /// <returns>扫描结果。</returns>
    private static ScanResult Scan(IReadOnlyList<string> expanded)
    {
        string? profile = null;
        string? fromDefaultProfile = null;
        var patches = new List<string>();
        var dumpConfig = false;
        var dumpSchema = false;
        var dumpDefault = false;

        var index = 0;
        while (index < expanded.Count)
        {
            var token = expanded[index];

            // `--` 之后的一切都归应用，包括看起来像启动器选项的东西。
            if (string.Equals(token, "--", StringComparison.Ordinal))
            {
                return new ScanResult(
                    profile,
                    fromDefaultProfile,
                    patches,
                    dumpConfig,
                    dumpSchema,
                    dumpDefault,
                    [.. expanded.Skip(index + 1)]);
            }

            if (token is "-V" or "--version")
            {
                return new ScanResult { ExitCode = 0 };
            }

            // 短选项分组：`-Vx` 里的 `-V` 会被认出来（commander 的 combo 分支）。
            // `-hx` 不会——见 IsVersionCombo 的说明。
            if (IsVersionCombo(token))
            {
                return new ScanResult { ExitCode = 0 };
            }

            switch (token)
            {
                case "--dump-config":
                    dumpConfig = true;
                    index++;
                    continue;
                case "--dump-config-schema":
                    dumpSchema = true;
                    index++;
                    continue;
                case "--dump-default-config":
                    dumpDefault = true;
                    index++;
                    continue;
            }

            if (TryTake(expanded, ref index, token, "--profile", "<name>", out var profileValue, out var profileError))
            {
                if (profileError is not null)
                {
                    return new ScanResult { Error = profileError };
                }

                // 重复检查在**取值之后**：`--profile tui --profile` 报的是"缺值"而不是"只能选一次"。
                if (profile is not null)
                {
                    return new ScanResult { Error = ProfileSelectedTwice(profileValue) };
                }

                profile = profileValue;
                continue;
            }

            if (TryTake(
                expanded,
                ref index,
                token,
                "--from-default-profile",
                "<name>",
                out var fromDefaultValue,
                out var fromDefaultError))
            {
                if (fromDefaultError is not null)
                {
                    return new ScanResult { Error = fromDefaultError };
                }

                // 后写覆盖前写：这里**没有**重复检查，与 `--profile` 刻意不对称。
                fromDefaultProfile = fromDefaultValue;
                continue;
            }

            if (TryTake(expanded, ref index, token, "--patch", "<path>", out var patchValue, out var patchError))
            {
                if (patchError is not null)
                {
                    return new ScanResult { Error = patchError };
                }

                patches.Add(patchValue);
                continue;
            }

            // 第一个不认识的 token：从它起全部原样交给应用。
            return new ScanResult(
                profile,
                fromDefaultProfile,
                patches,
                dumpConfig,
                dumpSchema,
                dumpDefault,
                [.. expanded.Skip(index)]);
        }

        return new ScanResult(
            profile,
            fromDefaultProfile,
            patches,
            dumpConfig,
            dumpSchema,
            dumpDefault,
            []);
    }

    /// <summary>取一个带值选项的值；不是这个选项就原样返回。</summary>
    /// <param name="expanded">参数。</param>
    /// <param name="index">当前下标（取到值后前进）。</param>
    /// <param name="token">当前 token。</param>
    /// <param name="name">选项长名。</param>
    /// <param name="placeholder">帮助文本里的占位描述（用于错误文案）。</param>
    /// <param name="value">取到的值。</param>
    /// <param name="error">缺值时的错误文案。</param>
    /// <returns>这个 token 是否属于该选项。</returns>
    /// <remarks>
    /// <b>值就是下一个 token，不管它长什么样</b>（`--profile --dump-config` 的 profile 名是
    /// `--dump-config`）；只有"没有下一个 token"才算缺值。`--name=value` 形式同样接受，
    /// 空值也接受——空值的拒绝在后一层按选项语义分别做。
    /// </remarks>
    private static bool TryTake(
        IReadOnlyList<string> expanded,
        ref int index,
        string token,
        string name,
        string placeholder,
        out string value,
        out string? error)
    {
        value = string.Empty;
        error = null;

        if (string.Equals(token, name, StringComparison.Ordinal))
        {
            if (index + 1 >= expanded.Count)
            {
                error = $"option '{name} {placeholder}' argument missing";
                return true;
            }

            value = expanded[index + 1];
            index += 2;
            return true;
        }

        var prefix = name + "=";
        if (!token.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        value = token[prefix.Length..];
        index++;
        return true;
    }

    /// <summary>启动器的 `resolveBoot`：从已解析的选项决定启动还是导出配置。</summary>
    /// <param name="scan">扫描结果。</param>
    /// <param name="output">输出通道。</param>
    /// <returns>解析结局。</returns>
    /// <remarks>
    /// <b>检查顺序是判据，不是随手排的。</b> 上游先查"空的 patch 路径"与"空的模板名"
    /// （它们是**值不合法**），再查三个 dump 的计数（**组合不合法**），最后才在 dump 模式里
    /// 查"不接受应用参数"与"default-only 不接受 patch"。调换任意两条，同一份 argv 会得到
    /// 不同的错误文案。
    /// </remarks>
    private static DshParseResult ResolveBoot(ScanResult scan, IDshOutput output)
    {
        if (scan.Patches.Contains(string.Empty))
        {
            return Fail(output, "--patch needs a path");
        }

        if (scan.FromDefaultProfile is { Length: 0 })
        {
            return Fail(output, "--from-default-profile needs a name");
        }

        var dumps = (scan.DumpConfig ? 1 : 0) + (scan.DumpDefaultConfig ? 1 : 0) + (scan.DumpSchema ? 1 : 0);
        if (dumps == 0)
        {
            return new DshParseResult.Invocation(new DshInvocation.ProfileBoot(
                scan.Profile!,
                scan.FromDefaultProfile,
                scan.Patches,
                scan.Tail));
        }

        if (dumps > 1)
        {
            return Fail(
                output,
                "--dump-config, --dump-default-config, and --dump-config-schema "
                + "are mutually exclusive");
        }

        // dump 不跑应用自己的命令行提供者，所以它显示不出那些参数会决定什么；
        // 打印一棵与同一次启动不一致的树比不打印更误导。
        if (scan.Tail.Count > 0)
        {
            return Fail(
                output,
                "config dumps take no app arguments, got "
                + string.Join(" ", scan.Tail.Select(static token => Quote(token))));
        }

        if (scan.DumpSchema)
        {
            return new DshParseResult.Invocation(new DshInvocation.ConfigSchemaDump(
                scan.Profile!,
                scan.FromDefaultProfile,
                scan.Patches));
        }

        var defaultOnly = scan.DumpDefaultConfig;
        if (defaultOnly && scan.Patches.Count > 0)
        {
            return Fail(
                output,
                "--dump-default-config prints the bundle layers and takes no --patch");
        }

        return new DshParseResult.Invocation(new DshInvocation.ConfigDump(
            scan.Profile!,
            scan.FromDefaultProfile,
            defaultOnly,
            scan.Patches));
    }

    /// <summary>重复选择 profile 的文案。</summary>
    /// <param name="value">第二次给的值。</param>
    /// <returns>不含 <c>error: </c> 前缀的文案。</returns>
    /// <remarks>
    /// <b>两处共用一份。</b> 根命令与 <c>plugin</c> 分支的重复检查文案逐字节相同（都来自上游
    /// <c>selectProfile</c> 抛的 <c>InvalidArgumentError</c>，由 commander 包成
    /// `option '<flags>' argument '<value>' is invalid. <message>`）。写成常量而不是两处各写一遍：
    /// 这条文案是 <c>stdout</c>/<c>stderr</c> 逐字节判据的一部分，改一处忘另一处会红得莫名其妙。
    /// </remarks>
    private static string ProfileSelectedTwice(string value) =>
        $"option '--profile <name>' argument '{value}' is invalid. select a profile only once";

    /// <summary>写一条用法错误并退 1。</summary>    /// <param name="output">输出通道。</param>
    /// <param name="message">不含 <c>error: </c> 前缀的文案。</param>
    /// <returns>退出结局。</returns>
    private static DshParseResult Fail(IDshOutput output, string message)
    {
        output.WriteErr("error: " + message + "\n");
        return new DshParseResult.Exit(UsageError);
    }

    /// <summary>token 是不是"短选项分组"里认出 <c>-V</c> 的那种（`-Vx`、`-VV`）。</summary>
    /// <param name="token">token。</param>
    /// <returns>是则 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>凭什么只可能是 <c>V</c>。</b> commander 的分组分支（`arg.length &gt; 2 &amp;&amp;
    /// arg[0] === '-' &amp;&amp; arg[1] !== '-'`）拿 <c>'-' + arg[1]</c> 去
    /// **<c>command.options</c> 里找**。启动器的选项表里带短名的只有一个：版本选项
    /// （<c>.version(version, '-V, --version', ...)</c>）。其余五个都只有长名。
    /// </para>
    /// <para>
    /// <b>帮助选项不在那张表里</b>——它存在 <c>_helpOption</c>，由
    /// <c>_outputHelpIfRequested</c> 单独查。所以 `dsh -hx` **不**打印帮助（实测退 1 报"缺 profile"），
    /// 而 `dsh -Vx` **会**打印版本。这条差别看不出道理，但它是实测的：语料里两条都有。
    /// </para>
    /// <para>
    /// 分组里 <c>-V</c> 之后的内容不会被再看——版本处理立即退出（上游 <c>process.exit(0)</c>）。
    /// </para>
    /// </remarks>
    private static bool IsVersionCombo(string token) =>
        token.Length > 2 && token[0] == '-' && token[1] == 'V';

    /// <summary>把 token 写成 JSON 字符串字面量（上游对错误文案里的参数做了 `JSON.stringify`）。</summary>
    /// <param name="value">参数。</param>
    /// <returns>带引号的字面量。</returns>
    /// <remarks>
    /// <b>转义规则照 JS：<c>\u</c> 用**小写**十六进制。</b>（`Dsh.Session.Json` 那一侧的
    /// `SessionJsonText` 已经为同一件事付过一次学费。）这里不引 `System.Text.Json`：
    /// 本层零依赖，而 `JsonEncodedText` 的转义集合与 JS 并不相同。
    /// </remarks>
    private static string Quote(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>扫描器把参数分成的那几堆。</summary>
    /// <param name="Profile">要启动的 profile 名；<see langword="null"/> 表示没给。</param>
    /// <param name="FromDefaultProfile">模板名；<see langword="null"/> 表示没给。</param>
    /// <param name="Patches">补丁路径。</param>
    /// <param name="DumpConfig">是否导出装配后的树。</param>
    /// <param name="DumpSchema">是否导出 schema。</param>
    /// <param name="DumpDefaultConfig">是否只导出 bundle 层。</param>
    /// <param name="Tail">交给应用的那一段，原样。</param>
    private sealed record ScanResult(
        string? Profile,
        string? FromDefaultProfile,
        IReadOnlyList<string> Patches,
        bool DumpConfig,
        bool DumpSchema,
        bool DumpDefaultConfig,
        IReadOnlyList<string> Tail)
    {
        /// <summary>扫描期就定下的退出码（只用于 `--version`）。</summary>
        public int? ExitCode { get; init; }

        /// <summary>扫描期的用法错误（选项缺值、重复选择）。</summary>
        public string? Error { get; init; }

        /// <summary>只带退出码的结果。</summary>
        public ScanResult()
            : this(null, null, [], false, false, false, [])
        {
        }
    }
}
