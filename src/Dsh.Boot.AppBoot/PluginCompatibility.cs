namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Semver;

/// <summary>
/// 插件清单里的 dsh 版本要求判定（上游 <c>plugin-compatibility.ts</c> 全 117 行：
/// <c>evaluatePluginCompatibility</c> / <c>pluginCompatibilityWarning</c> / <c>getDshRuntimeVersion</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么整块都在这里而不是散进 <c>loadProfileDirectory</c>。</b> 上游只有一句注释
/// （"without importing plugin code"）说明它的位置：这条判定必须在**任何插件代码被 import 之前**
/// 就能跑完——它是守卫，不是插件的一部分。所以它只吃一个已经解析好的清单对象，
/// 不碰模块解析、不碰 Loader。
/// </para>
/// <para>
/// <b>三种"未满足"要能分辨。</b> 返回 <see langword="null"/>（全部满足）／返回一个带
/// <see cref="Requirements"/> 的结果（有未满足项）／抛（清单本身坏了）。三者混在一处正是
/// 上游 14 条用例在反复钉的东西：把"清单坏了"当成"不兼容"会静默放行，把"不兼容"当成"没要求"
/// 会让一个知道自己不兼容的插件装上就跑。
/// </para>
/// <para>
/// <b><c>Object.hasOwn</c> 在这里没有对应物，也不需要。</b> 上游用它挡原型链（
/// <c>constructor</c> / <c>hasOwnProperty</c> / <c>__proto__</c> 三个名字当依赖名的用例就是干这个的）。
/// C# 的 <see cref="IReadOnlyDictionary{TKey, TValue}"/> 只有"有没有这个键"，没有继承来的成员，
/// 于是那三条用例在这里**恒真**——这不是判据变松，而是这一类缺陷在这个运行时里不可表达。
/// 名字过滤（只认 <c>@deepseek-ai/dsh</c> 与 <c>@deepseek-ai/dsh-*</c>）照旧，它挡的是另外三件事：
/// 无关包、拼写相近的包、以及靠原型链混进来的名字。
/// </para>
/// </remarks>
public static class PluginCompatibility
{
    /// <summary>dsh 自己的包名。</summary>
    private const string RuntimePackage = "@deepseek-ai/dsh";

    /// <summary>dsh 子包的公共前缀。</summary>
    private const string RuntimePackagePrefix = "@deepseek-ai/dsh-";

    /// <summary>
    /// 上游 <c>workspace:</c> 的三个协议值：只有它们表示"就是当前运行时"，
    /// 其余 <c>workspace:*</c> 写法（如 <c>workspace:&gt;=0.2.0</c>）一律按普通范围判、从而不满足。
    /// </summary>
    private static readonly string[] WorkspaceProtocols = ["workspace:^", "workspace:~", "workspace:*"];

    /// <summary>
    /// 一个"字段存在但值是 <c>undefined</c>"的哨兵：只为了让诊断文本写 <c>undefined</c>
    /// （上游 <c>JSON.stringify(undefined)</c>）而不是 <c>null</c>。两者在清单里都判非法，
    /// 但文案不同，而文案是用户唯一能看到的东西。
    /// </summary>
    private static readonly object Missing = new();

    /// <summary>未满足的 dsh 要求，以及"这个插件与运行时是否已豁免"的判定结果。</summary>
    /// <remarks>
    /// <b><see cref="Requirements"/> 只放**没满足**的那几条，不是全部声明。</b> 告警里写的是
    /// "requirements {...}"，写全量会把已经满足的要求也列成风险，用户会去改根本没问题的字段。
    /// </remarks>
    public sealed class Result
    {
        internal Result(
            string name,
            string version,
            string runtimeVersion,
            System.Collections.Generic.OrderedDictionary<string, string> requirements,
            bool exempted)
        {
            Name = name;
            Version = version;
            RuntimeVersion = runtimeVersion;
            Requirements = requirements;
            Exempted = exempted;
        }

        /// <summary>插件包名（清单里那个，不做规范化）。</summary>
        public string Name { get; }

