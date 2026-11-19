namespace Dsh.Tools.Tests;

/// <summary>
/// 私有 shell 生命周期文件的准备（上游 <c>packages/subprocess/subprocess-local/src/shell-activity.ts</c>
/// 的 <c>prepareShellActivity</c>；判据 <c>tests/shell-activity-files.spec.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落「判定 ＋ 启动参数 ＋ 脚本内容」三半，落盘那半如实留后。</b>
/// 上游 <c>prepareShellActivity</c> 做四件事：① 判定要不要集成；② 建私有目录
/// （<c>mkdtempSync</c>）；③ 写启动脚本（<c>{ mode: 0o600, flag: 'wx' }</c>）；④ 返回实际 argv/env。
/// ①②③ 里 ②③ 要<strong>真文件系统</strong>（还有 <c>rmSync</c> 的递归删除、失败回滚、
/// symlink 防御），本片留后（`C375`）。①④ 与 ③ 的<strong>内容</strong>是纯的，本片落它们。
/// </para>
/// <para>
/// <b>⚠️ 脚本内容必须钉逐字全文，不是「包含某几个关键字」。</b> 那份 bashrc／.zshenv 会被真 shell
/// 逐行执行；少一个 <c>builtin</c> 就被用户的同名函数劫持，少一层引号就会在带空格或撇号的
/// <c>ZDOTDIR</c> 上炸。钉「包含」的话这两类错都测不出来。
/// </para>
/// <para>
/// <b>⚠️ 期望值来自一次权威 oracle，不是抄实现。</b> 用 Node 把上游 <c>prepareShellActivity</c>
/// 的两份数组逐字复刻（只把私有目录钉成 <c>/tmp/dsh-shell-ORACLE</c>）再导出成 JSON，
/// 判据对照那份导出。⚠️ 但**「逐位相等判过 ≠ 独立 oracle 判过」**：同一份实现写两遍
/// 会一起错。所以另配**逐条语义判据**：每个 <c>builtin</c>／每处引号／每处 <c>&gt;|</c>
/// 各有一条「拿掉它就红」的钉子（见 <see cref="TheBashScriptKeepsEveryGuardThatMakesItSafe"/>）。
/// </para>
/// <para>
/// <b>⚠️ 平台判定是参数。</b> 上游第三个参数就是 <c>platform</c>，判据在
/// <c>darwin</c>／<c>linux</c>／<c>win32</c> 三档上各跑一遍。本机是 Windows，
/// 若读真实平台就一条 <c>darwin</c> 用例都跑不了。
/// </para>
/// </remarks>
public sealed class ShellActivityIntegrationTests
{
    private const string OracleDirectory = "/tmp/dsh-shell-ORACLE";

    private static ShellActivitySpawnSpec Spec(params string[] argv) => new(argv, ShellActivity: true);

    private static readonly ShellActivitySpawnSpec ZshSpec = Spec("/bin/zsh", "-i");

    /// <summary>
    /// 一比一：<c>leaves unsupported executables, platforms, and custom launch arguments untouched</c>。
    /// </summary>
    /// <remarks>
    /// <b>四条判定各钉一条，缺一条就会在别人的 shell 上动手。</b>
    /// ① 可执行名不认识（fish）；② 第二段不是 <c>-i</c>（<c>-l</c>）；
    /// ③ argv 多于两段（<c>-l -i</c>，那是登录 shell）；④ 调用方没要求；
    /// ⑤ 平台是 <c>win32</c>。
    /// </remarks>
    [Fact]
    public void LeavesUnsupportedExecutablesPlatformsAndCustomLaunchArgumentsUntouched()
    {
        Assert.False(ShellActivityIntegration.ShouldIntegrate(Spec("/bin/fish", "-i"), "darwin"));
        Assert.False(ShellActivityIntegration.ShouldIntegrate(Spec("/bin/zsh", "-l"), "darwin"));
        Assert.False(ShellActivityIntegration.ShouldIntegrate(Spec("/bin/zsh", "-l", "-i"), "darwin"));
        Assert.False(ShellActivityIntegration.ShouldIntegrate(
            new ShellActivitySpawnSpec(["/bin/zsh", "-i"], ShellActivity: false), "darwin"));
        Assert.False(ShellActivityIntegration.ShouldIntegrate(ZshSpec, "win32"));

        // 正对照：同一个 spec 在 darwin 上是「要集成」——否则上面五条在「恒 false」的实现里也全绿。
        Assert.True(ShellActivityIntegration.ShouldIntegrate(ZshSpec, "darwin"));
        Assert.True(ShellActivityIntegration.ShouldIntegrate(ZshSpec, "linux"));
        Assert.True(ShellActivityIntegration.ShouldIntegrate(Spec("/bin/bash", "-i"), "linux"));
        Assert.True(ShellActivityIntegration.ShouldIntegrate(Spec("bash", "-i"), "linux"));
        Assert.True(ShellActivityIntegration.ShouldIntegrate(Spec("zsh", "-i"), "linux"));
    }

