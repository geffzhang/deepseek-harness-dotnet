namespace Dsh.Tools;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// 跨私有 runner 边界的有界错误字段（上游 <c>SerializedRunnerError</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 形状差：上游用 <c>unknown</c> 承载「一个 Node 形状的错误」，本仓用强类型记录。</b>
/// 上游 <c>serializeRunnerError</c> 从任意 <c>unknown</c> 上读 <c>name</c>／<c>message</c>／
/// <c>code</c>／<c>syscall</c>／<c>path</c>，只有<strong>字符串</strong>的那三个可选字段被留下；
/// 其余一律丢弃（不是报错，是<strong>不带</strong>）。本仓照抄这个白名单。
/// </para>
/// <para>
/// <b>为什么「有界」是这一层的全部内容。</b> 这条边界跨进程：父进程把失败写进私有文件，
/// 子进程（bootstrap）读它。字段必须是<strong>有界的白名单</strong>——不是「把整个错误对象序列化过去」。
/// 上游 <c>errno</c>／<c>spawnargs</c> 这些字段就是被这一层丢掉的：
/// <c>errno</c> 是平台私有的号码，<c>spawnargs</c> 可能很大且可能含敏感内容。
/// </para>
/// </remarks>
/// <param name="Name">错误的名字（上游 <c>Error.name</c>）。</param>
/// <param name="Message">错误的消息（上游 <c>Error.message</c>）。</param>
/// <param name="Code">Node 形状的 <c>code</c>；上游没有就缺席。</param>
/// <param name="Syscall">Node 形状的 <c>syscall</c>；上游没有就缺席。</param>
/// <param name="Path">Node 形状的 <c>path</c>；上游没有就缺席。</param>
public sealed record SerializedRunnerError(
    string Name,
    string Message,
    string? Code = null,
    string? Syscall = null,
    string? Path = null);

/// <summary>Linux 启动请求：目标 cwd ＋ 完整环境，以及可选的控制通道。</summary>
/// <param name="Cwd">目标工作目录。</param>
/// <param name="Env">完整环境（不是覆盖层）。</param>
/// <param name="Control">控制通道；<see langword="null"/> 表示没有。</param>
public sealed record LinuxLaunchRequest(string Cwd, IReadOnlyDictionary<string, string> Env, string? Control = null);

/// <summary>Windows 启动请求：父进程发给 runner 的<strong>唯一</strong>一条启动消息。</summary>
/// <param name="Cwd">目标工作目录。</param>
/// <param name="Env">完整环境。</param>
/// <param name="Control">控制通道；<see langword="null"/> 表示没有。</param>
public sealed record WindowsStartRequest(string Cwd, IReadOnlyDictionary<string, string> Env, string? Control = null);

/// <summary>一次 Linux 启动前失败（上游 <c>LinuxStartupError</c>）。</summary>
/// <param name="Error">有界的错误字段。</param>
public sealed record LinuxStartupError(SerializedRunnerError Error);

/// <summary>
/// 一个已连上的 Windows runner 只可能发出的两类直接结果。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么是 <c>union</c> 而不是抽象记录。</b> 两支互斥：<c>target-exit</c> 带退出码，
/// <c>error</c> 带错误记录——「既有退出码又有错误」在类型上不存在。
/// 这一族不过 <c>object?</c> 边界（父进程与 runner 都在本进程内经 IPC 消息分派），
/// 所以联合的穷尽性检查（<c>CS8509</c>）用得上。
/// </para>
/// </remarks>
public union WindowsRunnerResult(WindowsRunnerResult.TargetExit, WindowsRunnerResult.Failure)
{
    /// <summary>目标进程自己退了，退出码合法。</summary>
    /// <param name="ExitCode">退出码；非负安全整数。</param>
    public sealed record TargetExit(long ExitCode);

    /// <summary>runner 自己在执行目标之前就失败了。</summary>
    /// <param name="Error">有界的错误字段。</param>
    public sealed record Failure(SerializedRunnerError Error);
}