        /// <summary>插件版本（清单里那个，不做规范化）。</summary>
        public string Version { get; }

        /// <summary>被判定时的 dsh 运行时版本，逐字保留（含预发布与构建元数据）。</summary>
        public string RuntimeVersion { get; }

        /// <summary>未满足的要求：<c>engines.dsh</c> 或 peer 包名 → 清单里写的那个范围原文。</summary>
        /// <remarks>
        /// **顺序即声明顺序**，因为 <see cref="Warning"/> 会把这一段写成
        /// <c>JSON.stringify</c> 的形状，而那条文本要逐字节对得上。
        /// </remarks>
        public System.Collections.Generic.OrderedDictionary<string, string> Requirements { get; }

        /// <summary>这个精确的 <c>name@version</c> ＋ 这个精确的运行时版本是否已被豁免。</summary>
        public bool Exempted { get; }

        /// <summary>豁免键：<c>name@version</c>。</summary>
        public string Key => $"{Name}@{Version}";
    }

    /// <summary>
    /// 读一个 <c>package.json</c> 形状的清单，取出并校验其中的版本号
    /// （上游 <c>getDshRuntimeVersion</c>，读的是 <c>../package.json</c>）。
    /// </summary>
    /// <param name="manifestPath">清单文件路径。</param>
    /// <returns>原样保留拼写的语义化版本。</returns>
    /// <exception cref="IOException">文件读不出来（上游让同一个错误原样冒出去）。</exception>
    /// <exception cref="FormatException">内容不是合法 JSON。</exception>
    /// <exception cref="InvalidOperationException">顶层不是对象。</exception>
    /// <exception cref="InvalidOperationException"><c>version</c> 不是一个合法的语义化版本。</exception>
    /// <remarks>
    /// <b>路径是参数，没有默认值。</b> 上游写死 <c>new URL('../package.json', import.meta.url)</c>
    /// ——那个地方在 npm 包里确实是我们自己的 <c>package.json</c>。本仓不是那个包，
    /// 没有与之同步的版本号（同 <c>C070</c>），硬造一个默认路径只会让"运行时版本"变成
    /// 一个随部署形态变化、谁也不知道从哪来的隐藏全局。调用方决定这份清单在哪。
    /// </remarks>
    public static string ReadRuntimeVersion(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(manifestPath);

        // 读失败原样上抛：上游那条用例就是用 mock 让 readFileSync 抛 'manifest unavailable'，
        // 断言同一个 Error 冒到调用方面前。包一层"failed to read"反而是新增行为。
        var raw = File.ReadAllText(manifestPath);

        // 解析失败也原样上抛（上游是 JSON.parse 的 SyntaxError）。
        var parsed = JsonConfig.Load(raw);

        var manifest = ObjectOf(parsed, "app-boot package.json");
        return RuntimeVersionOf(
            manifest.TryGetValue("version", out var version) ? version : Missing);
    }

