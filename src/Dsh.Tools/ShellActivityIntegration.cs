namespace Dsh.Tools;

/// <summary>
/// 终端活动观测结果（上游 <c>SubprocessTerminalActivity</c>）。
/// </summary>
/// <param name="State">闲置／忙碌／证明不了。</param>
/// <param name="Revision">随输入、shell 状态转换与进程观测变化而递增，作用域是本句柄。</param>
/// <remarks>
/// <b><see cref="TerminalActivityState.Unknown"/> 是第三态，不是「忙」也不是「闲」。</b>
/// 上游的注释写明：<c>idle</c> 需要<strong>正面证据</strong>（确实看到了空闲提示符，
/// 且没有前台／后台／已停止的作业）；证明不了的时候必须是 <c>unknown</c>。
/// 把它读成 <c>idle</c> 会让回收路径在一个还在跑的 shell 上动手。
/// </remarks>
public sealed record SubprocessTerminalActivity(TerminalActivityState State, int Revision);

/// <summary>终端的活动状态（上游的 <c>'idle' | 'busy' | 'unknown'</c>）。</summary>
public enum TerminalActivityState
{
    /// <summary>有正面证据证明闲置（看到了提示符，且没有观察到的作业）。</summary>
    Idle,

    /// <summary>有证据证明在忙。</summary>
    Busy,

    /// <summary>证明不了——第三态。</summary>
    Unknown,
}

/// <summary>把 <see cref="TerminalActivityState"/> 投影成上游逐字的线格式串。</summary>
public static class TerminalActivityStates
{
    /// <summary>线格式。</summary>
    /// <param name="state">活动状态。</param>
    /// <returns>上游那个字面量（<c>"idle"</c> 之类）。</returns>
    /// <exception cref="ArgumentOutOfRangeException">未知成员。</exception>
    public static string ToWire(TerminalActivityState state) => state switch
    {
        TerminalActivityState.Idle => "idle",
        TerminalActivityState.Busy => "busy",
        TerminalActivityState.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unknown terminal activity state"),
    };

    /// <summary>
    /// 把状态记录里的<strong>正面证据词</strong>解析回枚举（上游正则只捕获 <c>idle</c>／<c>busy</c>）。
    /// </summary>
    /// <param name="wire">证据词。</param>
    /// <returns>对应的状态；不认识的一律 <see cref="TerminalActivityState.Unknown"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 只认这两个词，而且不认识就给 <see cref="TerminalActivityState.Unknown"/>。</b>
    /// 上游正则的第三组是 <c>(idle|busy)</c>——<c>unknown</c> <strong>不会</strong>出现在记录里，
    /// 它是「证明不了」的兜底。所以这里接受 <c>unknown</c> 只是为了对称，不认识时同样给兜底，
    /// 不让一个拼错的状态词被读成「有证据」。
    /// </remarks>
    public static TerminalActivityState Parse(string wire) => wire switch
    {
        "idle" => TerminalActivityState.Idle,
        "busy" => TerminalActivityState.Busy,
        _ => TerminalActivityState.Unknown,
    };
}

/// <summary>
/// 一次终端启动请求里与本片相关的那几个字段（上游 <c>SubprocessTerminalSpawnSpec</c> 的子集）。
/// </summary>
/// <param name="Argv">可执行名与参数；<c>[0]</c> 是程序。</param>
/// <param name="ShellActivity">调用方是否要求观测 shell 生命周期。</param>
/// <remarks>
/// <b>⚠️ 形状差：上游那个 spec 有 9 个字段，这里只留 2 个。</b>
/// 另外 7 个（<c>cwd</c>／<c>env</c>／<c>rows</c>／<c>cols</c>／<c>terminalType</c>／
/// <c>graceMs</c>／<c>signal</c>）本片的两条判据一个都不读——上游的实现也不读。
/// 把不读的字段抄进来会让「这个 spec 是谁的形状」失去答案：
/// 它们属于 `terminal` 那一整片（要真终端，本仓尚未落）。
/// </remarks>
public sealed record ShellActivitySpawnSpec(IReadOnlyList<string> Argv, bool ShellActivity);

