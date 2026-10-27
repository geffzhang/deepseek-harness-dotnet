namespace Dsh.LaunchEnvironment;

using Dsh.Cordis;

/// <summary>这个值是**哪一层**给的，从最可信到最不可信（上游 <c>LaunchEnvironmentSource</c>）。</summary>
/// <remarks>
/// <b>顺序不是枚举顺序，是 <see cref="LaunchEnvironmentSnapshot"/> 里那张对照表。</b> 枚举值本身
/// 只用来当键，取名顺序可以随意；但"谁赢"只由信任顺序决定，见
/// <see cref="LaunchEnvironmentSnapshot.GetFrom"/>。
/// </remarks>
public enum LaunchEnvironmentSource
{
    /// <summary>这个进程继承来的环境（唯一可信到能判 SSH 的一层）。</summary>
    Process,

    /// <summary>调用目录下那份 <c>.env</c>。</summary>
    ProjectEnv,

    /// <summary>harness home 下那份 <c>.env</c>。</summary>
    UserEnv,
}

/// <summary>一个解析出来的变量与它来自哪一层（上游 <c>LaunchEnvironmentEntry</c>）。</summary>
/// <param name="Value">那一层给的值；**可能是空串**，空串算不算"有"由各自主人自己判。</param>
/// <param name="Source">给值的层。</param>
/// <param name="Path">给值的文件绝对路径；<see cref="LaunchEnvironmentSource.Process"/> 没有这一项。</param>
public sealed record LaunchEnvironmentEntry(string Value, LaunchEnvironmentSource Source, string? Path = null);

/// <summary>某一层的原始内容（上游 <c>LaunchEnvironmentLayerInput</c>）。</summary>
/// <param name="Source">这一层是谁。</param>
/// <param name="Values">这一层的原始变量。</param>
/// <param name="Path">这一层背后那个文件的绝对路径；进程层给 <see langword="null"/>。</param>
public sealed record LaunchEnvironmentLayer(
    LaunchEnvironmentSource Source,
    IReadOnlyDictionary<string, string> Values,
    string? Path = null);

/// <summary>
/// 一次启动冻结下来的环境（上游 <c>createLaunchEnvironmentSnapshot</c> 的返回值）。
/// </summary>
/// <remarks>
/// <para>
/// <b>建好之后没有任何东西能改它。</b> 上游那句注释是这一层存在的全部理由：之后的
/// <c>chdir</c>、切工作区、恢复会话，读到的都还是启动那一刻的值。所以构造时把每一层**复制**一份
/// （判据是"把源字典改掉，快照不许跟着变"）。
/// </para>
/// <para>
/// <b>信任顺序是常量，不是入参顺序。</b> 上游的层数组可以按任意顺序给，解析时一律按
/// process → project-env → user-env 走。反过来（按传入顺序）会让"先给 user-env"变成
/// "用户那份优先级最高"，而症状是某些值静默来自一个不该赢的文件。
/// </para>
/// <para>
/// <b>Windows 上名字要折叠，其它平台逐字。</b> 上游 <c>lookupKey</c> 写的就是这个：
/// Windows 的环境变量名大小写不敏感，不折叠会让 <c>Path</c> 与 <c>PATH</c> 各存一份、优先级
/// 被拆成两半。折叠发生在**存**的时候，查的时候同样折一次。
/// </para>
/// <para>
/// <b>同一层给了两次，后到的那份整份替换前一份</b>（上游 <c>bySource.set</c>）。不是合并——
/// "同一层"是个错误，错误处理成"后者赢"就够了，合并会让两份内容混成第三份，而没人说得出它是什么。
/// </para>
/// </remarks>
public sealed class LaunchEnvironmentSnapshot
{
    /// <summary>信任顺序，最可信在前（上游 <c>SOURCE_ORDER</c>）。</summary>
    private static readonly LaunchEnvironmentSource[] TrustOrder =
        [LaunchEnvironmentSource.Process, LaunchEnvironmentSource.ProjectEnv, LaunchEnvironmentSource.UserEnv];

    private readonly Dictionary<LaunchEnvironmentSource, Layer> _layers;

    private LaunchEnvironmentSnapshot(Dictionary<LaunchEnvironmentSource, Layer> layers) => _layers = layers;