    /// <summary>
    /// 判定一个插件的 dsh 要求；全部满足时返回 <see langword="null"/>。
    /// </summary>
    /// <param name="manifest">解析好的插件 <c>package.json</c>。</param>
    /// <param name="exemptions">豁免表：精确的 <c>name@version</c> → 允许的精确运行时版本列表。</param>
    /// <param name="runtimeVersion">当前 dsh 运行时版本。</param>
    /// <returns>未满足的要求与豁免状态；全部满足时是 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">运行时版本非法，或清单 / engines / peerDependencies 形状不对。</exception>
    /// <exception cref="InvalidOperationException">有不兼容项，但清单缺 <c>name</c> 或 <c>version</c>。</exception>
    /// <remarks>
    /// <para>
    /// <b>两个字段的优先级是"独占"而不是"叠加"。</b> 只要有**自己的** <c>engines.dsh</c>，
    /// 它一个人说了算，peerDependencies 整个不看——包括那些 peers 明明不满足的情况
    /// （上游用例：engines 满足 ＋ peers 不满足 → 没问题）。反过来，engines 不满足时
    /// 也不看 peers 是否能救回来（peers 全满足 → 仍然报 <c>engines.dsh</c>）。
    /// 两个字段都只在**缺少 <c>engines.dsh</c>** 时才落到 peers。
    /// </para>
    /// <para>
    /// <b>空范围与非法范围都是"不满足"，不是"没有要求"。</b> <c>''</c>、<c>' '</c> 与
    /// <c>'broken'</c> 一律判未满足：一个写着空范围的插件并不知道自己要什么，
    /// 放行它就等于放行一个没人验证过的组合。真正代表"什么都要"的写法是 <c>*</c>。
    /// </para>
    /// </remarks>
    public static Result? Evaluate(
        object? manifest,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? exemptions,
        string runtimeVersion)
    {
        // **顺序是判据的一部分**：先校验运行时版本，再校验清单形状。上游用例
        // `evaluatePluginCompatibility({}, {}, 'invalid')` 与 `evaluatePluginCompatibility([], {}, runtime)`
        // 各抛各的那一句，两条都不允许被对方的检查抢走。
        RuntimeVersionOf(runtimeVersion);

        var fields = ObjectOf(manifest, "Plugin manifest");
        var requirements = UnmetRequirements(fields, runtimeVersion);
        if (requirements.Count == 0) return null;

        // 只有真的有不兼容项时才要求身份：一个什么都没声明的空清单是合法的
        // （`evaluatePluginCompatibility({})` 给 undefined），它不需要名字，因为没有事情要报。
        var name = IdentityField(fields, "name");
        var version = IdentityField(fields, "version");
        var key = $"{name}@{version}";

        var exempted = exemptions is not null
            && exemptions.TryGetValue(key, out var allowed)
            && Contains(allowed, runtimeVersion);

        return new Result(name, version, runtimeVersion, requirements, exempted);
    }

    /// <summary>把未满足的要求、风险与精确版本补救办法渲染成一条英文诊断（上游 <c>pluginCompatibilityWarning</c>）。</summary>
    /// <param name="issue">不兼容的判定结果，含已豁免的那些。</param>
    /// <returns>给日志与 stderr 用的一句话。</returns>
    /// <remarks>
    /// <b>已豁免时也要渲染。</b> 豁免只是"允许装"，不是"没问题"——调用方按
    /// <see cref="Result.Exempted"/> 决定是抛还是记一条告警，但这句文案两种情况下都在，
    /// 且最后一词不同（<c>active</c> / <c>not active</c>）。
    /// </remarks>
    public static string Warning(Result issue)
    {
        ArgumentNullException.ThrowIfNull(issue);

        var key = issue.Key;
        return $"Plugin {key} is incompatible with dsh {issue.RuntimeVersion}: "
            + $"requirements {JsJsonText.Record(issue.Requirements)}. "
            + "Running it may cause crashes or data loss. "
            + "Update the plugin or install a plugin version compatible with this dsh runtime. "
            + $"To accept this risk explicitly, grant the exact-version exemption for {key} on dsh "
            + $"{issue.RuntimeVersion} with `dsh plugin allow-version` or the plugin manager, then retry "
            + "the installation or restart dsh. "
            + $"Exact-version exemption: {(issue.Exempted ? "active" : "not active")}.";
    }