/// <summary>
/// 一份准备好的 shell 启动集成（上游 <c>ShellActivity</c> 的<b>启动参数半边</b>）。
/// </summary>
/// <param name="Argv">实际要启动的 argv（bash 侧多了 <c>--rcfile</c>）。</param>
/// <param name="Environment">实际要传的环境（zsh 侧多了 <c>ZDOTDIR</c>）。</param>
/// <remarks>
/// <b>⚠️ 本仓这一片只落「怎么启动」，不落「怎么读状态」。</b>
/// 上游的 <c>ShellActivity</c> 类同时管三件事：启动参数、状态文件的读写与状态机、
/// 私有目录的建立与删除。后两件事要<strong>真文件系统</strong>
/// （<c>mkdtempSync</c>／<c>writeFileSync</c> 的 <c>0600</c> ＋ <c>wx</c>／
/// <c>rmSync</c> 的递归删除／symlink 防御），本片如实留后（见 <c>C375</c>）。
/// 于是这里的记录<strong>只有启动参数</strong>，没有 <c>Inspect</c>／<c>Dispose</c>——
/// 加一个恒抛的 <c>Inspect</c> 会把「本仓没有这条能力」伪装成「有但坏了」。
/// </remarks>
public sealed record ShellActivityLaunch(IReadOnlyList<string> Argv, IReadOnlyDictionary<string, string> Environment);

/// <summary>
/// 私有 shell 生命周期文件的准备（上游 <c>prepareShellActivity</c> 的<b>判定与脚本生成半边</b>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么不落落盘那半边，以及为什么这一半照样能判。</b>
/// 上游 <c>prepareShellActivity</c> 做四件事：① 判定要不要集成（<c>shellActivity !== true</c>／
/// <c>win32</c>／<c>argv</c> 不是恰好两段／第二段不是 <c>-i</c>／可执行名不是 bash 或 zsh ⇒ 全部
/// 原样不动）；② 建私有目录；③ 写启动脚本（<c>0600</c> ＋ <c>wx</c>）；④ 返回实际 argv/env。
/// ①④ 是**纯函数**，③ 要真文件系统，② 是 ③ 的前置。
/// 本片落 ①④ 与 ③ 的<strong>内容</strong>（两份脚本的逐字行），②③ 的<b>落盘动作</b>留后。
/// </para>
/// <para>
/// <b>⚠️ 脚本内容是契约，不是实现细节。</b> 那份 bashrc／.zshenv 会被真 shell 逐行执行；
/// 少一个 <c>builtin</c> 就会被用户的同名函数劫持，少一层引号就会在带空格或撇号的路径上炸。
/// 所以判据要钉<strong>逐字全文</strong>，而不是「包含某几个关键字」。
/// </para>
/// <para>
/// <b>⚠️ 平台判定是参数，不是 <c>OperatingSystem.IsWindows()</c>。</b> 上游的第三个参数就是
/// <c>platform</c>，判据在 <c>darwin</c>／<c>linux</c>／<c>win32</c> 三档上各跑一遍。
/// 本仓照搬——本机是 Windows，若读真实平台就一条 <c>darwin</c> 用例都跑不了。
/// </para>
/// </remarks>
public static class ShellActivityIntegration
{
    /// <summary>bash 的租约文件名（上游 <c>bashrc</c>）。</summary>
    public const string BashRcFileName = "bashrc";

    /// <summary>zsh 的启动文件名（上游 <c>.zshenv</c>）。</summary>
    public const string ZshEnvFileName = ".zshenv";

    /// <summary>状态文件名（上游 <c>state</c>）。</summary>
    public const string StateFileName = "state";

    /// <summary>陷阱探测文件名（上游 <c>guards</c>）。</summary>
    public const string GuardsFileName = "guards";