/// <summary>一个 Linux 启动前失败在私有文件里留下的形状。</summary>
/// <param name="Directory">这次启动的私有目录。</param>
/// <param name="RequestPath">启动请求文件的路径。</param>
/// <param name="StartupErrorPath">启动前失败文件的路径。</param>
public sealed record LinuxLaunchFiles(string Directory, string RequestPath, string StartupErrorPath);

/// <summary>runner 协议被违反时抛出的错误。</summary>
/// <remarks>
/// <para>
/// <b>那些文案是契约的一部分。</b> 上游每条 <c>throw new Error('…')</c> 的文案各不相同，
/// 而上游判据用 <c>toThrow('invalid Linux launch request')</c> 这类<strong>子串</strong>匹配。
/// 本仓逐字保留那九段文案（否则判据要重写成判「哪一类」而不是「哪一种」），
/// 但<strong>不</strong>把它做成带 <c>Code</c> 的 <c>HarnessError</c>：
/// 这一层跨进程、异常只在这条边界上被读一次，稳定的机器码在这里没有消费方。
/// </para>
/// </remarks>
public sealed class RunnerProtocolException : Exception
{
    /// <summary>用一条消息构造。</summary>
    /// <param name="message">消息。</param>
    public RunnerProtocolException(string message)
        : base(message)
    {
    }
}

/// <summary>跨 runner 边界传过来的错误（上游 <c>deserializeRunnerError</c> 的产物）。</summary>
/// <remarks>
/// <para>
/// <b>⚠️ 形状差：上游的 <c>name</c> 是错误对象上的一个<strong>数据属性</strong>。</b>
/// 上游 <c>Object.assign(new Error(...), { name: 'SpawnError' })</c> 能把它改成任意字符串，
/// 而 .NET 的 <see cref="Exception.Name"/> 是只读的（读 CLR 类型名）。于是本仓把它做成
/// <see cref="Name"/> 这个<strong>被携带的数据</strong>——序列化时读的是它，不是类型名。
/// </para>
/// <para>
/// <b>那三个可选字段用 <see cref="Exception.Data"/> 承载</b>（本仓既有约定，
/// <c>Dsh.Boot.AppBoot</c> 的崩溃诊断就靠它读 Node 形状的 <c>code</c>／<c>syscall</c>／<c>path</c>）。
/// <strong>缺席就是缺席</strong>——字典里没有这一项，不是「这一项的值是 <see langword="null"/>」。
/// </para>
/// </remarks>
public sealed class RunnerError : Exception
{
    /// <summary>造一条跨边界的错误。</summary>
    /// <param name="name">错误的名字（上游 <c>Error.name</c>）。</param>
    /// <param name="message">错误的消息。</param>
    public RunnerError(string name, string message)
        : base(message)
    {
        _name = name;
    }

    private readonly string _name;

    /// <summary>错误的名字；上游那里是一个可被改写的数据属性，这里是被携带的数据。</summary>
    /// <remarks>
    /// <b>⚠️ 形状差：.NET 的 <see cref="Exception"/> <strong>没有</strong> <c>Name</c> 属性。</b>
    /// 上游的 <c>error.name</c> 是 JavaScript <c>Error</c> 对象上的一个<strong>数据属性</strong>，
    /// 而 .NET 的 <see cref="Exception"/> 只有 <see cref="Exception.Message"/>／
    /// <see cref="Exception.StackTrace"/> 这些成员——「错误叫什么」在本仓是
    /// <see cref="Dsh.Ai.HarnessError.Name"/> 那一族自立的约定（取 CLR 类型名）。
    /// 于是这里把上游那个数据属性显式<strong>带进来</strong>：不叫 <c>ErrorName</c>，
    /// 就叫 <c>Name</c>——它就是「这个错误叫什么」这件事本身。
    /// </remarks>
    public string Name => _name;
}