    private static System.Collections.Generic.OrderedDictionary<string, string> UnmetRequirements(
        IReadOnlyDictionary<string, object?> fields,
        string runtimeVersion)
    {
        var requirements = new System.Collections.Generic.OrderedDictionary<string, string>(StringComparer.Ordinal);

        var engines = fields.TryGetValue("engines", out var declared)
            ? ObjectOf(declared, "Plugin manifest engines")
            : Empty;

        if (engines.TryGetValue("dsh", out var declaredRange))
        {
            if (declaredRange is not string text)
            {
                throw new InvalidOperationException("Plugin manifest engines.dsh must be a string");
            }

            if (!Satisfies(runtimeVersion, text)) requirements["engines.dsh"] = text;
            return requirements;
        }

        if (!fields.TryGetValue("peerDependencies", out var peers))
        {
            // **键缺席 ≠ 空对象**：缺席是"这个插件不声明任何 peer"，返回"没有未满足项"。
            return requirements;
        }

        var dependencies = ObjectOf(peers, "Plugin manifest peerDependencies");
        foreach (var (name, value) in dependencies)
        {
            if (value is not string range)
            {
                // 报错用的是**名字**的 JSON 字面量，不是它被 toString 之后的样子：
                // 一个带引号的包名（用户手写出来的）必须原样出现在消息里，否则没人找得到那一行。
                throw new InvalidOperationException(
                    $"Plugin manifest peerDependencies[{JsJsonText.Quote(name)}] must be a string");
            }

            if (name != RuntimePackage && !name.StartsWith(RuntimePackagePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            // 三个 workspace 协议值指"当前运行时"本身；其余（含 workspace:>=1）不是范围，
            // 拿去 satisfies 就是非法范围 → 不满足。**这里不 trim、不做前缀判断**，
            // 上游用的就是一次数组 includes。
            var requirement = Contains(WorkspaceProtocols, range) ? runtimeVersion : range;
            if (!Satisfies(runtimeVersion, requirement)) requirements[name] = range;
        }

        return requirements;
    }

    /// <summary>
    /// 上游 <c>satisfies()</c>：空范围先挡掉，再走 semver（预发布参与范围匹配）。
    /// </summary>
    /// <remarks>
    /// <b>这一层要拦的是 <c>range.trim() !== ''</c>，不是 semver。</b> semver 自己把
    /// 空串当成 <c>*</c>（范围表里 <c>Parse("")</c> 合法、等于 <c>*</c>），所以不先挡的话
    /// 一个写着 <c>''</c> 的插件会被判成"什么都要"从而永远兼容——那正是要防的那类静默放行。
    /// </remarks>
    private static bool Satisfies(string runtimeVersion, string range) =>
        range.Trim().Length != 0 && SemVer.Satisfies(runtimeVersion, range, includePrereleases: true);

    private static string RuntimeVersionOf(object? value)
    {
        if (value is not string text || SemVer.TryParse(text) is null)
        {
            throw new InvalidOperationException(
                $"Invalid dsh runtime version: {Describe(value)}; expected a semantic version");
        }

        return text;
    }

    private static string IdentityField(IReadOnlyDictionary<string, object?> fields, string field)
    {
        var value = fields.TryGetValue(field, out var declared) ? declared : Missing;
        if (value is not string text || text.Trim().Length == 0)
        {
            throw new InvalidOperationException($"Plugin manifest {field} must be a non-empty string when dsh requirements are unmet");
        }

        return text;
    }

    private static IReadOnlyDictionary<string, object?> ObjectOf(object? value, string field)
    {
        if (value is not IReadOnlyDictionary<string, object?> map)
        {
            throw new InvalidOperationException($"{field} must be an object");
        }

        return map;
    }

    /// <summary>
    /// 把一个值渲染成 <c>JSON.stringify(value)</c> 的样子，只为诊断文本服务。
    /// </summary>
    /// <remarks>
    /// 字符串走 <see cref="JsJsonText.Quote"/>（<c>System.Text.Json</c> 会把非 ASCII 转义，
    /// 与 <c>JSON.stringify</c> 不同），其余交给 <see cref="JsonConfig.Dump"/>。
    /// ⚠️ 一处已知差：<see cref="double"/> 的指数写法（JS <c>1e+21</c> 对 .NET <c>1E+21</c>），
    /// 只影响这条文本的尾巴，而真正的版本号都是字符串。
    /// </remarks>
    private static string Describe(object? value)
    {
        if (ReferenceEquals(value, Missing)) return "undefined";
        return value is string text ? JsJsonText.Quote(text) : JsonConfig.Dump(value);
    }

    private static bool Contains(IReadOnlyList<string> values, string candidate)
    {
        foreach (var value in values)
        {
            if (string.Equals(value, candidate, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static readonly IReadOnlyDictionary<string, object?> Empty =
        new Dictionary<string, object?>(StringComparer.Ordinal);
}