    /// <summary>
    /// 判定一次启动要不要做 shell 生命周期集成。
    /// </summary>
    /// <param name="spec">终端启动请求。</param>
    /// <param name="platform">执行平台（<c>win32</c>／<c>darwin</c>／<c>linux</c>）。</param>
    /// <returns>要不要集成。</returns>
    /// <remarks>
    /// <para>
    /// <b>四条判定，缺一条就会在别人的 shell 上动手。</b>
    /// ① <c>shellActivity</c> 不是显式的 <see langword="true"/> ⇒ 调用方没要求，别管；
    /// ② <c>win32</c> ⇒ 那套 <c>PROMPT_COMMAND</c>／<c>ZDOTDIR</c> 机制不存在；
    /// ③ <c>argv</c> 必须<strong>恰好两段</strong>——多一段就是用户自己给了参数
    /// （<c>-l</c> 就是登录 shell，会 source 别的文件）；
    /// ④ 第二段必须<strong>恰好是 <c>-i</c></strong>——<c>-l -i</c> 或 <c>--interactive</c> 都不算。
    /// </para>
    /// <para>
    /// <b>⑤ 可执行名只认 <c>bash</c> 与 <c>zsh</c></b>（取 basename，所以 <c>/bin/zsh</c> 也算）。
    /// fish／sh／dash 的提示符机制完全不同，硬塞会破坏它们的启动。
    /// </para>
    /// </remarks>
    public static bool ShouldIntegrate(ShellActivitySpawnSpec spec, string platform)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(platform);

        if (!spec.ShellActivity)
        {
            return false;
        }

        if (string.Equals(platform, "win32", StringComparison.Ordinal))
        {
            return false;
        }

        if (spec.Argv.Count != 2)
        {
            return false;
        }

        if (!string.Equals(spec.Argv[1], "-i", StringComparison.Ordinal))
        {
            return false;
        }

