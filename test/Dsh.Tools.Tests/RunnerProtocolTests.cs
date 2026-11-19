using System.Text.Json.Nodes;

using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// 一比一上游 <c>subprocess-local/tests/spawn-runner.spec.ts</c> 的 <c>describe('closed runner protocol')</c>
/// 那一族里<strong>属于纯协议层</strong>的判据。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落纯协议面。</b> 上游那个 <c>describe</c> 里混着真文件系统那一半
/// （建私有目录、写 0600 文件、清理残留），而那几条判据要用
/// <c>vi.spyOn(JSON, 'stringify')</c> 注入序列化失败——那是<strong>改设计</strong>
/// （本仓没有「模块导出可替换」这一层），本片<strong>不</strong>落，如实留后。
/// </para>
/// <para>
/// <b>上游那五条 <c>it</c> 拆成本片六条判据。</b> 第一条「preserves the explicit control request
/// and rejects other transport values」与第四条「strictly rejects malformed Linux and Windows messages」
/// 都覆盖<strong>控制通道</strong>，但载荷形状不同（Linux 侧 / Windows 侧），拆开各钉一次；
/// 第二条「creates, consumes, reports through, and cleans one private Linux exchange」里的
/// <strong>报告</strong>那一半（<c>serializeRunnerError</c> → <c>readLinuxStartupError</c> →
/// <c>deserializeRunnerError</c>）是纯的，<strong>建目录／清理</strong>那一半不是，于是取纯的那半。
/// </para>
/// </remarks>
public class RunnerProtocolTests
{
    /// <summary>把一段 JSON 文本解析成载荷（上游判据里那些 JS 字面量的等价物）。</summary>
    private static JsonNode? Payload(string json) => JsonNode.Parse(json);