/// <summary>
/// 封闭的私有 runner 传输协议（上游 <c>subprocess-local/src/runner-protocol.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落的是<strong>纯协议层</strong>：消息的形状、严格校验、以及有界错误字段。</b>
/// 上游那个文件里另外几件事（建私有目录、写 0600 文件、清理残留）依赖真文件系统与 POSIX 权限位，
/// 而且上游判据里那几条要用 <c>vi.spyOn(JSON, 'stringify')</c> 注入序列化失败——
/// 那是<strong>改设计</strong>（本仓没有「模块导出可替换」这一层），
/// 所以本片<strong>不</strong>落文件 I/O 那一半，如实留后。
/// </para>
/// <para>
/// <b>核心语义只有一条：<strong>未受信的载荷必须被严格拒绝</strong>。</b>
/// 这条边界跨进程：父进程与子进程之间只传 JSON，且那份 JSON 是<strong>对手可写</strong>的
/// （子进程在自己的命名空间里，任何本地用户都可能抢先写那个路径）。于是：
/// 键集合必须<strong>恰好</strong>是允许的那几个（多一个键也要拒——多出来的键可能携带
/// 另一个语义层的载荷，让读者按错的解释去读）；可选字段必须是字符串（不是数字、不是对象）。
/// 宽松的解析器在这里不是「宽容」，是<strong>把对方的输入当自己的约定</strong>。
/// </para>
/// <para>
/// <b>⚠️ 形状差：本仓的输入是 <see cref="JsonNode"/> 而不是 <c>unknown</c>。</b>
/// 上游判据直接把一个 JS 对象字面量交给解析函数；本仓对应的形状是
/// <see cref="JsonObject"/>（用 <c>JsonNode.Parse</c> 造）。这不是便利选择：
/// <c>JsonNode</c> 能区分「键在那里但值是 <c>null</c>」与「键不在那里」，
/// 而 <c>object?</c> 做不到——那正是「可选字段必须是字符串」这条判据的观察面。
/// </para>
/// </remarks>
public static class RunnerProtocol
{
    /// <summary>控制通道的唯一合法取值。</summary>
    private const string PipeControl = "pipe";

    /// <summary>JavaScript 的最大安全整数（<c>Number.MAX_SAFE_INTEGER</c>）。</summary>
    private const long MaxSafeInteger = 9007199254740991L;

    /// <summary>Linux 启动请求里必填的键。</summary>
    private static readonly IReadOnlyList<string> LinuxRequestRequired = ["cwd", "env"];

    /// <summary>Linux 启动请求里允许出现的可选键。</summary>
    private static readonly IReadOnlyList<string> LinuxRequestOptional = ["control"];

    /// <summary>Windows 启动请求里必填的键。</summary>
    private static readonly IReadOnlyList<string> WindowsStartRequired = ["type", "cwd", "env"];

    /// <summary>Windows 启动请求里允许出现的可选键。</summary>
    private static readonly IReadOnlyList<string> WindowsStartOptional = ["control"];

    /// <summary>Windows 直接结果「目标退出」分支里必填的键。</summary>
    private static readonly IReadOnlyList<string> TargetExitRequired = ["type", "exitCode"];

    /// <summary>有界错误记录里必填的键。</summary>
    private static readonly IReadOnlyList<string> ErrorRequired = ["name", "message"];

    /// <summary>有界错误记录里允许出现的可选键。</summary>
    private static readonly IReadOnlyList<string> ErrorOptional = ["code", "syscall", "path"];

    /// <summary>
    /// 严格解析 Linux 启动请求（上游 <c>consumeLinuxLaunchRequest</c> 的校验那一半）。
    /// </summary>
    /// <param name="value">未受信的载荷。</param>
    /// <returns>校验过的请求。</returns>
    /// <exception cref="RunnerProtocolException">载荷不合形状。</exception>
    public static LinuxLaunchRequest ParseLinuxLaunchRequest(JsonNode? value)
    {
        const string message = "subprocess runner received an invalid Linux launch request";

        if (value is not JsonObject record)
        {
            throw Invalid(message);
        }

        RequireExactKeys(record, LinuxRequestRequired, LinuxRequestOptional, message);

        if (record["cwd"] is not JsonValue cwdValue || cwdValue.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid(message);
        }

        var environment = ReadStringRecord(record["env"], message);

        return new LinuxLaunchRequest(
            cwdValue.GetValue<string>(),
            environment,
            ReadControl(record, message));
    }