    /// <summary>
    /// 补上游判据的一处缺口：可执行名按 <strong>basename</strong> 认，不是按整串认。
    /// </summary>
    /// <remarks>
    /// <b>按整串认会把绝对路径全判成「不认识」，而那正是最常见的调用形状。</b>
    /// 上游是 <c>basename(spec.argv[0])</c>；这条把 basename 的四个边界一起钉住：
    /// 带目录、末尾有斜杠、多重斜杠、以及「名字里含 bash 但不是 bash」。
    /// </remarks>
    [Fact]
    public void TheShellIsRecognizedByBaseNameOnly()
    {
        Assert.Equal(ShellKind.Zsh, ShellActivityIntegration.ShellKindOf("/bin/zsh"));
        Assert.Equal(ShellKind.Zsh, ShellActivityIntegration.ShellKindOf("zsh"));
        Assert.Equal(ShellKind.Bash, ShellActivityIntegration.ShellKindOf("/usr/local/bin/bash"));
        Assert.Equal(ShellKind.Bash, ShellActivityIntegration.ShellKindOf("/bin//bash"));

        // 末尾斜杠要忽略（Node 的 `path.posix.basename('/bin/zsh/')` 是 `zsh`）。
        Assert.Equal(ShellKind.Zsh, ShellActivityIntegration.ShellKindOf("/bin/zsh/"));

        // 名字里含但不是：按 basename 全串比，不做包含匹配。
        Assert.Null(ShellActivityIntegration.ShellKindOf("/bin/zsh5"));
        Assert.Null(ShellActivityIntegration.ShellKindOf("/bin/my-bash"));
        Assert.Null(ShellActivityIntegration.ShellKindOf("bashful"));

        // 空与缺省。
        Assert.Null(ShellActivityIntegration.ShellKindOf(null));
        Assert.Null(ShellActivityIntegration.ShellKindOf(string.Empty));
        Assert.Equal(string.Empty, ShellActivityIntegration.PosixBaseName("/"));
    }

    /// <summary>
    /// 补上游判据的一处缺口：<c>quote</c> 的撇号转义是 <c>'\''</c>。
    /// </summary>
    /// <remarks>
    /// <b>这是那份 .zshenv 第一行的唯一难点。</b> 单引号里放不进单引号，
    /// 要把串在那里切断、用一个反斜杠转义的撇号接上、再重新开引号。
    /// 写成 <c>\'</c> 或 <c>''</c> 都会让一个带撇号的 <c>ZDOTDIR</c> 在真 shell 里断成两段——
    /// 而那正是上游那条 <c>restores a quoted original ZDOTDIR</c> 判据用的串。
    /// </remarks>
    [Fact]
    public void ThePosixQuoteEscapesAnApostropheByClosingAndReopening()
    {
        Assert.Equal("'/tmp/x/state'", ShellActivityIntegration.Quote("/tmp/x/state"));
        Assert.Equal("'/shell config/user'\\''s $settings'", ShellActivityIntegration.Quote("/shell config/user's $settings"));

        // `$` 与反引号在单引号里是字面量——不许被转义（转了就是另一个串）。
        Assert.Equal("'a $b `c`'", ShellActivityIntegration.Quote("a $b `c`"));
        Assert.Equal("''", ShellActivityIntegration.Quote(string.Empty));
    }

