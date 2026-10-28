namespace Dsh.Boot.AppBoot.Tests;

using System.Numerics;

/// <summary>
/// <see cref="JsInspect"/> 的判据（上游 <c>apps/cli/tests/startup-diagnostics.spec.ts</c> 里
/// <c>retains original error properties, causes, aggregate members, cycles, and long values</c> 那一条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>期望值不是想出来的，是在 Node 20 上跑同一组选项量出来的。</b> 本片用的输入形状与上游夹具同构
/// （<c>StartupError</c> ＋ <c>AggregateError</c> 链 ＋ 12,000 字符的 payload ＋ 105 个元素的数组 ＋
/// 自引用 ＋ <c>bigint</c>），而 <c>util.inspect</c> 那边给出的文本是"环的编号"、"引号规矩"、
/// "<c>{</c> 在不在同一行"这些期望值的唯一出处——照直觉写这一片会错得很具体
/// （第一版就把编号写成"第几个被打开"、还漏了 <c>&lt;ref *N&gt;</c>）。
/// </para>
/// <para>
/// <b>上游那一条是"通过一次真写盘"断的</b>（它读回 <c>logs/*.log</c> 再逐个子串判）。本片先断渲染器本身：
/// 报告的内容与"写不写得进盘"是两件事，混在一条用例里，红了分不清是格式化坏了还是 I/O 坏了。
/// 落地那一半（写文件、权限、并发、回落）在下一片 <c>reportStartupFailure</c>。
/// </para>
/// <para>
/// <b>上游断言里有五格本仓打不出来，这里都没断，各自的去向写在用例旁边</b>（<c>C230</c>）：
/// <c>[Getter]</c>（要反射才知道有个 getter）、<c>Symbol(diagnostic-field)</c>（C# 没有 symbol 键）、
/// 数组的 <c>[length]</c>、<c>[stack]</c>/<c>[message]</c> 再打一遍、以及 <c>at startupError</c>
/// 那种"造夹具的函数出现在栈里"。<b>"没断"不等于"不需要"</b>——它们是报告上看得见的差异。
/// </para>
/// </remarks>
public sealed class JsInspectTests
{
    /// <summary>异常图：隐藏成员、原因、聚合成员、环、bigint、超长值、不截断的数组。</summary>
    /// <remarks>
    /// <b>一条用例覆盖上游那一条的全部观察点</b>，因为它们的期望值都来自同一份 <c>inspect</c> 选项：
    /// <c>depth: null</c>（不限深）、<c>maxArrayLength: null</c>（105 个元素一个不少）、
    /// <c>maxStringLength: null</c>（12,000 字符的尾巴也要在）、<c>showHidden</c>（隐藏成员）。
    /// </remarks>
    [Fact]
    public void KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues()
    {
        var text = JsInspect.Inspect(BuildStartupFailure());

        // 头
        Assert.StartsWith(
            "StartupError: dsh: startup failed: 1 required plugin did not activate",
            text,
            StringComparison.Ordinal);

        // [cause] 与 [errors] 在**成员块里**（缩进 2 / 4），不是另起一段顶格。
        // 上游那边它们是 Error 的非枚举属性，showHidden 把它们当成员打。
        Assert.Contains("\n  [cause]: ActivationAggregateException: Plugin activation failures", text, StringComparison.Ordinal);
        Assert.Contains("\n    [errors]: [", text, StringComparison.Ordinal);

        // 成员块里的键名**不带引号**：`'[startup]'` 是错的写法。这一条同时钉住
        // [cause]/[errors]/[startup]/[entries]/[HiddenDetail] 五处。
        Assert.DoesNotContain("'[", text, StringComparison.Ordinal);

        // 隐藏成员（IDiagnosticMembers）：条目的元数据与那一页 startup，[startup] 在前
        Assert.Contains("[HiddenDetail]: 'non-enumerable detail'", text, StringComparison.Ordinal);
        Assert.True(
            text.IndexOf("[startup]", StringComparison.Ordinal) < text.IndexOf("[entries]", StringComparison.Ordinal),
            "上游实测 [startup] 在 [entries] 之前");

        Assert.Contains("module: './waiting.mjs'", text, StringComparison.Ordinal);
        Assert.Contains("required: false", text, StringComparison.Ordinal);
        Assert.Contains("fiberState: 0", text, StringComparison.Ordinal);
        Assert.Contains("missing: [ 'webServer' ]", text, StringComparison.Ordinal);
        Assert.Contains("configurationPath: '/example/cordis.yml'", text, StringComparison.Ordinal);
        Assert.Contains("messages: [", text, StringComparison.Ordinal);
        Assert.Contains("type: 'error'", text, StringComparison.Ordinal);

        // 叶子异常：属性、环、bigint、超长值、不截断的数组
        Assert.Contains("code: 'EADDRINUSE'", text, StringComparison.Ordinal);
        Assert.Contains("count: 42n", text, StringComparison.Ordinal);
        Assert.Contains("END_OF_VALUE", text, StringComparison.Ordinal);
        Assert.Contains("value-104", text, StringComparison.Ordinal);
        Assert.Contains("<ref *1> ", text, StringComparison.Ordinal);
        Assert.Contains("self: [Circular *1]", text, StringComparison.Ordinal);
    }