    /// <summary>
    /// 严格解析 Windows 启动消息（上游 <c>parseWindowsStartRequest</c>）。
    /// </summary>
    /// <param name="value">未受信的载荷。</param>
    /// <returns>校验过的请求。</returns>
    /// <exception cref="RunnerProtocolException">载荷不合形状。</exception>
    public static WindowsStartRequest ParseWindowsStartRequest(JsonNode? value)
    {
        const string message = "subprocess runner received an invalid Windows start request";

        if (value is not JsonObject record)
        {
            throw Invalid(message);
        }

        RequireExactKeys(record, WindowsStartRequired, WindowsStartOptional, message);

        if (record["type"] is not JsonValue typeValue
            || typeValue.GetValueKind() != JsonValueKind.String
            || typeValue.GetValue<string>() != "start")
        {
            throw Invalid(message);
        }

        if (record["cwd"] is not JsonValue cwdValue || cwdValue.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid(message);
        }

        var environment = ReadStringRecord(record["env"], message);

        return new WindowsStartRequest(
            cwdValue.GetValue<string>(),
            environment,
            ReadControl(record, message));
    }

    /// <summary>
    /// 判定一条载荷<strong>恰好</strong>是那个无载荷的 Windows 终止控制
    /// （上游 <c>isWindowsTerminateRequest</c>）。
    /// </summary>
    /// <param name="value">未受信的载荷。</param>
    /// <returns>恰好是 <c>{ type: 'terminate' }</c> 时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>「恰好」是这条的全部内容。</b> 上游的终止消息没有载荷——多一个键就意味着
    /// 对方在期待某种别的语义（也许将来是「带理由的终止」），本仓照上游的此刻语义拒绝。
    /// </remarks>
    public static bool IsWindowsTerminateRequest(JsonNode? value) =>
        value is JsonObject record
        && HasExactKeys(record, ["type"])
        && record["type"] is JsonValue typeValue
        && typeValue.GetValueKind() == JsonValueKind.String
        && typeValue.GetValue<string>() == "terminate";

    /// <summary>
    /// 严格解析 Windows runner 的两条直接结果之一（上游 <c>parseWindowsRunnerResult</c>）。
    /// </summary>
    /// <param name="value">未受信的载荷。</param>
    /// <returns>校验过的结果。</returns>
    /// <exception cref="RunnerProtocolException">载荷不合形状。</exception>
    public static WindowsRunnerResult ParseWindowsRunnerResult(JsonNode? value)
    {
        if (value is not JsonObject record)
        {
            throw Invalid("subprocess runner emitted an invalid Windows result");
        }

        if (record["type"] is not JsonValue typeValue || typeValue.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid("subprocess runner emitted an invalid Windows result");
        }

        var type = typeValue.GetValue<string>();
        if (type == "error")
        {
            return new WindowsRunnerResult.Failure(ParseErrorResult(record));
        }

        if (type == "target-exit")
        {
            const string message = "subprocess runner emitted an invalid target-exit result";

            RequireExactKeys(record, TargetExitRequired, [], message);

            if (!TryReadNonNegativeSafeInteger(record["exitCode"], out var exitCode))
            {
                throw Invalid(message);
            }

            return new WindowsRunnerResult.TargetExit(exitCode);
        }

        throw Invalid($"subprocess runner emitted an unknown Windows result: {type}");
    }

    /// <summary>
    /// 严格解析 Linux 启动前失败（上游 <c>readLinuxStartupError</c> 的校验那一半）。
    /// </summary>
    /// <param name="value">未受信的载荷。</param>
    /// <returns>校验过的失败。</returns>
    /// <exception cref="RunnerProtocolException">载荷不合形状。</exception>
    public static LinuxStartupError ParseLinuxStartupError(JsonNode? value)
    {
        if (value is not JsonObject record)
        {
            throw Invalid("subprocess runner emitted an invalid startup error");
        }

        return new LinuxStartupError(ParseErrorResult(record));
    }

