namespace Dsh.Boot.AppBoot;

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Dsh.AtomicWrite;

/// <summary>
/// 启动器手里那三样东西（上游 <c>StartupDiagnosticContext</c>）：家目录、应用版本、选中的 profile。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游的注释写明"这里不含任何环境变量与插件配置"</b>，那是它存在的理由：这个上下文会被
/// 直接写进诊断报告，而报告的第一句就是"原始诊断里可能有凭据"。所以只有这三样**启动器本来就知道**的东西。
/// </para>
/// <para>
/// <b><see cref="Home"/> 是"家目录"本身，不是 <c>logs</c> 目录。</b> 拼 <c>logs</c> 由报告器做——
/// 上游也是 <c>join(context.home, 'logs')</c>；把这个层次挪给调用方，等于让每个调用方各自决定
/// 日志落在哪，而"落在 <c>$DSH_HOME/logs</c>"是这条诊断契约的一部分。
/// </para>
/// </remarks>
/// <param name="Home">Harness 家目录（<c>DSH_HOME</c> 解析后的值）。</param>
/// <param name="Version">应用版本，进报告的 <c>dshVersion</c>。</param>
/// <param name="Profile">本次启动选中的 profile 名，进报告的 <c>profile</c>。</param>
public sealed record StartupDiagnosticContext(string Home, string Version, string Profile);

/// <summary>
/// 报告器里两个"换得掉的东西"：时钟与报告编号。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么时钟是接缝。</b> 报告的名字与内容里各用了一次"现在"，而这两处**必须是同一个值**
/// （上游 <c>const now = new Date()</c> 一次，随后 <c>timestamp</c> 与文件名各用一次）。
/// 真时钟下"两次读差几毫秒"看起来完全正常，判据抓不到；固定时钟之后，"文件名里的时刻
/// 与 <c>timestamp</c> 键相同"这条才判得动。
/// </para>
/// <para>
/// <b>为什么编号是接缝。</b> 上游 <c>randomUUID()</c> 每次新值，判据是"两个并发失败得到两个文件"。
/// 真随机也能判——但判据会依赖"两次 GUID 不撞"这个概率假设。给一个可控序列之后，
/// "撞名"变成可构造的场景（第二次生成同一个 id ⇒ 独占创建失败 ⇒ 走回落），
/// 而"两个文件"那条仍然是纯行为判据。
/// </para>
/// </remarks>
public sealed record StartupReportingSeams
{
    /// <summary>接真实现的一组接缝。</summary>
    public static StartupReportingSeams Default { get; } = new();

    /// <summary>报告时刻的来源（上游 <c>new Date()</c>）。</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>报告编号（上游 <c>randomUUID()</c>）；写进文件名，用来让并发失败互不覆盖。</summary>
    public Func<Guid> NewReportId { get; init; } = static () => Guid.NewGuid();
}

/// <summary>
/// 启动失败时的那份诊断：一句话给终端，七键报告给文件（上游 <c>apps/cli/src/startup-diagnostics.ts</c>）。
/// </summary>
/// <remarks>
/// <b>它属于 <c>Dsh.Boot.AppBoot</c> 而不属于 CLI。</b> 上游把它放在 <c>apps/cli</c> 里，是因为那个包里
/// 只有一个入口；本仓的"报告长什么样"（<see cref="StartupReport"/> 的七个键、<see cref="JsInspect"/> 的排版、
/// <see cref="StartupLogRecord"/> 的形状）全在这一层。把渲染留在这、把"什么时候调"留给 CLI，
/// 判据才不用为了一个排版去起一整个命令行。
/// </remarks>
public static class StartupReporting
{
    /// <summary>报告开头那句警告（上游第 40 行的字面量）。</summary>
    /// <remarks>
    /// <b>它是报告的一部分，不是终端输出的一部分。</b> 上游把它拼进 <c>report</c> 而不是单独
    /// <c>write</c> 一次——因为它要**跟着那份文件走**：别人转手把文件发出去时，警告还在里面。
    /// 打到终端反而不需要它（终端上紧接着就是"完整诊断在某个路径"）。
    /// </remarks>
    public const string RawDiagnosticsWarning =
        "WARNING: Raw diagnostics may contain configuration or credential values from plugin errors. " +
        "Review before sharing.\n\n";

