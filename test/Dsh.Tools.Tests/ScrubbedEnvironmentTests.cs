namespace Dsh.Tools.Tests;

/// <summary>
/// 子进程环境的脱敏起点（上游 <c>packages/subprocess/subprocess/src/index.ts</c> 的
/// <c>scrubbedParentEnv</c>；判据 <c>tests/service.spec.ts</c> 的
/// <c>scrubbedParentEnv drops credential-shaped and DSH_ names (case-insensitively) but keeps PATH</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落脱敏那一半。</b> 上游 <c>scrubbedParentEnv</c> 的第二半是
/// <c>proxyEnvironmentForChild()</c>（把代理名字恢复成用户导出的那一份、并补子进程 Node 需要的标志位）。
/// 本仓那份覆盖层**已经落了**——<c>Dsh.Http.Proxy/ChildEnvironment.ProxyEnvironmentForChild</c>，
/// 判据在 <c>Dsh.Http.Proxy.Tests</c>。同一件事不写第二遍 ⇒ 本片不新增差异条目。
/// </para>
/// <para>
/// <b>⚠️ 上游那条判据改的是 <c>process.env</c> 再断言结果。</b> 本仓落成纯函数（收一个字典、
/// 返回一个新字典）——不是为了测试方便，而是上游那半边**本来就是纯的**（<c>Object.entries</c>
/// 造新对象）。依赖 <c>process.env</c> 只是"从哪儿取父环境"，不是语义的一部分。
/// 于是判据不用改真实进程环境，也不用 <c>try/finally</c> 恢复。
/// </para>
/// </remarks>
public sealed class ScrubbedEnvironmentTests
{
    private static IReadOnlyDictionary<string, string?> Parent(
        params (string Name, string? Value)[] entries)
    {
        var parent = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, value) in entries)
        {
            parent[name] = value;
        }

        return parent;
    }

    /// <summary>
    /// 一比一：<c>scrubbedParentEnv drops credential-shaped and DSH_ names (case-insensitively) but keeps PATH</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>上游的五个探针逐字对应：</b><c>DSH_SCRUB_PROBE</c>（大写 DSH_）、
    /// <c>dsh_scrub_probe_lower</c>（**小写** dsh_，这条钉的是大小写不敏感）、
    /// <c>SCRUB_PROBE_TOKEN</c>／<c>SCRUB_PROBE_PASSWORD</c>（凭据形状）、
    /// <c>SCRUB_PROBE_PLAIN</c>（必须留下）、<c>PATH</c>（必须留下）。
    /// </para>
    /// <para>
    /// <b>⚠️ 小写 <c>dsh_</c> 那条是最容易漏的。</b> 只按 <c>StartsWith("DSH_")</c>（默认 ordinal）
    /// 匹配会让父进程里的 <c>dsh_scrub_probe_lower</c> 活下来，而子进程读 <c>$env:DSH_*</c> 时
    /// 在 Windows 上又能读到它——脱敏形同虚设。
    /// </para>
    /// </remarks>
    [Fact]
    public void DropsCredentialShapedAndHarnessNamesCaseInsensitively()
    {
        var parent = Parent(
            ("DSH_SCRUB_PROBE", "stale"),
            ("dsh_scrub_probe_lower", "stale"),
            ("SCRUB_PROBE_TOKEN", "secret"),
            ("SCRUB_PROBE_PASSWORD", "secret"),
            ("SCRUB_PROBE_PLAIN", "visible"),
            ("PATH", "/usr/local/bin:/usr/bin"));

        var scrubbed = ScrubbedEnvironment.Scrub(parent);

        Assert.False(scrubbed.ContainsKey("DSH_SCRUB_PROBE"));
        Assert.False(scrubbed.ContainsKey("dsh_scrub_probe_lower"));
        Assert.False(scrubbed.ContainsKey("SCRUB_PROBE_TOKEN"));
        Assert.False(scrubbed.ContainsKey("SCRUB_PROBE_PASSWORD"));
        Assert.Equal("visible", scrubbed["SCRUB_PROBE_PLAIN"]);
        Assert.True(scrubbed.ContainsKey("PATH"));
    }

    /// <summary>
    /// 补判据：四个凭据片段（<c>KEY</c>／<c>PASSWORD</c>／<c>SECRET</c>／<c>TOKEN</c>）
    /// <b>各自</b>都要认出来，且都大小写不敏感。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 上游的正则是 <c>/KEY|PASSWORD|SECRET|TOKEN/i</c>，四个片段是并列的。</b>
    /// 只测其中两个会让另外两个片段写错也不红——而漏掉一个片段意味着某一整族凭据
    /// （比如只有 <c>_SECRET</c> 命名的那些）会被静默转发给子进程。
    /// </remarks>
    [Fact]
    public void RecognizesEachSensitiveFragmentInAnyCasing()
    {
        Assert.True(ScrubbedEnvironment.IsSensitiveName("DEEPSEEK_API_KEY"));
        Assert.True(ScrubbedEnvironment.IsSensitiveName("deepseek_api_key"));
        Assert.True(ScrubbedEnvironment.IsSensitiveName("GITHUB_TOKEN"));
        Assert.True(ScrubbedEnvironment.IsSensitiveName("github_token"));
        Assert.True(ScrubbedEnvironment.IsSensitiveName("DB_PASSWORD"));
        Assert.True(ScrubbedEnvironment.IsSensitiveName("db_password"));
        Assert.True(ScrubbedEnvironment.IsSensitiveName("CLIENT_SECRET"));
        Assert.True(ScrubbedEnvironment.IsSensitiveName("client_secret"));

        // PATH／HOME／locale 都不是凭据形状。
        Assert.False(ScrubbedEnvironment.IsSensitiveName("PATH"));
        Assert.False(ScrubbedEnvironment.IsSensitiveName("HOME"));
        Assert.False(ScrubbedEnvironment.IsSensitiveName("LANG"));
        Assert.False(ScrubbedEnvironment.IsSensitiveName("HTTP_PROXY_MODE"));

        // ⚠️ 启发式的误伤是上游**接受**的：KEYBOARD_LAYOUT 含 KEY ⇒ 被判敏感。
        //    这条断言把这个"已知误伤"钉住，免得将来有人为了让误伤消失而把它改成精确列表。
        Assert.True(ScrubbedEnvironment.IsSensitiveName("KEYBOARD_LAYOUT"));
    }

    /// <summary>
    /// 补判据：<c>DSH_</c> 前缀大小写不敏感，且**只是前缀**（<c>DSH</c> 无下划线不算）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 前缀必须带下划线。</b> 上游是 <c>startsWith('DSH_')</c>——只判 <c>DSH</c> 会让
    /// 一个名叫 <c>DSHARP_HOME</c> 的变量被误杀，而那可能是别的工具的正常配置。
    /// </remarks>
    [Fact]
    public void TheHarnessPrefixIsCaseInsensitiveAndRequiresTheUnderscore()
    {
        Assert.True(ScrubbedEnvironment.IsHarnessName("DSH_SESSION_ID"));
        Assert.True(ScrubbedEnvironment.IsHarnessName("dsh_session_id"));
        Assert.True(ScrubbedEnvironment.IsHarnessName("Dsh_Session_Id"));

        // 没有下划线 ⇒ 不是 harness 的名字。
        Assert.False(ScrubbedEnvironment.IsHarnessName("DSHARP_HOME"));
        Assert.False(ScrubbedEnvironment.IsHarnessName("DSH"));
        // 不是开头 ⇒ 不是。
        Assert.False(ScrubbedEnvironment.IsHarnessName("MY_DSH_THING"));
    }

    /// <summary>
    /// 补判据：<b>值为 <see langword="null"/> 的条目被丢掉，不是保留成空串</b>；且不改入参。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 空串与缺席在子进程眼里不是同一件事，但 null 与缺席是。</b> 上游判
    /// <c>value !== undefined</c>；本仓的 <c>string?</c> 里 <see langword="null"/> 表达同一件事。
    /// 把 <c>null</c> 保留成空串会凭空造出「显式清空」的语义——那会让子进程看到一个
    /// <c>HTTP_PROXY=</c>，而父进程里那个变量其实根本不存在。
    /// </para>
    /// <para>
    /// <b>⚠️ 空串本身要留下。</b> 一个用户显式导出的 <c>FOO=""</c> 是他的选择，脱敏不该改它。
    /// </para>
    /// </remarks>
    [Fact]
    public void DropsNullValuesButKeepsEmptyStringsAndLeavesTheParentAlone()
    {
        var parent = Parent(
            ("PRESENT", "value"),
            ("NULLED", null),
            ("EMPTY", string.Empty));

        var scrubbed = ScrubbedEnvironment.Scrub(parent);

        Assert.Equal("value", scrubbed["PRESENT"]);
        Assert.False(scrubbed.ContainsKey("NULLED"));
        Assert.Equal(string.Empty, scrubbed["EMPTY"]);

        // 入参没被改：同一个父环境快照会在多条 spawn 之间共用。
        Assert.True(parent.ContainsKey("NULLED"));
        Assert.Equal(3, parent.Count);
    }

    /// <summary>
    /// 补判据：脱敏是<b>幂等</b>的，且结果可以被当成下一轮父环境。
    /// </summary>
    /// <remarks>
    /// <b>为什么值得单独钉。</b> 调用方可能在多层之间传递环境（工具层脱敏一次、执行层再脱敏一次）。
    /// 若脱敏不是幂等的，第二遍会再改一遍结果——那在"只删东西"的实现里恰好无害，但一旦
    /// 将来有人加了"补 PATH"这类逻辑，两遍就会与一遍不同。钉住它，等于给那条路设了闸。
    /// </remarks>
    [Fact]
    public void ScrubbingIsIdempotent()
    {
        var parent = Parent(
            ("DSH_X", "1"),
            ("API_KEY", "secret"),
            ("KEPT", "yes"),
            ("NULLED", null));

        var once = ScrubbedEnvironment.Scrub(parent);
        var twice = ScrubbedEnvironment.Scrub(
            once.ToDictionary(static pair => pair.Key, static pair => (string?)pair.Value, StringComparer.Ordinal));

        Assert.Equal(once.Count, twice.Count);
        Assert.Equal("yes", twice["KEPT"]);
    }
}