    /// <summary>上游那些 <c>toThrow('…')</c> 的文案是契约的一部分。</summary>
    /// <remarks>
    /// <b>消息逐字相等，不是子串。</b> 上游用 <c>toThrow('invalid Linux launch request')</c>
    /// 做的是<strong>子串</strong>匹配——但那是因为上游只有这一条消息含那几个词。
    /// 本仓有九段互不相同的文案（「invalid Linux launch request」与「invalid Windows start request」
    /// 就是其中两条），子串匹配会把「Linux 侧失败」与「Windows 侧失败」混成一条判据。
    /// 所以这里逐字相等——它才是本仓这条契约的准确形状。
    /// </remarks>
    private static void Throws(RunnerProtocolException expected, Action action)
    {
        var thrown = Assert.Throws<RunnerProtocolException>(action);
        Assert.Equal(expected.Message, thrown.Message);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // T591：显式控制请求被保留，其它传输值被拒。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>T591：Linux 与 Windows 两侧都保留显式的 <c>pipe</c> 控制通道。</summary>
    /// <remarks>
    /// <b>「保留」是这条的一半。</b> 上游那条判据先断言 <c>toEqual({ …, control: 'pipe' })</c>，
    /// 再断言别的传输值被拒。另一半（拒绝）在 T593。
    /// </remarks>
    [Fact]
    public void KeepsTheExplicitControlRequestOnBothSides()
    {
        var linux = RunnerProtocol.ParseLinuxLaunchRequest(
            Payload("""{ "cwd": "/target", "env": {}, "control": "pipe" }"""));

        Assert.Equal("/target", linux.Cwd);
        Assert.Empty(linux.Env);
        Assert.Equal("pipe", linux.Control);

        var windows = RunnerProtocol.ParseWindowsStartRequest(
            Payload("""{ "type": "start", "cwd": "C:\\target", "env": {}, "control": "pipe" }"""));

        Assert.Equal("C:\\target", windows.Cwd);
        Assert.Empty(windows.Env);
        Assert.Equal("pipe", windows.Control);
    }

    /// <summary>T592：控制通道<strong>缺席</strong>就是缺席（不是 <c>"pipe"</c>）。</summary>
    /// <remarks>
    /// <b>这一条钉的是「缺席 ≠ 默认值」。</b> 上游写的是
    /// <c>…value.control === undefined ? {} : { control: 'pipe' }</c>——控制通道没有就<strong>没有那个字段</strong>。
    /// 把它实现成「缺席就默认 <c>pipe</c>」会让每一次不带控制通道的启动都白开一条控制管道。
    /// </remarks>
    [Fact]
    public void AnAbsentControlChannelStaysAbsent()
    {
        var linux = RunnerProtocol.ParseLinuxLaunchRequest(Payload("""{ "cwd": "/target", "env": {} }"""));
        Assert.Null(linux.Control);

        var windows = RunnerProtocol.ParseWindowsStartRequest(
            Payload("""{ "type": "start", "cwd": "C:\\target", "env": {} }"""));
        Assert.Null(windows.Control);
    }

    /// <summary>T593：控制通道的<strong>其它</strong>取值一律被拒。</summary>
    /// <remarks>
    /// <b>只有 <c>pipe</c> 一个取值合法。</b> 上游把 <c>'ipc'</c> 写成非法值——它就是本仓这条判据
    /// 要钉的那个「别的传输值」。宽松接受它的后果是：子进程会以为自己有一条<strong>没有对应实现</strong>的控制管道。
    /// </remarks>
    [Fact]
    public void RejectsAnyOtherTransportValueForTheControlChannel()
    {
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Linux launch request"),
            () => RunnerProtocol.ParseLinuxLaunchRequest(
                Payload("""{ "cwd": "/target", "env": {}, "control": "ipc" }""")));

        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Windows start request"),
            () => RunnerProtocol.ParseWindowsStartRequest(
                Payload("""{ "type": "start", "cwd": "C:\\target", "env": {}, "control": "ipc" }""")));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // T594：一次完整的 Linux 私有交换（纯的那一半）。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>T594：有界错误字段经序列化 → 解析 → 反序列化后逐字保持。</summary>
    /// <remarks>
    /// <para>
    /// <b>「有界」是这条的主语。</b> 上游那个失败对象上除了 <c>name</c>／<c>message</c>／
    /// <c>code</c>／<c>syscall</c>／<c>path</c> 之外还有 <c>errno</c> 与 <c>spawnargs</c>——
    /// 那两个<strong>不</strong>出现在结果里（<c>errno</c> 是平台私有的号码，
    /// <c>spawnargs</c> 可能很大且可能含敏感内容）。
    /// </para>
    /// <para>
    /// <b>反序列化之后那三个可选字段要在错误<strong>上</strong>看得见</b>（本仓用
    /// <see cref="Exception.Data"/> 承载），而且<strong>缺席就是缺席</strong>。
    /// </para>
    /// </remarks>
    [Fact]
    public void CarriesTheBoundedErrorFieldsAcrossTheBoundary()
    {
        var failure = new RunnerError("SpawnError", "spawn missing");
        failure.Data["code"] = "ENOENT";
        failure.Data["syscall"] = "spawn tool";
        failure.Data["path"] = "tool";

        var serialized = RunnerProtocol.SerializeRunnerError(failure);

        Assert.Equal("SpawnError", serialized.Name);
        Assert.Equal("spawn missing", serialized.Message);
        Assert.Equal("ENOENT", serialized.Code);
        Assert.Equal("spawn tool", serialized.Syscall);
        Assert.Equal("tool", serialized.Path);

        // 上游那条 `toEqual` 钉的是**逐字相等**：多一个字段就红。
        Assert.Equal(
            new SerializedRunnerError("SpawnError", "spawn missing", "ENOENT", "spawn tool", "tool"),
            serialized);

        // 过一遍协议解析（父进程写进私有文件、子进程读它的那一段）。
        var parsed = RunnerProtocol.ParseLinuxStartupError(Payload(
            """{ "type": "error", "error": { "name": "SpawnError", "message": "spawn missing", "code": "ENOENT", "syscall": "spawn tool", "path": "tool" } }"""));

        Assert.Equal(
            new SerializedRunnerError("SpawnError", "spawn missing", "ENOENT", "spawn tool", "tool"),
            parsed.Error);

        var restored = RunnerProtocol.DeserializeRunnerError(parsed.Error);
        Assert.Equal("spawn missing", restored.Message);
        Assert.Equal("ENOENT", restored.Data["code"]);
        Assert.Equal("spawn tool", restored.Data["syscall"]);
        Assert.Equal("tool", restored.Data["path"]);
    }