    /// <summary>报告顶层的七个键：名字、顺序、以及时刻的写法。</summary>
    /// <remarks>
    /// <para>
    /// <b>七个键名与顺序是用户读的东西</b>（上游 <c>startup-diagnostics.ts</c> 第 45-53 行的字面量）。
    /// 整段 <c>StartsWith</c> 比逐条 <c>Contains</c> 强：它把"顺序"也钉住了。
    /// </para>
    /// <para>
    /// <b>键叫 <c>nodeVersion</c> 而值是运行时版本</b>——这是照抄上游键名的结果（<c>C230</c>），
    /// 断在这里是为了下次有人觉得"名字不对"时先看到这条。
    /// </para>
    /// </remarks>
    [Fact]
    public void WritesReportHeaderInUpstreamOrder()
    {
        var text = JsInspect.Inspect(new StartupReport(
            DateTimeOffset.UnixEpoch,
            "1.2.3",
            ".NET 10.0.12",
            "win32",
            "X64",
            "web",
            new InvalidOperationException("boom")));

        Assert.StartsWith(
            "{\n"
            + "  timestamp: '1970-01-01T00:00:00.000Z',\n"
            + "  dshVersion: '1.2.3',\n"
            + "  nodeVersion: '.NET 10.0.12',\n"
            + "  platform: 'win32',\n"
            + "  arch: 'X64',\n"
            + "  profile: 'web',\n"
            + "  error: InvalidOperationException: boom\n}",
            text,
            StringComparison.Ordinal);
    }

    /// <summary>时刻一定先转 UTC 再写；三个毫秒位、不带偏移量。</summary>
    /// <remarks>
    /// <b>这条钉的是"不转 UTC 会撒谎"：</b> 把 <c>+08:00</c> 的钟面时间直接写进带 <c>Z</c> 的格式里，
    /// 得到的是一句差八小时、而且看起来完全正常的话。上游 <c>toISOString()</c> 也是转的。
    /// </remarks>
    [Fact]
    public void WritesTimestampsAsUtcWithMilliseconds()
    {
        var moment = new DateTimeOffset(1970, 1, 1, 16, 0, 0, TimeSpan.FromHours(8));

        Assert.Equal("1970-01-01T08:00:00.000Z", StartupReport.IsoTimestamp(moment));
        Assert.Equal("1970-01-01T00:00:00.000Z", StartupReport.IsoTimestamp(DateTimeOffset.UnixEpoch));
    }