    /// <summary>
    /// 一比一：bash 那份脚本的<strong>逐字全文</strong>。
    /// </summary>
    /// <remarks>
    /// <b>22 行、以空行结尾。</b> 期望值来自一次权威 oracle：用 Node 把上游
    /// <c>prepareShellActivity</c> 的 <c>bashLines</c> 逐字复刻（私有目录钉成
    /// <c>/tmp/dsh-shell-ORACLE</c>）再导出。末尾那个空串是契约——上游是
    /// <c>[...].join('\n')</c> 而数组最后一项是空串，于是全文以 <c>\n</c> 结尾。
    /// </remarks>
    [Fact]
    public void TheBashStartupScriptIsVerbatim()
    {
        var lines = ShellActivityIntegration.BashRcLines(OracleDirectory);

        Assert.Equal(
            [
                "[[ ! -r ~/.bashrc ]] || builtin source ~/.bashrc",
                "if (( BASH_VERSINFO[0] > 4 || (BASH_VERSINFO[0] == 4 && BASH_VERSINFO[1] >= 4) )) && [[ ! $(declare -p PROMPT_COMMAND PS0 2>/dev/null) =~ declare\\ -[^[:space:]]*r ]]; then",
                "  __dsh_shell_pid=$BASHPID; __dsh_shell_sequence=0",
                "  __dsh_shell_idle() {",
                "    local result=$?",
                "    if [[ $BASHPID == \"$__dsh_shell_pid\" ]]; then",
                "      (( ++__dsh_shell_sequence ))",
                "      local activity=idle",
                "      builtin trap -p >| '/tmp/dsh-shell-ORACLE/guards'",
                "      [[ ! -s '/tmp/dsh-shell-ORACLE/guards' ]] || activity=unknown",
                "      builtin printf '%s:%s:%s\\n' \"$BASHPID\" \"$__dsh_shell_sequence\" \"$activity\" >| '/tmp/dsh-shell-ORACLE/state'",
                "    fi",
                "    return \"$result\"",
                "  }",
                "  if [[ $(declare -p PROMPT_COMMAND 2>/dev/null) == \"declare -a \"* ]]; then",
                "    PROMPT_COMMAND+=(__dsh_shell_idle)",
                "  else",
                "    PROMPT_COMMAND=\"${PROMPT_COMMAND}\"$'\\n'\"__dsh_shell_idle\"",
                "  fi",
                "  PS0+='$(builtin printf '\\''%s:%s:busy'\\'' \"$__dsh_shell_pid\" \"$__dsh_shell_sequence\" >| '\\''/tmp/dsh-shell-ORACLE/state'\\'')'",
                "fi",
                string.Empty,
            ],
            lines);

        // 末尾那个空行是契约 ⇒ 全文以换行结尾。
        var rendered = ShellActivityIntegration.RenderScript(lines);
        Assert.EndsWith("\n", rendered, StringComparison.Ordinal);
        Assert.Equal(22, lines.Count);
    }