    /// <summary>新报告文件的权限位（上游 <c>0o600</c>：只有属主能读写）。</summary>
    /// <remarks>
    /// <b>为什么是 0600 而不是跟着 umask。</b> 报告里可能有凭据，而 <c>umask 022</c> 会让它默认变成
    /// <c>0644</c>——同机其他用户可读。上游显式写 <c>mode: 0o600</c>，本仓照抄；
    /// Windows 上这个位不起作用，测试也跳过那两条断言（与上游 <c>if (process.platform !== 'win32')</c> 同口径）。
    /// </remarks>
    private static readonly UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>新目录的权限位（上游 <c>0o700</c>）。</summary>
    private static readonly UnixFileMode OwnerOnlyDirectory =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>
    /// 打印启动摘要并把完整诊断存到 <c>$DSH_HOME/logs</c> 下（上游 <c>reportStartupFailure</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>它只做四件事，顺序本身就是契约。</b> ① 先把错误那一句话打到终端；② 把七键报告算好；
    /// ③ 建目录、独占创建、写进去；④ 成功就再说一句"完整诊断在 <c>{path}</c>"，
    /// 失败就把整份报告打出来。**四步写反哪一步都不报错**，而用户看到的东西全变了：
    /// 先写盘后说话 ⇒ 目录建不出来时终端上一句话都没有；回落时不打完整报告 ⇒ 用户拿着
    /// "could not write startup diagnostics" 却再也看不到那份诊断。
    /// </para>
    /// <para>
    /// <b>① 在 <see langword="try"/> 之外，这是有意的。</b> 上游的 <c>await write(...)</c> 在
    /// <c>try</c> 之前，于是"终端写不出去"会**上抛**，而不是被当成"写盘失败"再触发一次注定也失败的
    /// 回落写。判据就是"终端一失败，调用方拿到异常"——把 ① 挪进 <c>try</c> 那条用例立刻变红。
    /// </para>
    /// <para>
    /// <b>失败回落那一段也不在 <c>try</c> 里。</b> 上游的 <c>catch</c> 里那句 <c>await write(...)</c>
    /// 没有二次保护：第二次失败就让它抛。加一层"失败就吞"会把"终端彻底坏了"变成一次静默退出。
    /// </para>
    /// <para>
    /// <b>成功的句子与失败的句子差一个空格，而这个空格是判据。</b> 成功是
    /// <c>Full diagnostics: {path}</c>（冒号后一个空格再接路径）；失败是 <c>Full diagnostics:\n{report}</c>
    /// （冒号后直接换行）。上游那条用例正是靠 <c>not.toContain('Full diagnostics: ')</c> 区分两者——
    /// 用户看到的差别是"后面跟着路径"还是"后面跟着整份报告"，一个字都不该混。
    /// </para>
    /// <para>
    /// <b>一次读钟，两处用。</b> <c>timestamp</c> 键与文件名里的时刻是同一个值。上游写成
    /// <c>const now = new Date()</c> 之后复用，本仓照做——两次 <c>GetUtcNow()</c> 得到的差值是毫秒级，
    /// 看起来完全正常，但那意味着"报告里说的时刻"与"文件名说的时刻"不是一件事。
    /// </para>
    /// <para>
    /// <b>路径用 <see cref="Path.GetFullPath(string)"/> 归一，不用 <see cref="Path.Join(string, string)"/>。</b>
    /// 这条路径会**打给用户看**（落盘成功那条与失败时那句 <c>Full diagnostics: </c>），而
    /// <c>Path.Join</c> 不归一化、也不处理"第二个参数是绝对路径"。<c>DSH_HOME</c> 给的是相对路径时，
    /// 用户拿到的是一条"相对于他当时的卷目录"的路径——看着正常，复制出去就打不开（<c>C197</c> 的反面）。
    /// </para>
    /// <para>
    /// <b>写盘走 <see cref="IAtomicFileSystem"/> 的两个现成动作，不自己开一套。</b>
    /// <see cref="IAtomicFileSystem.CreateDirectory"/> 就是 <c>mkdir(recursive, 0o700)</c>，
    /// <see cref="IAtomicFileSystem.WriteNewAsync"/> 就是 <c>writeFile(…, { flag: 'wx', mode: 0o600 })</c>
    /// ——独占创建被翻译成"已存在 ⇒ <see cref="AtomicFileErrorCode.AlreadyExists"/>"。复用它的第二个好处是
    /// 判据能加壳（记录调用顺序、按需注入失败），而"独占创建真的是独占的"这件事只在真磁盘上才看得见。
    /// </para>
    /// </remarks>
    /// <param name="error">启动审计的失败（上游 <c>StartupError</c>）；报告里是它的第七个键。</param>
    /// <param name="context">家目录、版本、profile。</param>
    /// <param name="files">文件系统接缝；<see cref="IAtomicFileSystem.WriteNewAsync"/> 就是上游的 <c>flag: 'wx'</c>。</param>
    /// <param name="write">终端去处；<see langword="null"/> 表示写 stderr 并等它写完。</param>
    /// <param name="seams">时钟与编号；<see langword="null"/> 表示接真实现。</param>
    /// <returns>写完终端（并写完盘）的时候。</returns>
    /// <exception cref="Exception">终端写失败时原样上抛（上游同样 rejects）。</exception>
    public static async Task ReportStartupFailureAsync(
        Exception error,
        StartupDiagnosticContext context,
        IAtomicFileSystem files,
        Func<string, Task>? write = null,
        StartupReportingSeams? seams = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(files);

        seams ??= StartupReportingSeams.Default;
        var sink = write ?? WriteStderrAsync;

        var moment = seams.Clock.GetUtcNow();
        var stamp = StartupReport.IsoTimestamp(moment);
        var report =
            RawDiagnosticsWarning +
            JsInspect.Inspect(new StartupReport(
                moment,
                context.Version,
                RuntimeVersion,
                PlatformName(isWindows: OperatingSystem.IsWindows(), isMacOs: OperatingSystem.IsMacOS()),
                ArchName(RuntimeInformation.ProcessArchitecture),
                context.Profile,
                error)) +
            "\n";

        // ① 先说话。**在 try 之外**：终端写不出去要上抛，不能被当成"写盘失败"。
        await sink($"{error.Message}\n").ConfigureAwait(false);

        var logDirectory = Path.GetFullPath(Path.Combine(Path.GetFullPath(context.Home), "logs"));
        var logPath = Path.Combine(
            logDirectory,
            $"startup-{stamp.Replace(":", "-", StringComparison.Ordinal)}-{seams.NewReportId():D}.log");

        try
        {
            files.CreateDirectory(logDirectory, OwnerOnlyDirectory);
            await files.WriteNewAsync(logPath, Encoding.UTF8.GetBytes(report), OwnerOnlyFile).ConfigureAwait(false);
        }
        catch (Exception writeError) when (writeError is not OperationCanceledException)
        {
            // 回落：整份报告打到终端，**不宣称存到了某个路径**。
            await sink(
                $"\ndsh: warning: could not write startup diagnostics: {Describe(writeError)}\n" +
                $"Full diagnostics:\n{report}").ConfigureAwait(false);
            return;
        }

        await sink($"\nFull diagnostics: {logPath}\n").ConfigureAwait(false);
    }