    /// <summary>按各层的原始内容建一份冻结快照。</summary>
    /// <param name="layers">各层内容，**顺序无关**。</param>
    /// <returns>不可变快照。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="layers"/> 或其中某项为空。</exception>
    /// <example>
    /// <code>
    /// var snapshot = LaunchEnvironmentSnapshot.Create(
    /// [
    ///     new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, inherited),
    ///     new LaunchEnvironmentLayer(LaunchEnvironmentSource.ProjectEnv, fromFile, "/work/.env"),
    /// ]);
    /// </code>
    /// </example>
    public static LaunchEnvironmentSnapshot Create(IEnumerable<LaunchEnvironmentLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);

        var bySource = new Dictionary<LaunchEnvironmentSource, Layer>();
        foreach (var layer in layers)
        {
            ArgumentNullException.ThrowIfNull(layer);
            ArgumentNullException.ThrowIfNull(layer.Values);

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, value) in layer.Values)
            {
                ArgumentNullException.ThrowIfNull(name);
                ArgumentNullException.ThrowIfNull(value);

                // 后到的同名键覆盖先到的：同一层里重复写同一个名字是常见的 `.env` 写法，
                // 而上游 `new Map(Object.entries(values))` 正是"后者覆盖前者"。
                values[KeyOf(name)] = value;
            }

            bySource[layer.Source] = new Layer(values, layer.Path);
        }

        return new LaunchEnvironmentSnapshot(bySource);
    }

    /// <summary>按信任顺序在**所有**层里找一个变量。</summary>
    /// <param name="name">变量名（按写法给，折叠在这里做）。</param>
    /// <returns>赢的那个条目；一层都没有时为空。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> 为空。</exception>
    public LaunchEnvironmentEntry? Get(string name) => GetFrom(name, TrustOrder);

    /// <summary>只在给定的层里找一个变量，**保留信任顺序**。</summary>
    /// <param name="name">变量名。</param>
    /// <param name="sources">允许的层；顺序由调用方随便写，结果一律按信任顺序。</param>
    /// <returns>赢的那个条目；这些层都没有时为空。</returns>
    /// <exception cref="ArgumentNullException">参数为空。</exception>
    /// <remarks>
    /// <para>
    /// <b>这个重载的意义是"够不到"，不是"换个顺序"。</b> 上游注释点得很清楚：一个不该来自项目目录的
    /// 路由字段，只能靠**不列它**来排除——重排层级做不到（重排只改谁赢，不改谁能被读到）。
    /// </para>
    /// <para>
    /// <b>传进来的顺序不影响结果。</b> 判据是一条"把同一组层倒着写，答案不变"。
    /// </para>
    /// </remarks>
    public LaunchEnvironmentEntry? GetFrom(
        string name,
        IReadOnlyCollection<LaunchEnvironmentSource> sources)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(sources);

        var key = KeyOf(name);
        foreach (var source in TrustOrder)
        {
            if (!sources.Contains(source)) continue;
            if (!_layers.TryGetValue(source, out var layer)) continue;
            if (!layer.Values.TryGetValue(key, out var value)) continue;

            return new LaunchEnvironmentEntry(value, source, layer.Path);
        }

        return null;
    }

    /// <summary>存与查共用的那个键（上游 <c>lookupKey</c>）。</summary>
    /// <param name="name">变量名。</param>
    /// <returns>Windows 上折叠成大写，其它平台原样。</returns>
    /// <remarks>
    /// <b>用 <see cref="string.ToUpperInvariant"/> 而不是当前文化的 <c>ToUpper</c>。</b>
    /// JS 的 <c>toUpperCase</c> 不走区域设置；跟着文化走会让土耳其语环境把 <c>i</c> 折成
    /// <c>İ</c>，于是 <c>PATH</c> 与 <c>Path</c> 折不到一起——这条在真机上几乎不会出现，
    /// 但它是"同一份代码在不同机器上给不同答案"的典型来源。
    /// </remarks>
    private static string KeyOf(string name) =>
        OperatingSystem.IsWindows() ? name.ToUpperInvariant() : name;

    private sealed record Layer(Dictionary<string, string> Values, string? Path);
}