    /// <summary>
    /// 补上游判据的一处缺口：bash 脚本里每一处「安全护栏」都<strong>各有钉子</strong>。
    /// </summary>
    /// <remarks>
    /// <b>逐字相等判过 ≠ 每条护栏都被理解。</b> 逐字那一条在「实现与 oracle 一起错」时也是绿的；
    /// 这一条按<strong>每条护栏各自的存在理由</strong>逐个钉，拿掉任何一个都会红：
    /// <c>builtin</c>（防同名函数劫持）、<c>&gt;|</c>（防 <c>noclobber</c>）、
    /// <c>BASH_VERSINFO</c>（版本门）、readonly 探测、数组分支。
    /// </remarks>
    [Fact]
    public void TheBashScriptKeepsEveryGuardThatMakesItSafe()
    {
        var text = ShellActivityIntegration.RenderScript(ShellActivityIntegration.BashRcLines(OracleDirectory));

        // ① `builtin` 前缀：trap 与 printf 各一次，缺了就被用户的同名函数劫持。
        Assert.Contains("builtin trap -p", text, StringComparison.Ordinal);
        Assert.Contains("builtin printf '%s:%s:%s", text, StringComparison.Ordinal);

        // ② `>|` 而非 `>`：用户可能开了 noclobber（上游那条判据正是 `set -C`）。
        Assert.DoesNotContain(" > '/tmp/dsh-shell-ORACLE", text, StringComparison.Ordinal);
        Assert.Contains(">| '/tmp/dsh-shell-ORACLE/state'", text, StringComparison.Ordinal);
        Assert.Contains(">| '/tmp/dsh-shell-ORACLE/guards'", text, StringComparison.Ordinal);

        // ③ 版本门：低于 4.4 的 bash 没有可用的 PS0 行为。
        Assert.Contains("BASH_VERSINFO[0] > 4", text, StringComparison.Ordinal);
        Assert.Contains("BASH_VERSINFO[1] >= 4", text, StringComparison.Ordinal);

        // ④ readonly 探测：往 readonly 变量写会让整个 shell 报错。
        Assert.Contains("=~ declare\\ -[^[:space:]]*r", text, StringComparison.Ordinal);

        // ⑤ 数组 vs 标量两种 PROMPT_COMMAND 都要处理。
        Assert.Contains("declare -a", text, StringComparison.Ordinal);
        Assert.Contains("PROMPT_COMMAND+=(__dsh_shell_idle)", text, StringComparison.Ordinal);

        // ⑥ 子 shell 围栏：只有顶层的 BASHPID 才写状态。
        Assert.Contains("if [[ $BASHPID == \"$__dsh_shell_pid\" ]]", text, StringComparison.Ordinal);

        // ⑦ 保住上一条命令的退出码（否则用户看到 $? 变成 0）。
        Assert.Contains("    local result=$?", text, StringComparison.Ordinal);
        Assert.Contains("    return \"$result\"", text, StringComparison.Ordinal);

        // ⑧ 先 source 用户的 .bashrc（否则用户的配置被我们的 rcfile 顶掉）。
        Assert.StartsWith("[[ ! -r ~/.bashrc ]] || builtin source ~/.bashrc", text, StringComparison.Ordinal);

        // ⑨ PS0 那一行末尾的 `)` 是 `$(builtin printf …)` 的**闭合括号**。
        //    少了它，PS0 里就是一段未闭合的命令替换——整条提示符会坏，
        //    而活动状态从此永不更新（调用方只看到 unknown）。
        //    ⚠️ 这一处是本片被独立 oracle 抓出来的真 bug，所以要单独钉。
        //    断言写法：PS0 那一行必须以 `'\\'')'` 结尾——`state'` 里的收尾单引号被
        //    `quote` 转义成 `'\\''`，闭合括号落地，再由 `quote` 补一个外层单引号。
        var ps0Line = ShellActivityIntegration.BashRcLines(OracleDirectory)
            .Single(line => line.Contains("PS0+=", StringComparison.Ordinal));
        var apostrophe = (char)0x27;
        var backslash = (char)0x5C;
        Assert.EndsWith(
            string.Concat(apostrophe, backslash, apostrophe, apostrophe, ')', apostrophe),
            ps0Line);
    }