    /// <summary>
    /// 从一个绝对定位器派生出这次 Linux 启动的三个私有路径
    /// （上游 <c>linuxLaunchFilesFromLocator</c>）。
    /// </summary>
    /// <param name="requestPath">启动请求文件的<strong>绝对</strong>路径。</param>
    /// <returns>这次启动的三个私有路径。</returns>
    /// <exception cref="RunnerProtocolException">
    /// 定位器不是绝对路径，或者文件名不是 <c>launch-request.json</c>。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>为什么文件名要钉死。</b> 这个定位器是父进程交给子进程的**唯一**入口；
    /// 如果什么路径都能被当成启动请求，那么「父进程说去 A 目录」与「对方把 B 目录的请求
    /// 塞进来」就分不出来了。文件名是这条契约里唯一一个由调用方约定的常量。
    /// </para>
    /// <para>
    /// <b>⚠️ 形状差：路径语义的平台差别。</b> 上游的 <c>isAbsolute</c>／<c>dirname</c>／
    /// <c>basename</c> 走的是 Node 的 <c>path</c> 模块，在 Windows 上是 win32 语义。
    /// 本仓用 <see cref="Path"/> 的当前平台语义：<see cref="Path.IsPathRooted"/> 对应
    /// <c>isAbsolute</c>，<see cref="Path.GetDirectoryName"/> 对应 <c>dirname</c>，
    /// <see cref="Path.GetFileName"/> 对应 <c>basename</c>。判据只钉
    /// 「相对定位器被拒」与「兄弟路径派生正确」这两件<strong>跨平台一致</strong>的事。
    /// </para>
    /// </remarks>
    public static LinuxLaunchFiles LinuxLaunchFilesFromLocator(string requestPath)
    {
        ArgumentNullException.ThrowIfNull(requestPath);

        if (!Path.IsPathRooted(requestPath)
            || !string.Equals(Path.GetFileName(requestPath), "launch-request.json", StringComparison.Ordinal))
        {
            throw Invalid("subprocess runner received an invalid Linux launch-request locator");
        }

        var directory = Path.GetDirectoryName(requestPath)
            ?? throw Invalid("subprocess runner received an invalid Linux launch-request locator");

        return new LinuxLaunchFiles(
            directory,
            requestPath,
            Path.Combine(directory, "startup-error.json"));
    }

    /// <summary>
    /// 把一条已校验的有界错误记录还原成一条错误（上游 <c>deserializeRunnerError</c>）。
    /// </summary>
    /// <param name="serialized">有界的错误字段。</param>
    /// <returns>一条带同样名字、消息与三个可选字段的错误。</returns>
    /// <remarks>
    /// <b>三个可选字段<strong>缺席</strong>就是缺席。</b> 上游用 <c>Object.assign</c> 只在字段
    /// 存在时挂上去，于是「没有 <c>code</c>」的错误上<strong>没有</strong> <c>code</c> 这个属性
    /// ——不是 <c>code: undefined</c>。本仓用 <see cref="Exception.Data"/> 承载那三个字段，
    /// 缺席就是<strong>字典里没有这一项</strong>，不是「这一项的值是 <see langword="null"/>」。
    /// </remarks>
    public static Exception DeserializeRunnerError(SerializedRunnerError serialized)
    {
        ArgumentNullException.ThrowIfNull(serialized);

        var error = new RunnerError(serialized.Name, serialized.Message);
        if (serialized.Code is not null) error.Data["code"] = serialized.Code;
        if (serialized.Syscall is not null) error.Data["syscall"] = serialized.Syscall;
        if (serialized.Path is not null) error.Data["path"] = serialized.Path;

        return error;
    }

    /// <summary>
    /// 把一个进程边界上捕获到的失败压成有界的错误字段（上游 <c>serializeRunnerError</c>）。
    /// </summary>
    /// <param name="error">捕获到的失败。</param>
    /// <returns>有界的错误字段。</returns>
    /// <remarks>
    /// <para>
    /// <b>那三个可选字段只从 <see cref="Exception.Data"/> 里取，而且必须是<strong>字符串</strong>。</b>
    /// 上游读的是任意对象上的任意类型属性，非字符串的<strong>直接丢掉</strong>（不是报错）。
    /// 本仓照抄这个处置：<see cref="Exception.Data"/> 里放进去一个数字 <c>code</c> 时，
    /// 结果里<strong>没有</strong> <c>code</c>——而不是把它变成字符串。
    /// 这与「诊断函数不把不可信字段当证据」（§481）是同一条纪律。
    /// </para>
    /// <para>
    /// <b>名字读的是被携带的数据，不是 CLR 类型名</b>（普通异常例外——它没有携带的名字，
    /// 于是取它的 CLR 类型名）。上游的 <c>name</c> 同样是数据属性：
    /// <c>Object.assign(new Error('x'), { name: 'SpawnError' })</c> 之后它就是 <c>SpawnError</c>。
    /// </para>
    /// </remarks>
    public static SerializedRunnerError SerializeRunnerError(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var name = error is RunnerError runner ? runner.Name : error.GetType().Name;

        return new SerializedRunnerError(
            name,
            error.Message,
            StringField(error, "code"),
            StringField(error, "syscall"),
            StringField(error, "path"));
    }