    /// <summary>
    /// 默认的终端去处：写 stderr 并**等它写完**才返回（上游 <c>writeStderr</c> 的完成握手）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要一个函数而不是直接 <c>Console.Error.Write</c>。</b> 上游那个函数的整个价值在于
    /// "等回调"：进程在下一行就要退出（启动失败），没写完的那半句就丢了。C# 的
    /// <see cref="Console.Error"/> 是同步 <see cref="TextWriter"/>，<c>Write</c> 返回时已经落到
    /// 底层流——所以这里显式 <see cref="TextWriter.Flush"/> 一次，然后返回一个**已完成**的任务。
    /// </para>
    /// <para>
    /// <b>返回已完成任务不等于"判不了"。</b> "不写完不返回"这条判据打在**注入的**异步去处的
    /// 接缝上（任务没完成时调用不许返回），而"默认确实写 stderr"打在换掉 <see cref="Console.Error"/>
    /// 之后的那条用例上。两条各判一件事，缺哪条都会漏。
    /// </para>
    /// </remarks>
    private static Task WriteStderrAsync(string text)
    {
        Console.Error.Write(text);
        Console.Error.Flush();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 把一次写盘失败说成一句话（上游 <c>String(writeError)</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>形状是 <c>名字: 消息</c>，不带栈。</b> JS 的 <c>String(err)</c> 给出的就是
    /// <c>"Error: message"</c>；本仓写成 <c>类型名: 消息</c>——同形状，名字更具体
    /// （<c>AtomicFileSystemException</c> 比 <c>Error</c> 有用）。
    /// </para>
    /// <para>
    /// <b>不用 <see cref="Exception.ToString()"/>。</b> 它会把整个栈贴进用户终端，而这句话的读者是
    /// "启动失败、正在看最后几行输出"的人。这一处差异登记在 <c>C231</c>。
    /// </para>
    /// </remarks>
    private static string Describe(Exception error) => $"{error.GetType().Name}: {error.Message}";

    /// <summary>
    /// 运行时版本（上游 <c>process.version</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>不带 <c>v</c> 前缀。</b> Node 的 <c>process.version</c> 是 <c>"v22.22.2"</c>（实测），
    /// 本仓给 <c>"10.0.0"</c>。加 <c>v</c> 会让这一格读起来像"Node 10"，而这个键的含义本来就是
    /// "报告这台机器上跑的是什么运行时"——含糊比不一致更糟。
    /// </para>
    /// <para>
    /// <b>键名仍然是 <c>nodeVersion</c>。</b> 那是上游的字面量，改了就两份报告没法逐行对照；
    /// 键照抄、值放本仓的运行时（<c>C230</c>）。
    /// </para>
    /// </remarks>
    internal static string RuntimeVersion => Environment.Version.ToString();

    /// <summary>平台名（上游 <c>process.platform</c> 的三个取值）。</summary>
    /// <param name="isWindows">是不是 Windows。</param>
    /// <param name="isMacOs">是不是 macOS。</param>
    /// <returns><c>win32</c> / <c>darwin</c> / <c>linux</c>。</returns>
    /// <remarks>
    /// <b>参数是两个 <see langword="bool"/> 而不是直接问 <see cref="OperatingSystem"/>。</b>
    /// 上游那条三元式在 Windows 上只能走出一个分支，剩下两个"永远到不了"——把判定提到参数上之后，
    /// 三条分支在同一个用例里各走一遍（否则删掉 <c>darwin</c> 那一格没有任何判据会变红）。
    /// ⚠️ 其余平台的差异是载体差：Node 会报 <c>freebsd</c>/<c>aix</c>/<c>sunos</c>，而
    /// <see cref="OperatingSystem"/> 只区分 Windows / macOS / 其余，本仓一律报 <c>linux</c>。
    /// </remarks>
    internal static string PlatformName(bool isWindows, bool isMacOs) =>
        isWindows ? "win32" : isMacOs ? "darwin" : "linux";

    /// <summary>架构名，翻成 Node 的 <c>process.arch</c> 词汇。</summary>
    /// <param name="architecture">运行时报告的架构。</param>
    /// <returns>Node 词汇里的架构名。</returns>
    /// <remarks>
    /// <para>
    /// <b>十一个取值全部来自 Node 文档的原文</b>（<c>arm</c> / <c>arm64</c> / <c>ia32</c> /
    /// <c>loong64</c> / <c>mips</c> / <c>mipsel</c> / <c>ppc64</c> / <c>riscv64</c> / <c>s390</c> /
    /// <c>s390x</c> / <c>x64</c>），不是按 .NET 的枚举名想出来的。四处**不是**一一对应，
    /// 每一处都容易想当然：
    /// </para>
    /// <list type="bullet">
    /// <item><description><c>X86</c> 要报 <c>ia32</c>（不是 <c>x86</c>）；</description></item>
    /// <item><description><c>LoongArch64</c> 要报 <c>loong64</c>（不是 <c>loongarch64</c>）；</description></item>
    /// <item><description><c>Ppc64le</c> 要报 <c>ppc64</c>（Node 不分大小端）；</description></item>
    /// <item><description><c>Armv6</c> 与 <c>Arm</c> 都报 <c>arm</c>（Node 不区分 ARM 版本）。</description></item>
    /// </list>
    /// <para>
    /// <b>两条 Node 根本不会报的取值走回落。</b> <c>Wasm</c> 与 <c>Mips64</c> 在 Node 的词汇表里
    /// 没有对应项——一个 Node 二进制不可能编译到这两者上。回落取枚举名的小写，形状仍是"一个串"，
    /// 而"值不同"这件事在 Node 侧没有对照物，不构成可观察差异。
    /// </para>
    /// <para>
    /// <b>这个函数是纯的，所以每条分支都判得动。</b> 直接在方法体里问
    /// <see cref="RuntimeInformation.ProcessArchitecture"/> 的话，本机只能走到一条分支，
    /// 剩下九条"永远到不了"——删掉 <c>ia32</c> 那一格不会有任何用例变红。
    /// </para>
    /// </remarks>
    internal static string ArchName(Architecture architecture) => architecture switch
    {
        Architecture.X86 => "ia32",
        Architecture.X64 => "x64",
        Architecture.Arm => "arm",
        Architecture.Armv6 => "arm",
        Architecture.Arm64 => "arm64",
        Architecture.S390x => "s390x",
        Architecture.LoongArch64 => "loong64",
        Architecture.Ppc64le => "ppc64",
        Architecture.RiscV64 => "riscv64",
        _ => architecture.ToString().ToLowerInvariant(),
    };
}