    /// <summary>T595：缺席的可选字段<strong>不</strong>出现在结果里。</summary>
    /// <remarks>
    /// <b>这一条钉的是「不带」而不是「带空值」。</b> 上游的 <c>serializeRunnerError</c> 用条件展开
    /// （<c>…typeof node.code === 'string' ? { code: node.code } : {}</c>），所以没有 <c>code</c> 的错误
    /// 上<strong>没有</strong> <c>code</c> 这个属性——不是 <c>code: undefined</c>。
    /// 实现成「空串」或「null」都会让下游以为「拿到了一个空的 code」。
    /// </remarks>
    [Fact]
    public void AnAbsentOptionalFieldIsAbsentRatherThanEmpty()
    {
        var minimal = RunnerProtocol.DeserializeRunnerError(new SerializedRunnerError("Error", "minimal"));

        Assert.Equal("minimal", minimal.Message);
        Assert.False(minimal.Data.Contains("code"));
        Assert.False(minimal.Data.Contains("syscall"));
        Assert.False(minimal.Data.Contains("path"));

        // 上游那条判据的另一半：非异常形状的失败被包成 `new Error(String(value))`。
        var plain = RunnerProtocol.SerializeRunnerError("plain failure");
        Assert.Equal("Error", plain.Name);
        Assert.Equal("plain failure", plain.Message);
        Assert.Null(plain.Code);
        Assert.Null(plain.Syscall);
        Assert.Null(plain.Path);

        // ⚠️ 非字符串的 `code` 被**丢掉**（不是被变成字符串）。
        // 上游读的是任意对象上的任意类型属性，`typeof node.code === 'string'` 那一问不成立时
        // 那一项就**不出现**。把它变成 "2" 会伪造一个上游从不产生的诊断码。
        var numeric = new RunnerError("Error", "numeric");
        numeric.Data["code"] = 2;
        numeric.Data["syscall"] = "open";
        numeric.Data["path"] = 1;

        var serialized = RunnerProtocol.SerializeRunnerError(numeric);
        Assert.Null(serialized.Code);
        Assert.Equal("open", serialized.Syscall);
        Assert.Null(serialized.Path);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // T596：严格拒绝畸形消息。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>T596：Linux 启动请求与启动前失败被严格拒绝。</summary>
    /// <remarks>
    /// <para>
    /// <b>「严格」是这一族的主语。</b> 多一个键（<c>extra</c>）、<c>type</c> 不是 <c>error</c>、
    /// 整个载荷是 <c>null</c>——三种都拒。
    /// </para>
    /// <para>
    /// <b>⚠️ 两条失败的<strong>文案不同</strong>，这是契约的一部分。</b>
    /// 上游 <c>parseErrorResult</c> 先问形状、再问类型：形状不对报
    /// <c>invalid error result</c>，形状对了但 <c>type</c> 不是 <c>error</c> 报
    /// <c>unknown error result</c>。本仓的 <see cref="RunnerProtocol.ParseLinuxStartupError"/>
    /// 把「形状不对」与「类型不对」**分成两条**（上游那个读文件的那一半把两者合成一条，
    /// 因为它先看 <c>type</c>）。
    /// </para>
    /// </remarks>
    [Fact]
    public void StrictlyRejectsMalformedLinuxMessages()
    {
        // 多一个键。
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Linux launch request"),
            () => RunnerProtocol.ParseLinuxLaunchRequest(Payload("""{ "cwd": "/ok", "env": {}, "extra": true }""")));

        // 缺必填键。
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Linux launch request"),
            () => RunnerProtocol.ParseLinuxLaunchRequest(Payload("""{ "env": {} }""")));