    /// <summary>
    /// 把一个进程边界上捕获到的、非异常形状的失败压成有界的错误字段。
    /// </summary>
    /// <param name="failure">失败的字符串化结果。</param>
    /// <param name="name">错误的名字；默认是 <c>Error</c>（上游 <c>new Error(...)</c> 的名字）。</param>
    /// <returns>有界的错误字段。</returns>
    public static SerializedRunnerError SerializeRunnerError(string failure, string name = "Error") =>
        new(name, failure);

    /// <summary>从一个错误记录里读出 <c>code</c>／<c>syscall</c>／<c>path</c> 三个字段之一（必须是字符串）。</summary>
    /// <param name="error">错误。</param>
    /// <param name="field">字段名。</param>
    /// <returns>字符串值；没有这一项、或者它不是字符串时为 <see langword="null"/>。</returns>
    private static string? StringField(Exception error, string field)
    {
        if (!error.Data.Contains(field)) return null;

        return error.Data[field] as string;
    }

    /// <summary>读一个「值必须是字符串」的映射。</summary>
    /// <param name="node">载荷里那个键的值。</param>
    /// <param name="message">不合形状时要抛的消息。</param>
    /// <returns>逐键的字符串映射。</returns>
    private static IReadOnlyDictionary<string, string> ReadStringRecord(JsonNode? node, string message)
    {
        if (node is not JsonObject map)
        {
            throw Invalid(message);
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, entry) in map)
        {
            if (entry is not JsonValue text || text.GetValueKind() != JsonValueKind.String)
            {
                throw Invalid(message);
            }

            environment[name] = text.GetValue<string>();
        }