/// <summary>
/// 启动器与插件之间的那份快照服务（上游 <c>DSH_LAUNCH_ENVIRONMENT_KEY</c> /
/// <c>launchEnvironmentOf</c> / <c>launchedThroughSsh</c>）。
/// </summary>
public static class LaunchEnvironment
{
    /// <summary>启动器把这份快照放进服务表时用的键（上游 <c>DSH_LAUNCH_ENVIRONMENT_KEY</c>）。</summary>
    /// <remarks>
    /// <b>值必须是这个字符串。</b> 上游把它当类型声明的一部分写死；本仓没有"模块增强"，
    /// 于是一个字面量常量就是它的全部呈现——改它等于改了插件与服务之间的约定。
    /// </remarks>
    public const string ServiceKey = "launchEnvironment";

    /// <summary>两条 SSH 标记（上游字面量数组）。</summary>
    /// <remarks>
    /// <b>只看进程层，不看文件层。</b> 项目目录里那份 <c>.env</c> 谁都能写，它说"我在 SSH 里"
    /// 不能成为信任远端连接的理由。所以这里传的是 <c>[Process]</c> 而不是"所有层"。
    /// </remarks>
    private static readonly LaunchEnvironmentSource[] ProcessOnly = [LaunchEnvironmentSource.Process];

    /// <summary>取这次启动的快照；宿主没给就退回"继承来的环境"这一层。</summary>
    /// <param name="ctx">要查服务表的上下文。</param>
    /// <returns>调用方该用来解析用户可见值的快照。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为空。</exception>
    /// <remarks>
    /// <para>
    /// <b>退回的是"进程层独一份"，不是空快照。</b> 上层（比如 `dsh` 被当库嵌进别的宿主时）没有
    /// 提供快照，此时进程环境就是全部事实；给一个查不到任何东西的快照会让所有开关都变成"没设置"，
    /// 症状是"明明导出了变量却不生效"。
    /// </para>
    /// <para>
    /// <b>每次调用都可能新建一份。</b> 上游也是这么写的（<c>??</c> 右边是现算的）。别把它缓存起来
    /// 当成"整轮共享的那一份"——真正共享的那份由启动器提供。
    /// </para>
    /// </remarks>
    public static LaunchEnvironmentSnapshot Of(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        return ctx.Get<LaunchEnvironmentSnapshot>(ServiceKey, strict: false)
            ?? LaunchEnvironmentSnapshot.Create(
                [new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, ProcessValues())]);
    }

    /// <summary>这次启动是不是从 SSH 进来的（上游 <c>launchedThroughSsh</c>）。</summary>
    /// <param name="environment">启动器的快照。</param>
    /// <returns>进程层给了非空的 <c>SSH_CONNECTION</c> 或 <c>SSH_TTY</c>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="environment"/> 为空。</exception>
    /// <remarks>
    /// <para>
    /// <b>"存在"不够，必须非空。</b> 上游是 <c>value !== undefined &amp;&amp; value !== ''</c>：
    /// 某些工具会把标记"清成空串"而不是删掉，把它读成"在 SSH 里"会让一次本地运行被当成远端。
    /// </para>
    /// <para>
    /// <b>项目层与用户层写的标记一律不算。</b> 判据是一条"三层里只在非进程层写标记 ⇒ 判为本地"。
    /// </para>
    /// </remarks>
    public static bool LaunchedThroughSsh(LaunchEnvironmentSnapshot environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        foreach (var name in (string[])["SSH_CONNECTION", "SSH_TTY"])
        {
            if (environment.GetFrom(name, ProcessOnly) is { Value.Length: > 0 })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>这个进程继承来的环境，拷成一份字符串字典。</summary>
    /// <returns>变量名到值。</returns>
    /// <remarks>
    /// <b>拷是因为 <see cref="Environment.GetEnvironmentVariables()"/> 每次都给一份新快照。</b>
    /// 不拷也能用，但那样"快照"这个称谓就成了巧合——判据要的是"建好之后源那边再变也不影响它"。
    /// </remarks>
    private static Dictionary<string, string> ProcessValues()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                values[name] = value;
            }
        }

        return values;
    }
}