        // 整个载荷不是对象。
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Linux launch request"),
            () => RunnerProtocol.ParseLinuxLaunchRequest(Payload("null")));

        // 环境里的值不是字符串。
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Linux launch request"),
            () => RunnerProtocol.ParseLinuxLaunchRequest(
                Payload("""{ "cwd": "/ok", "env": { "A": 1 } }""")));

        // 启动前失败：整个载荷不是对象（上游读文件那一层先问「是不是一个对象」）。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid startup error"),
            () => RunnerProtocol.ParseLinuxStartupError(Payload("null")));

        // 启动前失败：`type` 对、但错误字段多一个键。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid error result"),
            () => RunnerProtocol.ParseLinuxStartupError(
                Payload("""{ "type": "error", "error": { "name": "Error", "message": "bad", "cause": {} } }""")));

        // 启动前失败：形状全对、但 `type` 不是 `error`。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an unknown error result"),
            () => RunnerProtocol.ParseLinuxStartupError(
                Payload("""{ "type": "unknown", "error": { "name": "Error", "message": "bad" } }""")));

        // 启动前失败：错误字段缺 `message`（必填键不能少）。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid error result"),
            () => RunnerProtocol.ParseLinuxStartupError(
                Payload("""{ "type": "error", "error": { "name": "Error" } }""")));
    }

    /// <summary>T597：Windows 启动消息被严格拒绝。</summary>
    /// <remarks>
    /// <b>这一条与 T596 是<strong>不同</strong>的观察面</b>——两侧的必填键不同
    /// （Windows 侧多一个 <c>type</c>），文案也不同。
    /// </remarks>
    [Fact]
    public void StrictlyRejectsMalformedWindowsStartMessages()
    {
        var accepted = RunnerProtocol.ParseWindowsStartRequest(
            Payload("""{ "type": "start", "cwd": "C:\\x", "env": { "A": "1" } }"""));

        Assert.Equal("C:\\x", accepted.Cwd);
        Assert.Equal("1", accepted.Env["A"]);

        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Windows start request"),
            () => RunnerProtocol.ParseWindowsStartRequest(
                Payload("""{ "type": "start", "cwd": "C:\\x", "env": {}, "extra": 1 }""")));

        // `type` 不是 `start`。
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Windows start request"),
            () => RunnerProtocol.ParseWindowsStartRequest(
                Payload("""{ "type": "start-cancelled", "cwd": "C:\\x", "env": {} }""")));

        // `cwd` 不是字符串。
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Windows start request"),
            () => RunnerProtocol.ParseWindowsStartRequest(
                Payload("""{ "type": "start", "cwd": 7, "env": {} }""")));

        // 环境里的值不是字符串（两侧共用一个 env 读取器 ⇒ 两侧都要钉）。
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Windows start request"),
            () => RunnerProtocol.ParseWindowsStartRequest(
                Payload("""{ "type": "start", "cwd": "C:\\x", "env": { "A": 1 } }""")));
    }

    /// <summary>T598：终止控制必须<strong>恰好</strong>无载荷。</summary>
    /// <remarks>
    /// <b>「恰好」是这条的全部内容。</b> 上游 <c>isWindowsTerminateRequest</c> 用的是
    /// <c>hasExactKeys(value, ['type'])</c>——多一个键（哪怕是 <c>reason</c>）就<strong>不是</strong>终止请求。
    /// 宽松接受它的后果是：一条「带理由的终止」会被当成无载荷终止处理，而对方以为理由被读到了。
    /// </remarks>
    [Fact]
    public void TheTerminateControlMustCarryNoPayloadAtAll()
    {
        Assert.True(RunnerProtocol.IsWindowsTerminateRequest(Payload("""{ "type": "terminate" }""")));
        Assert.False(RunnerProtocol.IsWindowsTerminateRequest(Payload("""{ "type": "terminate", "reason": "no" }""")));
        Assert.False(RunnerProtocol.IsWindowsTerminateRequest(Payload("""{ "type": "start" }""")));
        Assert.False(RunnerProtocol.IsWindowsTerminateRequest(Payload("null")));
    }

    /// <summary>T599：Windows 直接结果的两支都被接受，其余全被拒。</summary>
    /// <remarks>
    /// <para>
    /// <b>两支互斥，判据要分别钉。</b> <c>target-exit</c> 带一个非负安全整数，
    /// <c>error</c> 带一条有界错误记录——「既有退出码又有错误」在类型上不存在。
    /// </para>
    /// <para>
    /// <b>退出码的合法区间。</b> 上游是 <c>Number.isSafeInteger(v) &amp;&amp; v &gt;= 0</c>：
    /// 负数不是合法退出码，非整数不是，超出安全整数范围也不是。
    /// </para>
    /// </remarks>
    [Fact]
    public void AcceptsOnlyTheTwoDirectResultBranches()
    {
        var exited = RunnerProtocol.ParseWindowsRunnerResult(Payload("""{ "type": "target-exit", "exitCode": 7 }"""));
        Assert.Equal(new WindowsRunnerResult.TargetExit(7), exited);

        var failed = RunnerProtocol.ParseWindowsRunnerResult(
            Payload("""{ "type": "error", "error": { "name": "Error", "message": "bad" } }"""));
        Assert.Equal(
            new WindowsRunnerResult.Failure(new SerializedRunnerError("Error", "bad")),
            failed);
    }

    /// <summary>T600：Windows 直接结果的畸形形状全被拒。</summary>
    /// <remarks>
    /// <b>每一条都是<strong>不同</strong>的拒绝理由。</b> 上游那条判据把十个畸形载荷排成一张表，
    /// 它们分别撞在四个不同的检查上：不是对象、<c>type</c> 不是那两个之一、<c>target-exit</c> 的键不对、
    /// <c>error</c> 的字段不对。
    /// </remarks>
    [Fact]
    public void RejectsEveryMalformedWindowsDirectResult()
    {
        // 不是对象。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid Windows result"),
            () => RunnerProtocol.ParseWindowsRunnerResult(Payload("null")));

        // `type` 是一个不存在的分支（上游那条判据里的四种）。
        foreach (var type in new[] { "unknown", "start-cancelled", "spawn-error", "runner-error" })
        {
            Throws(
                new RunnerProtocolException($"subprocess runner emitted an unknown Windows result: {type}"),
                () => RunnerProtocol.ParseWindowsRunnerResult(
                    Payload($$"""{ "type": "{{type}}" }""")));
        }

        // `type` 对，但 `target-exit` 的键不对（多一个键）。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid target-exit result"),
            () => RunnerProtocol.ParseWindowsRunnerResult(
                Payload("""{ "type": "target-exit", "exitCode": 0, "signal": null }""")));

        // 负数退出码。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid target-exit result"),
            () => RunnerProtocol.ParseWindowsRunnerResult(
                Payload("""{ "type": "target-exit", "exitCode": -1 }""")));

        // 非整数退出码。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid target-exit result"),
            () => RunnerProtocol.ParseWindowsRunnerResult(
                Payload("""{ "type": "target-exit", "exitCode": 1.5 }""")));

        // 超出安全整数范围。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid target-exit result"),
            () => RunnerProtocol.ParseWindowsRunnerResult(
                Payload("""{ "type": "target-exit", "exitCode": 9007199254740993 }""")));

        // `error` 分支：错误字段多一个键。
        Throws(
            new RunnerProtocolException("subprocess runner emitted an invalid error result"),
            () => RunnerProtocol.ParseWindowsRunnerResult(
                Payload("""{ "type": "error", "error": { "name": "Error", "message": "bad", "cause": {} } }""")));
    }

    /// <summary>T601：启动请求的定位器必须钉住那个约定的文件名。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么文件名要钉死。</b> 那个定位器是父进程交给子进程的<strong>唯一</strong>入口；
    /// 什么路径都能当启动请求的话，「父进程说去 A 目录」与「对方把 B 目录的请求塞进来」就分不出来。
    /// </para>
    /// <para>
    /// <b>相对定位器被拒</b>：子进程只知道「父进程给的那个路径」，
    /// 一个相对路径会按子进程自己的工作目录解析——那是<strong>另一个</strong>目录。
    /// </para>
    /// </remarks>
    [Fact]
    public void DerivesTheLaunchPathsOnlyFromAnAbsoluteRequestLocator()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-runner-protocol");
        var requestPath = Path.Combine(root, "launch-request.json");

        var files = RunnerProtocol.LinuxLaunchFilesFromLocator(requestPath);

        Assert.Equal(root, files.Directory);
        Assert.Equal(requestPath, files.RequestPath);
        Assert.Equal(Path.Combine(root, "startup-error.json"), files.StartupErrorPath);

        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Linux launch-request locator"),
            () => RunnerProtocol.LinuxLaunchFilesFromLocator("relative.json"));

        // 文件名不是约定的那一个。
        Throws(
            new RunnerProtocolException("subprocess runner received an invalid Linux launch-request locator"),
            () => RunnerProtocol.LinuxLaunchFilesFromLocator(Path.Combine(root, "other.json")));
    }
}