    /// <summary>
    /// 一比一（zsh 侧）：那份 <c>.zshenv</c> 的<strong>逐字全文</strong>，<c>ZDOTDIR</c> 未设。
    /// </summary>
    /// <remarks>
    /// <b>26 行、以空行结尾。</b> 第一行是 <c>unset ZDOTDIR</c>——原来没设就不该凭空给一个。
    /// </remarks>
    [Fact]
    public void TheZshStartupScriptIsVerbatimWhenZdotdirWasUnset()
    {
        var lines = ShellActivityIntegration.ZshEnvLines(OracleDirectory, originalZdotdir: null);

        Assert.Equal(
            [
                "unset ZDOTDIR",
                "[[ ! -r ${ZDOTDIR:-$HOME}/.zshenv ]] || builtin source \"${ZDOTDIR:-$HOME}/.zshenv\"",
                "typeset -g __dsh_shell_pid=$$ __dsh_shell_sequence=0",
                "__dsh_shell_activity() {",
                "  (( ZSH_SUBSHELL == 0 && $$ == __dsh_shell_pid )) || return",
                "  (( ++__dsh_shell_sequence ))",
                "  builtin printf '%s:%s:%s\\n' \"$$\" \"$__dsh_shell_sequence\" \"$1\" >| '/tmp/dsh-shell-ORACLE/state'",
                "  return 0",
                "}",
                "__dsh_shell_idle() {",
                "  { builtin trap; zle -F; } >| '/tmp/dsh-shell-ORACLE/guards'",
                "  if [[ $CONTEXT != start || -n $BUFFER ]]; then __dsh_shell_activity busy",
                "  elif [[ -s '/tmp/dsh-shell-ORACLE/guards' || -n ${(k)functions[(I)TRAP*]} ]]; then __dsh_shell_activity unknown",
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
            ],
            lines);
    }

    /// <summary>
    /// 一比一：<c>restores a quoted original ZDOTDIR before sourcing user startup files</c>
    /// （判据钉第一行的恢复与第二行的 source 顺序）。
    /// </summary>
    /// <remarks>
    /// <b>顺序是契约。</b> 先恢复用户的 <c>ZDOTDIR</c>、再 source 它的 <c>.zshenv</c>；
    /// 反了会让用户的启动文件看到<b>我们的</b>私有目录，于是它去那里找一个不存在的配置。
    /// 那个串里的撇号与 <c>$</c> 是上游判据原样用的。
    /// </remarks>
    [Fact]
    public void TheZshScriptRestoresAQuotedOriginalZdotdirBeforeSourcing()
    {
        const string Original = "/shell config/user's $settings";

        var lines = ShellActivityIntegration.ZshEnvLines(OracleDirectory, Original);

        Assert.Equal(
            [
                "ZDOTDIR='/shell config/user'\\''s $settings'",
                "[[ ! -r ${ZDOTDIR:-$HOME}/.zshenv ]] || builtin source \"${ZDOTDIR:-$HOME}/.zshenv\"",
            ],
            lines.Take(2));

        // 「先恢复、再 source」——两行顺序不可换。
        Assert.Contains("ZDOTDIR=", lines[0], StringComparison.Ordinal);
        Assert.Contains("builtin source", lines[1], StringComparison.Ordinal);
    }

    /// <summary>
    /// 补上游判据的一处缺口：zsh 脚本里每一处护栏也都<strong>各有钉子</strong>。
    /// </summary>
    /// <remarks>
    /// <b>子 shell 围栏、行编辑状态、陷阱探测</b>是这份脚本存在的三个理由，各钉一条。
    /// 另钉「<c>unset ZDOTDIR</c> 与 <c>ZDOTDIR=…</c> 是两条互斥的路」——
    /// 写成「总是设」会让原来没设的调用方凭空多一个变量。
    /// </remarks>
    [Fact]
    public void TheZshScriptKeepsEveryGuardThatMakesItSafe()
    {
        var text = ShellActivityIntegration.RenderScript(ShellActivityIntegration.ZshEnvLines(OracleDirectory, null));

        // ① 子 shell 围栏：子 shell 里 `$$` 不变但 ZSH_SUBSHELL 会变。
        Assert.Contains("(( ZSH_SUBSHELL == 0 && $$ == __dsh_shell_pid )) || return", text, StringComparison.Ordinal);

        // ② 行编辑还没结束就不是空闲（挡住 vared 与多行编辑被误读成空闲）。
        Assert.Contains("if [[ $CONTEXT != start || -n $BUFFER ]]; then __dsh_shell_activity busy", text, StringComparison.Ordinal);

        // ③ 自定义陷阱可能在没有终端输入时跑 ⇒ 只能报 unknown，不能报 idle。
        Assert.Contains("${(k)functions[(I)TRAP*]}", text, StringComparison.Ordinal);
        Assert.Contains("__dsh_shell_activity unknown", text, StringComparison.Ordinal);

        // ④ `builtin` 前缀。
        Assert.Contains("builtin printf", text, StringComparison.Ordinal);
        Assert.Contains("builtin trap", text, StringComparison.Ordinal);

        // ⑤ `>|` 而非 `>`（noclobber）。
        Assert.Contains(">| '/tmp/dsh-shell-ORACLE/state'", text, StringComparison.Ordinal);
        Assert.Contains(">| '/tmp/dsh-shell-ORACLE/guards'", text, StringComparison.Ordinal);

        // ⑥ 三种状态都要出现（idle／busy／unknown），缺一个就是「恒报同一种」。
        Assert.Contains("__dsh_shell_activity idle", text, StringComparison.Ordinal);
        Assert.Contains("__dsh_shell_activity busy", text, StringComparison.Ordinal);
        Assert.Contains("__dsh_shell_activity unknown", text, StringComparison.Ordinal);

        // ⑦ 原来没设 ZDOTDIR ⇒ 第一行必须是 unlike 分支（unset），不能凭空给一个值。
        Assert.Equal("unset ZDOTDIR", ShellActivityIntegration.ZshEnvLines(OracleDirectory, null)[0]);
        Assert.NotEqual("unset ZDOTDIR", ShellActivityIntegration.ZshEnvLines(OracleDirectory, "/x")[0]);
    }