        return ShellKindOf(spec.Argv[0]) is not null;
    }

    /// <summary>
    /// 认出这一个是 bash 还是 zsh。
    /// </summary>
    /// <param name="program">可执行名（可以是绝对路径）。</param>
    /// <returns>认出来了就是那一种；认不出就是 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>按 basename 认，不是按整串认。</b> 上游是 <c>basename(spec.argv[0])</c>，
    /// 所以 <c>/bin/zsh</c> 与 <c>zsh</c> 是同一种。按整串认会把绝对路径全判成「不认识」，
    /// 而那正是最常见的调用形状。
    /// </remarks>
    public static ShellKind? ShellKindOf(string? program)
    {
        if (program is null)
        {
            return null;
        }

        return PosixBaseName(program) switch
        {
            "bash" => ShellKind.Bash,
            "zsh" => ShellKind.Zsh,
            _ => null,
        };
    }

    /// <summary>
    /// 把一段值包成 POSIX 单引号字面量（上游那个局部 <c>quote</c>）。
    /// </summary>
    /// <param name="value">要包的串。</param>
    /// <returns>包好的串（含两侧单引号）。</returns>
    /// <remarks>
    /// <para>
    /// <b>撇号的转义是 <c>'\''</c>。</b> 单引号里放不进单引号，所以要把串在那里切断、
    /// 用一个反斜杠转义的撇号接上、再重新开引号。写成 <c>\'</c> 或 <c>''</c> 都会让
    /// 一个带撇号的 <c>ZDOTDIR</c>（比如 <c>/shell config/user's $settings</c>）
    /// 在真 shell 里断成两段——而那条判据正是用这个串。
    /// </para>
    /// <para>
    /// <b><c>$</c> 与反引号<strong>不</strong>需要处理。</b> 单引号内一切都是字面量，
    /// 这正是选单引号的原因。
    /// </para>
    /// </remarks>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>
    /// 生成 bash 的启动脚本（上游那份 <c>bashLines</c> 的逐字内容）。
    /// </summary>
    /// <param name="directory">私有目录。</param>
    /// <returns>脚本全文（各行以 <c>\n</c> 连接，末尾带一个空行 ⇒ 以 <c>\n</c> 结尾）。</returns>
    /// <remarks>
    /// <para>
    /// <b><c>builtin</c> 是必须的。</b> 用户的 <c>.bashrc</c> 里可能定义了同名函数
    /// （<c>trap</c>／<c>printf</c>），不加 <c>builtin</c> 就会被劫持、
    /// 于是状态文件写出别的形状，而读的那一侧只能报 <c>unknown</c>。
    /// </para>
    /// <para>
    /// <b>版本门 <c>BASH_VERSINFO</c> 是 4.4。</b> <c>PS0</c> 之前的行为不同，
    /// 低于 4.4 的 bash 装上去只会得到一条永远不更新的状态文件。
    /// </para>
    /// <para>
    /// <b>只读变量探测</b>（<c>=~ declare\ -[^[:space:]]*r</c>）是为了不碰用户设成 readonly 的
    /// <c>PROMPT_COMMAND</c>／<c>PS0</c>——往 readonly 变量写会让整个 shell 报错。
    /// </para>
    /// <para>
    /// <b><c>&gt;|</c> 而非 <c>&gt;</c>。</b> 用户可能开了 <c>noclobber</c>
    /// （上游那条判据正是 <c>set -C</c>），<c>&gt;</c> 在文件已存在时会失败。
    /// </para>
    /// <para>
    /// <b><c>PS0</c> 那一行的末尾 <c>)</c> 是 <c>$(builtin printf …)</c> 的闭合括号。</b>
    /// 它落在被 <see cref="Quote"/> 包起来的那一段里，于是会被转义成 <c>'\'')'</c>。
    /// 少写这个括号，<c>PS0</c> 里就是一段未闭合的命令替换——<b>整条提示符都会坏</b>，
    /// 而活动状态从此永不更新（调用方只会看到 <c>unknown</c>）。
    /// ⚠️ 这一处是本片<b>被独立 oracle 抓出来的真 bug</b>：我照着源码抄时漏了那个括号。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> BashRcLines(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var state = Quote(JoinPosix(directory, StateFileName));
        var guards = Quote(JoinPosix(directory, GuardsFileName));

        return
        [
            "[[ ! -r ~/.bashrc ]] || builtin source ~/.bashrc",
            "if (( BASH_VERSINFO[0] > 4 || (BASH_VERSINFO[0] == 4 && BASH_VERSINFO[1] >= 4) )) && [[ ! $(declare -p PROMPT_COMMAND PS0 2>/dev/null) =~ declare\\ -[^[:space:]]*r ]]; then",
            "  __dsh_shell_pid=$BASHPID; __dsh_shell_sequence=0",
            "  __dsh_shell_idle() {",
            "    local result=$?",
            "    if [[ $BASHPID == \"$__dsh_shell_pid\" ]]; then",
            "      (( ++__dsh_shell_sequence ))",
            "      local activity=idle",
            "      builtin trap -p >| " + guards,
            "      [[ ! -s " + guards + " ]] || activity=unknown",
            "      builtin printf '%s:%s:%s\\n' \"$BASHPID\" \"$__dsh_shell_sequence\" \"$activity\" >| " + state,
            "    fi",
            "    return \"$result\"",
            "  }",
            "  if [[ $(declare -p PROMPT_COMMAND 2>/dev/null) == \"declare -a \"* ]]; then",
            "    PROMPT_COMMAND+=(__dsh_shell_idle)",
            "  else",
            "    PROMPT_COMMAND=\"${PROMPT_COMMAND}\"$'\\n'\"__dsh_shell_idle\"",
            "  fi",
            "  PS0+=" + Quote("$(builtin printf '%s:%s:busy' \"$__dsh_shell_pid\" \"$__dsh_shell_sequence\" >| " + state + ")"),
            "fi",
            string.Empty,
        ];
    }

    /// <summary>
    /// 生成 zsh 的启动脚本（上游那份 <c>.zshenv</c> 的逐字内容）。
    /// </summary>
    /// <param name="directory">私有目录。</param>
    /// <param name="originalZdotdir">调用方原来的 <c>ZDOTDIR</c>；缺席就是 <see langword="null"/>。</param>
    /// <returns>脚本全文（各行以 <c>\n</c> 连接，末尾带一个空行 ⇒ 以 <c>\n</c> 结尾）。</returns>
    /// <remarks>
    /// <para>
    /// <b><c>ZDOTDIR</c> 要先恢复再 source。</b> 上游第一行是
    /// <c>unset ZDOTDIR</c>（原来没设）或 <c>ZDOTDIR='…'</c>（原来设了）；
    /// 第二行才 source 用户的 <c>.zshenv</c>。顺序反了会让用户的启动文件看到
    /// <b>我们的</b>私有目录，于是它去那里找一个不存在的配置。
    /// </para>
    /// <para>
    /// <b><c>(( ZSH_SUBSHELL == 0 &amp;&amp; $$ == __dsh_shell_pid )) || return</c> 是围栏。</b>
    /// 子 shell（<c>(...)</c>）里的 <c>$$</c> 不变但 <c>ZSH_SUBSHELL</c> 会变，
    /// 没有这道门就会把子 shell 的提示符记成顶层的状态转换。
    /// </para>
    /// <para>
    /// <b><c>$CONTEXT != start || -n $BUFFER</c> ⇒ busy。</b> 行编辑还没结束（光标不在行首、
    /// 或者缓冲区里有内容）就不是空闲——这条挡住了 <c>vared</c> 与多行编辑被误读成空闲。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> ZshEnvLines(string directory, string? originalZdotdir)
    {
        ArgumentNullException.ThrowIfNull(directory);

        var state = Quote(JoinPosix(directory, StateFileName));
        var guards = Quote(JoinPosix(directory, GuardsFileName));

        return
        [
            originalZdotdir is null ? "unset ZDOTDIR" : "ZDOTDIR=" + Quote(originalZdotdir),
            "[[ ! -r ${ZDOTDIR:-$HOME}/.zshenv ]] || builtin source \"${ZDOTDIR:-$HOME}/.zshenv\"",
            "typeset -g __dsh_shell_pid=$$ __dsh_shell_sequence=0",
            "__dsh_shell_activity() {",
            "  (( ZSH_SUBSHELL == 0 && $$ == __dsh_shell_pid )) || return",
            "  (( ++__dsh_shell_sequence ))",
            "  builtin printf '%s:%s:%s\\n' \"$$\" \"$__dsh_shell_sequence\" \"$1\" >| " + state,
            "  return 0",
            "}",
            "__dsh_shell_idle() {",
            "  { builtin trap; zle -F; } >| " + guards,
            "  if [[ $CONTEXT != start || -n $BUFFER ]]; then __dsh_shell_activity busy",
            "  elif [[ -s " + guards + " || -n ${(k)functions[(I)TRAP*]} ]]; then __dsh_shell_activity unknown",
            "  else __dsh_shell_activity idle; fi",
            "}",
            "__dsh_shell_busy() { __dsh_shell_activity busy }",
            "__dsh_shell_init() {",
            "  autoload -Uz add-zle-hook-widget add-zsh-hook",
            "  add-zle-hook-widget line-init __dsh_shell_idle",
            "  add-zle-hook-widget line-finish __dsh_shell_busy",
            "  add-zsh-hook preexec __dsh_shell_busy",
            "  precmd_functions=(${precmd_functions:#__dsh_shell_init})",
            "}",
            "typeset -ga precmd_functions",
            "precmd_functions+=(__dsh_shell_init)",
            string.Empty,
        ];
    }

    /// <summary>
    /// 按上游的顺序拼出脚本全文。
    /// </summary>
    /// <param name="lines">行。</param>
    /// <returns>以 <c>\n</c> 连接、末尾为 <c>\n</c> 的全文。</returns>
    /// <remarks>
    /// <b>末尾那个空行是契约。</b> 上游是 <c>[...].join('\n')</c> 而数组最后一项是空串
    /// ⇒ 全文以 <c>\n</c> 结尾。这里的 <c>Join</c> 照办——丢掉末尾换行会让某些 shell
    /// 把最后一条命令和下一个提示符粘在一起。
    /// </remarks>
    public static string RenderScript(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return string.Join("\n", lines);
    }

    /// <summary>
    /// 算 bash 那一侧实际要启动的 argv。
    /// </summary>
    /// <param name="program">原 argv 的可执行名。</param>
    /// <param name="directory">私有目录。</param>
    /// <returns><c>[程序, --rcfile, 私有 bashrc, -i]</c>。</returns>
    /// <remarks>
    /// <b><c>--rcfile</c> 必须落在 <c>-i</c> 之前。</b> 顺序反了 bash 会忽略 <c>--rcfile</c>，
    /// 于是我们的集成根本没被读，而调用方只会看到「活动恒为 unknown」。
    /// <b><c>-i</c> 必须保留</b>——本函数只在「原来是 <c>[program, -i]</c>」这条路上被调用。
    /// </remarks>
    public static IReadOnlyList<string> BashLaunchArgv(string program, string directory)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(directory);
        return [program, "--rcfile", JoinPosix(directory, BashRcFileName), "-i"];
    }

    /// <summary>
    /// 算 zsh 那一侧实际要传的环境。
    /// </summary>
    /// <param name="environment">原环境。</param>
    /// <param name="directory">私有目录。</param>
    /// <returns>原环境把 <c>ZDOTDIR</c> 覆盖成私有目录。</returns>
    /// <remarks>
    /// <b>只改 <c>ZDOTDIR</c>，其余原样带过去。</b> 上游是 <c>{ ...env, ZDOTDIR: directory }</c>——
    /// 用户导出的别的变量（<c>PATH</c>／<c>ZDOTDIR</c> 之外的一切）都必须留着。
    /// 而原来那个 <c>ZDOTDIR</c> 会被写进 <c>.zshenv</c> 的第一行，由 shell 自己恢复。
    /// </remarks>
    public static IReadOnlyDictionary<string, string> ZshLaunchEnvironment(
        IReadOnlyDictionary<string, string> environment,
        string directory)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(directory);

        var result = new Dictionary<string, string>(environment, StringComparer.Ordinal)
        {
            ["ZDOTDIR"] = directory,
        };
        return result;
    }

    /// <summary>
    /// 取 POSIX 路径的最后一段（Node 的 <c>path.posix.basename</c>）。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <returns>最后一段；没有段时是空串。</returns>
    /// <remarks>
    /// <b>与 <c>Path.GetFileName</c> 不同：这条只在 <c>/</c> 上切。</b>
    /// 上游跑在 POSIX 平台上，故意不认 <c>\</c>；本仓若借用 Windows 语义的
    /// <c>Path.GetFileName</c>，一个名叫 <c>a\b</c> 的文件会被它切成 <c>b</c>——
    /// 而 POSIX 上那是一个合法的单段名。<b>末尾的斜杠要忽略</b>（<c>/bin/zsh/</c> ⇒ <c>zsh</c>）。
    /// </remarks>
    public static string PosixBaseName(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var end = path.Length;
        while (end > 0 && path[end - 1] == '/')
        {
            end--;
        }

        if (end == 0)
        {
            return string.Empty;
        }

        var slash = path.LastIndexOf('/', end - 1);
        return path[(slash + 1)..end];
    }

    /// <summary>拼一个 POSIX 路径（Node 的 <c>path.posix.join</c> 在本片的用法）。</summary>
    /// <param name="left">左段。</param>
    /// <param name="right">右段。</param>
    /// <returns>拼好的串。</returns>
    /// <remarks>
    /// <b>⚠️ 这不是完整的 <c>path.posix.join</c>。</b> 上游这里只用来把「绝对私有目录」与
    /// 「一个固定文件名」拼起来（<c>join(directory, 'state')</c> 之类），
    /// 于是只需要处理「左边末尾有没有斜杠」这一件事。写成通用的规范化器会顺手把
    /// <c>..</c> 折掉——那反而不是调用方想要的（目录是 <c>mkdtemp</c> 给的，不会有 <c>..</c>）。
    /// </remarks>
    public static string JoinPosix(string left, string right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (left.Length == 0)
        {
            return right;
        }

        return left[^1] == '/' ? left + right : left + "/" + right;
    }
}

/// <summary>认出来的 shell 种类。</summary>
public enum ShellKind
{
    /// <summary>bash。</summary>
    Bash,

    /// <summary>zsh。</summary>
    Zsh,
}