    /// <summary>环的编号按<b>成环的先后</b>，且每一处出现都写 <c>&lt;ref *N&gt;</c>。</summary>
    /// <remarks>
    /// <para>
    /// <b>期望值逐字来自 Node 实测</b>（同一份选项，只把 <c>{}</c> 换成 <c>Dictionary</c>）：
    /// </para>
    /// <code>
    /// { X: &lt;ref *2&gt; { child: &lt;ref *1&gt; { self: [Circular *1] }, back: [Circular *2] }, Y: &lt;ref *1&gt; { self: [Circular *1] } }
    /// </code>
    /// <para>
    /// <b>这条专门区分两种"顺序"。</b> 按"第几个被打开"编号的话 <c>X</c> 会是 <c>*1</c>
    /// （它先生出来），而 Node 给 <c>Y</c>=<c>*1</c>：编号是按<b>成环</b>排的。
    /// 本仓第一版就是按打开顺序写的，两条都错，而这个形状是唯一能看出区别的。
    /// </para>
    /// </remarks>
    [Fact]
    public void NumbersCyclesByTheOrderTheyClose()
    {
        var inner = new Dictionary<string, object?>(StringComparer.Ordinal);
        inner["self"] = inner;
        var outer = new Dictionary<string, object?>(StringComparer.Ordinal);
        outer["child"] = inner;
        outer["back"] = outer;

        var text = JsInspect.Inspect(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["X"] = outer,
            ["Y"] = inner,
        });