    /// <summary>
    /// 补上游判据的一处缺口：两边的<strong>实际启动参数</strong>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>bash 侧：<c>--rcfile</c> 必须落在 <c>-i</c> 之前。</b> 顺序反了 bash 会忽略
    /// <c>--rcfile</c>，于是我们的集成根本没被读，而调用方只会看到「活动恒为 unknown」。
    /// <b><c>-i</c> 必须保留。</b>
    /// </para>
    /// <para>
    /// <b>zsh 侧：只改 <c>ZDOTDIR</c>，其余原样带过去。</b> 上游是
    /// <c>{ ...env, ZDOTDIR: directory }</c>——用户导出的别的变量都要留着。
    /// </para>
    /// </remarks>
    [Fact]
    public void TheLaunchKeepsTheInteractiveFlagAndOnlyOverridesWhatItMust()
    {
        Assert.Equal(
            ["/bin/bash", "--rcfile", "/tmp/dsh-shell-ORACLE/bashrc", "-i"],
            ShellActivityIntegration.BashLaunchArgv("/bin/bash", OracleDirectory));

        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/bin",
            ["ZDOTDIR"] = "/shell config/user's $settings",
            ["OTHER"] = "preserved",
        };

        var launch = ShellActivityIntegration.ZshLaunchEnvironment(environment, OracleDirectory);

        Assert.Equal(OracleDirectory, launch["ZDOTDIR"]);
        Assert.Equal("/usr/bin", launch["PATH"]);
        Assert.Equal("preserved", launch["OTHER"]);
        Assert.Equal(3, launch.Count);

        // 入参不许被改（上游是造新对象 `{ ...env, ZDOTDIR }`）。
        Assert.Equal("/shell config/user's $settings", environment["ZDOTDIR"]);

        // zsh 侧 argv 原样不动（上游 `spec.argv`）。
        Assert.Equal(["/bin/zsh", "-i"], ZshSpec.Argv);