        return environment;
    }

    /// <summary>读出可选的控制通道；值必须是 <c>pipe</c>，否则整个载荷无效。</summary>
    /// <param name="record">载荷。</param>
    /// <param name="message">不合形状时要抛的消息。</param>
    /// <returns>控制通道；缺席时为 <see langword="null"/>。</returns>
    private static string? ReadControl(JsonObject record, string message)
    {
        if (!record.ContainsKey("control")) return null;

        if (record["control"] is not JsonValue controlValue
            || controlValue.GetValueKind() != JsonValueKind.String
            || controlValue.GetValue<string>() != PipeControl)
        {
            throw Invalid(message);
        }

        return PipeControl;
    }

    /// <summary>
    /// 严格解析一条错误结果里的错误字段（上游 <c>parseErrorResult</c>）。
    /// </summary>
    /// <param name="record">外层载荷。</param>
    /// <returns>有界的错误字段。</returns>
    /// <remarks>
    /// <b>⚠️ 检查顺序是契约的一部分：先形状，后类型。</b>
    /// 上游先问「这条结果的键集合对不对、错误字段对不对」，再问「<c>type</c> 是不是 <c>error</c>」。
    /// 于是 <c>{ type: 'unknown', error: {…坏字段…} }</c> 报的是
    /// <c>invalid error result</c>（形状先中），而 <c>{ type: 'unknown', error: {…好字段…} }</c>
    /// 报的是 <c>unknown error result</c>（形状过了、类型没过）。
    /// 把这两个顺序换掉，两条判据就会各红一条。
    /// </remarks>
    private static SerializedRunnerError ParseErrorResult(JsonObject record)
    {
        const string invalidShape = "subprocess runner emitted an invalid error result";

        RequireExactKeys(record, ["type", "error"], [], invalidShape);

        if (record["error"] is not JsonObject error)
        {
            throw Invalid(invalidShape);
        }

        RequireExactKeys(error, ErrorRequired, ErrorOptional, invalidShape);

        if (error["name"] is not JsonValue nameValue || nameValue.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid(invalidShape);
        }

        if (error["message"] is not JsonValue messageValue || messageValue.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid(invalidShape);
        }

        if (record["type"] is not JsonValue typeValue
            || typeValue.GetValueKind() != JsonValueKind.String
            || typeValue.GetValue<string>() != "error")
        {
            throw Invalid("subprocess runner emitted an unknown error result");
        }

        return new SerializedRunnerError(
            nameValue.GetValue<string>(),
            messageValue.GetValue<string>(),
            ReadOptionalString(error, "code", invalidShape),
            ReadOptionalString(error, "syscall", invalidShape),
            ReadOptionalString(error, "path", invalidShape));
    }

    /// <summary>读一个可选的字符串字段；缺席为 <see langword="null"/>，类型不对则整条载荷无效。</summary>
    /// <param name="record">载荷。</param>
    /// <param name="field">字段名。</param>
    /// <param name="message">不合形状时要抛的消息。</param>
    /// <returns>字符串值；缺席时为 <see langword="null"/>。</returns>
    private static string? ReadOptionalString(JsonObject record, string field, string message)
    {
        if (!record.ContainsKey(field)) return null;

        if (record[field] is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid(message);
        }

        return value.GetValue<string>();
    }

    /// <summary>
    /// 要求键集合<strong>恰好</strong>是「必填 ＋ 可选」：必填的缺一个、多一个不在名单里的键，都不行。
    /// </summary>
    /// <param name="record">载荷。</param>
    /// <param name="required">必填的键。</param>
    /// <param name="optional">允许出现的可选键。</param>
    /// <param name="message">不合形状时要抛的消息。</param>
    private static void RequireExactKeys(
        JsonObject record,
        IReadOnlyList<string> required,
        IReadOnlyList<string> optional,
        string message)
    {
        if (!HasExactKeys(record, required, optional))
        {
            throw Invalid(message);
        }
    }

    /// <summary>
    /// 判定键集合是否<strong>恰好</strong>是「必填 ＋ 可选」。
    /// </summary>
    /// <param name="record">载荷。</param>
    /// <param name="required">必填的键。</param>
    /// <param name="optional">允许出现的可选键。</param>
    /// <returns>形状对时为 <see langword="true"/>。</returns>
    private static bool HasExactKeys(
        JsonObject record,
        IReadOnlyList<string> required,
        IReadOnlyList<string>? optional = null)
    {
        foreach (var key in required)
        {
            if (!record.ContainsKey(key))
            {
                return false;
            }
        }

        var allowed = new HashSet<string>(required, StringComparer.Ordinal);
        if (optional is not null)
        {
            foreach (var key in optional)
            {
                allowed.Add(key);
            }
        }

        foreach (var (key, _) in record)
        {
            if (!allowed.Contains(key))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 读一个非负的 JavaScript 安全整数（上游 <c>Number.isSafeInteger(v) &amp;&amp; v &gt;= 0</c>）。
    /// </summary>
    /// <param name="node">载荷里那个键的值。</param>
    /// <param name="value">读出来的值。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    private static bool TryReadNonNegativeSafeInteger(JsonNode? node, out long value)
    {
        value = 0;

        if (node is not JsonValue scalar || scalar.GetValueKind() != JsonValueKind.Number)
        {
            return false;
        }

        if (scalar.TryGetValue<long>(out var wide))
        {
            value = wide;
            return wide >= 0 && wide <= MaxSafeInteger;
        }

        // 指数写法（`1e2`）在 JSON 里是「一个数」，JavaScript 那边读出来就是 100。
        if (scalar.TryGetValue<double>(out var real))
        {
            if (!double.IsFinite(real) || !double.IsInteger(real) || real < 0 || real > MaxSafeInteger)
            {
                return false;
            }

            value = (long)real;
            return true;
        }

        return false;
    }

    /// <summary>造一条协议错误。</summary>
    /// <param name="message">消息。</param>
    /// <returns>一条协议错误。</returns>
    private static RunnerProtocolException Invalid(string message) => new(message);
}