        Assert.Equal(
            "{ X: <ref *2> { child: <ref *1> { self: [Circular *1] }, back: [Circular *2] }, Y: <ref *1> { self: [Circular *1] } }",
            text);
    }

    /// <summary>同一个对象出现在兄弟位置<b>不算环</b>，两处都完整展开。</summary>
    /// <remarks>
    /// <b>判环看的是祖先链，不是"见过没有"。</b> 按"见过就 Circular"实现，这份输入的第二处会变成
    /// <c>[Circular *1]</c>，读者会以为那里是个环——而报告里"哪里真的绕回来了"是排查启动挂起的
    /// 关键信息，认错了比不写更糟。期望值来自 Node 实测（<c>{ x: { v: 1 }, y: { v: 1 } }</c>，
    /// 两处都没有 <c>&lt;ref&gt;</c>）。
    /// </remarks>
    [Fact]
    public void ExpandsSharedReferencesInsteadOfCallingThemCircular()
    {
        var shared = new Dictionary<string, object?>(StringComparer.Ordinal) { ["v"] = 1 };

        var text = JsInspect.Inspect(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["x"] = shared,
            ["y"] = shared,
        });

        Assert.Equal("{ x: { v: 1 }, y: { v: 1 } }", text);
    }

    /// <summary>认不出的形状写成类型名，<b>不反射</b>（反射就是调 getter）。</summary>
    /// <remarks>
    /// <b>这条同时钉住"getter 没被调"</b>：上游那边靠 <c>getters: false</c> 保证（它把这种属性
    /// 打成 <c>[Getter]</c> 占位、不调用），本仓靠"根本不反射"保证——所以本仓连
    /// <c>[Getter]</c> 那一行都打不出来（<c>C230</c>）。
    /// <b>整句相等是故意的</b>：实现了反射的话，这里要么变成 <c>{ Boom: … }</c>（红），
    /// 要么被那个 getter 抛出来（红）。两种都逃不掉。
    /// </remarks>
    [Fact]
    public void NamesUnrecognizedShapesInsteadOfReadingTheirProperties()
    {
        var text = JsInspect.Inspect(new Explosive());

        Assert.Equal("<Dsh.Boot.AppBoot.Tests.JsInspectTests+Explosive>", text);
    }

    /// <summary>标量、键的引号规矩与 JS 的数字写法。</summary>
    /// <remarks>
    /// <b>键不加引号是一个判据</b>：报告里 <c>module:</c> 与 <c>'module':</c> 是两回事，
    /// 前者才是 <c>util.inspect</c> 的样子。非标识符的键要加单引号。
    /// </remarks>
    [Fact]
    public void QuotesKeysAndFormatsNumbersLikeJavaScript()
    {
        var text = JsInspect.Inspect(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["not-ident"] = "it's",
            ["ok"] = 1,
            ["nan"] = double.NaN,
            ["inf"] = double.PositiveInfinity,
            ["negzero"] = -0.0,
            ["escape"] = "a\nb\tc",
        });

        Assert.Contains("'not-ident': 'it\\'s'", text, StringComparison.Ordinal);
        Assert.Contains("ok: 1", text, StringComparison.Ordinal);
        Assert.Contains("nan: NaN", text, StringComparison.Ordinal);
        Assert.Contains("inf: Infinity", text, StringComparison.Ordinal);
        Assert.Contains("negzero: -0", text, StringComparison.Ordinal);
        Assert.Contains("escape: 'a\\nb\\tc'", text, StringComparison.Ordinal);
    }

    /// <summary>栈按层级缩进到 V8 那一列（.NET 自带 3 个空格，V8 自带 4 个）。</summary>
    /// <remarks>
    /// <b>必须真抛一次。</b> <see cref="Exception.StackTrace"/> 在"构造了但没抛"时是
    /// <see langword="null"/>，而 V8 的 <c>stack</c> 在构造时就有——上游夹具不抛，
    /// 所以上游报告有栈、本仓夹具没有；这条用例只能自己抛。
    /// </remarks>
    [Fact]
    public void IndentsStackToTheColumnJavaScriptUses()
    {
        Exception caught;
        try
        {
            throw new InvalidOperationException("boom");
        }
        catch (InvalidOperationException error)
        {
            caught = error;
        }

        var text = JsInspect.Inspect(caught);

        Assert.StartsWith("InvalidOperationException: boom\n    at ", text, StringComparison.Ordinal);
        Assert.Contains("\n    at Dsh.Boot.AppBoot.Tests.JsInspectTests.", text, StringComparison.Ordinal);
    }

    /// <summary>造一个和上游夹具同形的启动失败。</summary>
    /// <returns>带着 <c>startup</c> 那一页的异常。</returns>
    private static StartupError BuildStartupFailure()
    {
        var large = new string('x', 12_000) + "END_OF_VALUE";
        var leaf = new ListenFailure("cannot listen");
        leaf.Data["code"] = "EADDRINUSE";
        leaf.Data["payload"] = large;
        // 上游这里是 symbol 键装 bigint；symbol 在本仓没有对应物（C230），换成普通键。
        leaf.Data["count"] = BigInteger.Parse("42", System.Globalization.CultureInfo.InvariantCulture);
        leaf.Data["self"] = leaf;
        leaf.Data["values"] = Enumerable.Range(0, 105).Select(index => $"value-{index}").ToList();

        StartupEntryDiagnostic[] entries =
        [
            new("webserver", "./webserver.mjs", true, 3, StartupOutcome.Failed(leaf)),
            new("waiting", "./waiting.mjs", false, 0, StartupOutcome.Pending(["webServer"])),
        ];

        return new StartupError("dsh: startup failed: 1 required plugin did not activate", entries)
        {
            Startup = new StartupDiagnostic(
                "/example/cordis.yml",
                [new StartupLogRecord("error", [leaf], DateTimeOffset.UnixEpoch)]),
        };
    }

    /// <summary>带一个隐藏成员的叶子异常（上游 <c>hiddenDetail</c> 的等价物）。</summary>
    private sealed class ListenFailure(string message) : IOException(message), IDiagnosticMembers
    {
        /// <summary>平时看不见、诊断里要打出来的成员。</summary>
        public IEnumerable<KeyValuePair<string, object?>> DiagnosticMembers
        {
            get
            {
                yield return new("HiddenDetail", "non-enumerable detail");
            }
        }
    }

    /// <summary>一个属性 getter 会炸的对象——它**不许被读**。</summary>
    private sealed class Explosive
    {
        /// <summary>读了就会有副作用（这里用抛异常来当"被调过"的证据）。</summary>
        public string Boom => throw new InvalidOperationException("getter ran");
    }
}