        // zsh 侧**不**加 --rcfile（那是 bash 的东西）。
        Assert.DoesNotContain("--rcfile", ZshSpec.Argv);
    }

    /// <summary>
    /// 补上游判据的一处缺口：私有目录里的<strong>四个文件名</strong>各是上游的字面量。
    /// </summary>
    /// <remarks>
    /// <b>文件名是读写两侧的契约。</b> 写脚本的那半边用 <c>state</c>／<c>guards</c>，
    /// 读状态的那半边（留后那一片）必须用同一对名字。写成常量是为了让两侧共用同一份，
    /// 而不是各抄一遍字面量。
    /// </remarks>
    [Fact]
    public void ThePrivateFileNamesAreTheUpstreamLiterals()
    {
        Assert.Equal("bashrc", ShellActivityIntegration.BashRcFileName);
        Assert.Equal(".zshenv", ShellActivityIntegration.ZshEnvFileName);
        Assert.Equal("state", ShellActivityIntegration.StateFileName);
        Assert.Equal("guards", ShellActivityIntegration.GuardsFileName);

        // 真用到了那两个名字（不是定义了没人读）。
        Assert.Equal(
            "/tmp/dsh-shell-ORACLE/bashrc",
            ShellActivityIntegration.BashLaunchArgv("/bin/bash", OracleDirectory)[2]);
        Assert.Equal(OracleDirectory, ShellActivityIntegration.ZshLaunchEnvironment(
            new Dictionary<string, string>(StringComparer.Ordinal), OracleDirectory)["ZDOTDIR"]);
    }

    /// <summary>
    /// 补上游判据的一处缺口：脚本里的路径<strong>真的跟着目录走</strong>。
    /// </summary>
    /// <remarks>
    /// <b>换个目录，脚本就换个路径。</b> 这条挡的是「把 <c>/tmp/dsh-shell-ORACLE</c>
    /// 写死在模板里」——那种实现在上一条逐字判据里也是绿的（因为 oracle 就是那个目录）。
    /// </remarks>
    [Fact]
    public void TheScriptPathsFollowThePrivateDirectory()
    {
        var bashA = ShellActivityIntegration.RenderScript(ShellActivityIntegration.BashRcLines("/tmp/a"));
        var bashB = ShellActivityIntegration.RenderScript(ShellActivityIntegration.BashRcLines("/tmp/b"));

        Assert.Contains(">| '/tmp/a/state'", bashA, StringComparison.Ordinal);
        Assert.Contains(">| '/tmp/b/state'", bashB, StringComparison.Ordinal);
        Assert.DoesNotContain("/tmp/dsh-shell-ORACLE", bashA, StringComparison.Ordinal);
        Assert.NotEqual(bashA, bashB);

        var zshA = ShellActivityIntegration.RenderScript(ShellActivityIntegration.ZshEnvLines("/tmp/a", null));
        var zshB = ShellActivityIntegration.RenderScript(ShellActivityIntegration.ZshEnvLines("/tmp/b", null));
        Assert.Contains(">| '/tmp/a/state'", zshA, StringComparison.Ordinal);
        Assert.NotEqual(zshA, zshB);

        // 末尾带斜杠的目录不该拼出双斜杠。
        var trailing = ShellActivityIntegration.RenderScript(
            ShellActivityIntegration.BashRcLines("/tmp/c/"));
        Assert.Contains(">| '/tmp/c/state'", trailing, StringComparison.Ordinal);
        Assert.DoesNotContain("//state", trailing, StringComparison.Ordinal);
    }

    /// <summary>
    /// 补上游判据的一处缺口：三态的词表是上游的字面量，且 <c>unknown</c> 不是 <c>idle</c>。
    /// </summary>
    /// <remarks>
    /// <b><c>idle</c> 要正面证据；证明不了必须是 <c>unknown</c>。</b>
    /// 把 <c>unknown</c> 读成 <c>idle</c> 会让回收路径在一个还在跑的 shell 上动手。
    /// </remarks>
    [Fact]
    public void TheActivityStateVocabularyIsTheUpstreamLiterals()
    {
        Assert.Equal("idle", TerminalActivityStates.ToWire(TerminalActivityState.Idle));
        Assert.Equal("busy", TerminalActivityStates.ToWire(TerminalActivityState.Busy));
        Assert.Equal("unknown", TerminalActivityStates.ToWire(TerminalActivityState.Unknown));

        // 三态互不相等——把它们折叠成两态的实现会在这里红。
        Assert.Equal(3, new HashSet<string>(StringComparer.Ordinal)
        {
            TerminalActivityStates.ToWire(TerminalActivityState.Idle),
            TerminalActivityStates.ToWire(TerminalActivityState.Busy),
            TerminalActivityStates.ToWire(TerminalActivityState.Unknown),
        }.Count);

        Assert.Equal(TerminalActivityState.Unknown, new SubprocessTerminalActivity(TerminalActivityState.Unknown, 7).State);
        Assert.Equal(7, new SubprocessTerminalActivity(TerminalActivityState.Unknown, 7).Revision);
    }
}
