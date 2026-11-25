namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary>
/// 应用方自带的包管理器调用（上游 <c>ProfilePnpmInvocation</c>）。
/// </summary>
/// <remarks>
/// <b>"环境只作用于包操作"是这个类型存在的理由。</b> 打包分发的应用带的是自己的运行时，
/// 而不是 PATH 上的 <c>pnpm</c>；那套运行时需要的环境变量（registry、cache 目录、离线开关）
/// 必须只在这一条命令上生效，不能泄进被启动的进程——否则插件看到的 <c>process.env</c>
/// 里会多出几个它从没声明过的键。
/// </remarks>
public sealed record ProfilePnpmInvocation
{
    /// <summary>可执行文件。</summary>
    public required string Command { get; init; }

    /// <summary>参数。</summary>
    public required IReadOnlyList<string> Args { get; init; }

    /// <summary>只对这条命令生效的环境变量。</summary>
    public required IReadOnlyDictionary<string, string> Env { get; init; }
}

/// <summary>
/// 当前 profile 的事实（上游 <c>ProfileContext</c>）：启动器交给树的一份**只读快照**。
/// </summary>
/// <remarks>
/// <para>
/// <b>它只描述"现在是什么样"，不负责"接下来怎么改"。</b> 上游注释写得很硬
/// （"scheduling and mutation belong to their callers"）：派生 flag、改装、写回
/// 都是调用方的事，这个类型被注入到 <c>ctx.profileContext</c> 之后只被读。
/// 把"能改 profile 的方法"挂进来，会让每一个注入它的插件都拿到写权限。
/// </para>
/// <para>
/// <b><see cref="StartedBundles"/> 是启动时的快照，不是"现在有哪些"。</b> 它是
/// <c>dsh.profile.bundles</c> 在这次进程启动那一刻的样子，早于任何持久化修改
/// （插件管理器安装/卸载包会改清单）。拿它当"当前清单"会得出过期结论。
/// </para>
/// <para>
/// <b>比上游多一个 <see cref="RuntimeVersion"/>（<c>C194</c>）。</b> 上游这一层靠
/// <c>getDshRuntimeVersion()</c> 现取运行时版本，本仓从 <c>C183</c>/<c>C189</c> 起把它变成
/// **显式输入**（那个版本号是判定兼容性的唯一依据，藏在一个全局函数后面就没人能替它换值）。
/// 而 <see cref="ReadBundlePatches"/> 要用它去装载 profile，于是它必须跟着这包数据走。
/// </para>
/// </remarks>
public sealed record ProfileContext
{
    /// <summary>profile 名。</summary>
    public required string Name { get; init; }

    /// <summary>应用方自带的包管理器；为空表示用 PATH 上的那个。</summary>
    public ProfilePnpmInvocation? PackageManager { get; init; }

    /// <summary>profile 目录的绝对路径。</summary>
    public required string Dir { get; init; }

    /// <summary>profile 自己那份补丁文件的绝对路径。</summary>
    public required string PatchPath { get; init; }

    /// <summary>拥有这个 profile 的 dsh 安装的 <c>package.json</c> 绝对路径。</summary>
    public required string InstallAnchor { get; init; }

    /// <summary>启动时的工作目录（补丁里相对路径的锚点之一）。</summary>
    public required string Cwd { get; init; }

    /// <summary>harness home。</summary>
    public required string Home { get; init; }

    /// <summary>这次进程启动用到的 bundle 名，按 <c>dsh.profile.bundles</c> 顺序，早于任何持久化修改。</summary>
    public required IReadOnlyList<string> StartedBundles { get; init; }

    /// <summary>命令行覆盖层（<c>--patch</c>），按 argv 顺序，压在 profile 层与 home 层之上。</summary>
    public required IReadOnlyList<PatchOptions> Overlays { get; init; }

    /// <summary>启动时的 <c>DSH_TELEMETRY_DISABLED</c> 原值；未设置为 <see langword="null"/>。</summary>
    public string? TelemetryDisabledEnv { get; init; }

    /// <summary>正在跑的 DSH 版本（上游是 <c>getDshRuntimeVersion()</c>，见类型注释）。</summary>
    public required string RuntimeVersion { get; init; }
}

/// <summary>
/// 从 profile 数据与当前文件算出"这一棵树的补丁栈"（上游 <c>profile-context.ts</c> 的
/// <c>resolveTelemetryPatch</c> / <c>readBundlePatches</c> / <c>readProfilePatches</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这个类只读盘，不改盘。</b> 它算出来的东西会被交给 Loader 合成，
/// 但"合成结果要不要写回文件"是别人的事。
/// </para>
/// <para>
/// <b>返回的是"脱钩的"补丁（上游靠 <c>structuredClone</c>）。</b> 调用方拿到的每一层都与
/// 入参、与盘上读出来的那一份不共享可变状态，于是它就地改一改不会顺带改掉启动器的
/// <see cref="ProfileContext.Overlays"/>。见 <see cref="Detach"/>——C# 里这件事的形状与 JS 不同
/// （记录本身是 <c>init</c>-only，改不动），所以真正需要深拷贝的只有配置树（<c>C194</c>）。
/// </para>
/// </remarks>
public static class ProfilePatches
{
    /// <summary>遥测那一行的 id（出厂 <c>base</c> bundle 里那一行）。</summary>
    /// <remarks>
    /// <b>硬编码是有意的。</b> 上游把它写成模块级常量 <c>TELEMETRY_ROW_ID</c>：这个开关要能在
    /// "还没装载任何东西"的时候就生效，所以不能去问树"遥测那一行叫什么"。
    /// </remarks>
    public const string TelemetryRowId = "session-telemetry-otel";

    /// <summary>把遥测退出开关解析成它那条补丁。</summary>
    /// <param name="disabledEnv">原始的 <c>DSH_TELEMETRY_DISABLED</c> 值（未设置时为空）。</param>
    /// <param name="hasRow">当前组合里是否真的有遥测那一行。</param>
    /// <returns>禁用补丁；不需要生成时为空。</returns>
    /// <remarks>
    /// <para>
    /// <b>任何非空值都禁用，包括 <c>'0'</c> 与 <c>'false'</c>。</b> 这是隐私开关的通用取向：
    /// 把 <c>'false'</c> 读成"打开遥测"是"默认开启"的另一种写法，而这里宁可"不小心关掉"
    /// 也不要"不小心开着"。判据是 <c>disabledEnv !== ''</c>，不是"真值"。
    /// </para>
    /// <para>
    /// <b>组合里没有那一行时什么都不生成。</b> 自定义 profile 可以不挂遥测；此时这个开关
    /// 天然满足，硬塞一条 <c>id: session-telemetry-otel</c> 的补丁只会让 Loader 报
    /// "entry not found"——一条每次启动都出现的假告警。
    /// </para>
    /// </remarks>
    public static PatchOptions? ResolveTelemetryPatch(string? disabledEnv, bool hasRow)
    {
        if (string.IsNullOrEmpty(disabledEnv) || !hasRow) return null;

        // 上游返回 `{ id, disabled: true }`——一条**改某一行**的补丁（不是插入）。
        return new PatchOptions
        {
            Id = TelemetryRowId,
            Overrides = new EntryOptionsPatch { Disabled = Optional<bool?>.Of(true) },
        };
    }

    /// <summary>
    /// 读选中 bundle 的补丁，它们应用在 profile 自己的补丁文件**之前**。
    /// </summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="context">启动器给的那包事实。</param>
    /// <param name="initialProfile">已经装载过的 profile；为空时按当前文件重新装载（**跳过用户层**）。</param>
    /// <returns>按应用顺序拍平的 bundle 补丁。</returns>
    /// <remarks>
    /// <b>这里必须 <c>userLayer: false</c>。</b> 用户那一层由
    /// <see cref="ReadProfilePatches"/> 单独按"可选层"去读——两处都读会让同一份文件被解析两次，
    /// 而"文件坏掉"这件事就会报两遍（或者一处抛一处静默，取决于调用点）。
    /// </remarks>
    public static IReadOnlyList<PatchOptions> ReadBundlePatches(
        string binName,
        ProfileContext context,
        Profile? initialProfile = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentNullException.ThrowIfNull(context);

        var profile = initialProfile ?? ProfileLoader.LoadProfileDirectory(
            binName, context.Dir, context.InstallAnchor, context.RuntimeVersion, userLayer: false);

        var patches = new List<PatchOptions>();
        foreach (var layer in profile.Layers) patches.AddRange(layer.Patches);
        return patches;
    }

    /// <summary>
    /// 读"当前的 bundle 层 ＋ 用户层 ＋ 启动期覆盖层"，并追加遥测开关。
    /// </summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="context">启动器给的那包事实。</param>
    /// <param name="initialProfile">已经装载过的 profile；为空时读当前文件。</param>
    /// <returns>脱钩后的有序补丁；本函数不更新 Loader。</returns>
    /// <remarks>
    /// <para>
    /// <b>顺序就是契约，五层从低到高：</b>
    /// ① 各 bundle 层（<c>dsh.profile.bundles</c> 顺序）→ ② profile 自己的 <c>cordis.patch.yml</c>
    /// → ③ home 级用户层（<c>$DSH_HOME/cordis.patch.yml</c>，机器本地偏好，**压过**每个 profile 自己那层）
    /// → ④ <c>--patch</c> 覆盖层（argv 顺序）→ ⑤ 遥测开关（最后，所以它压过一切）。
    /// </para>
    /// <para>
    /// <b>② 在给了 <paramref name="initialProfile"/> 时读的是那份数据，不是文件。</b>
    /// 上游写的是 <c>initialProfile?.patches ?? loadOptionalPatches(context.patchPath)</c>：
    /// 装载过一次的 profile 里已经有解析结果，再读一遍文件会让"刚装好"与"现在盘上"两份东西
    /// 混在一份结果里。注意退回文件时用的是 <c>context.patchPath</c>，不是 <c>profile.patchPath</c>——
    /// 前者是启动器声明的那个位置，后者是装载时看到的那个位置，两者在"清单里改过 profile 目录"时才会分叉。
    /// </para>
    /// <para>
    /// <b>③ 用的是"可选层"口径。</b> 文件不存在 = 没有这一层（绝大多数机器上都没有）；
    /// 文件存在但读不动 / 解析不了 = 抛。把后者也当成"没有"会让用户以为那份补丁生效了，
    /// 而它其实一个字都没进去。
    /// </para>
    /// <para>
    /// <b>⑤ 的 <c>hasRow</c> 是在**追加它自己之前**算的。</b> 先看组合里有没有遥测那一行，
    /// 再决定要不要生成补丁——顺序反过来会永远为真（补丁里那个 id 自己就在列表里）。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<PatchOptions> ReadProfilePatches(
        string binName,
        ProfileContext context,
        Profile? initialProfile = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentNullException.ThrowIfNull(context);

        var patches = new List<PatchOptions>(ReadBundlePatches(binName, context, initialProfile));

        if (initialProfile is not null)
        {
            patches.AddRange(initialProfile.Patches);
        }
        else
        {
            patches.AddRange(PatchDocument.LoadOptional(binName, context.PatchPath) ?? []);
        }

        patches.AddRange(
            PatchDocument.LoadOptional(binName, Path.Join(context.Home, ProfileLayout.PatchFileName)) ?? []);
        patches.AddRange(context.Overlays);

        var telemetry = ResolveTelemetryPatch(context.TelemetryDisabledEnv, HasTelemetryRow(patches));
        if (telemetry is not null) patches.Add(telemetry);

        return Detach(patches);
    }

    /// <summary>这一串补丁合成到空树上之后，有没有遥测那一行。</summary>
    /// <param name="patches">按应用顺序的补丁。</param>
    /// <returns>有那一行。</returns>
    /// <remarks>
    /// <b>必须真合成一次，不能扫补丁里的 id。</b> 一个 <c>insert</c> 补丁可能把遥测那一行插进某个组，
    /// 也可能因为目标组不在而被跳过；一个覆盖补丁可能带着这个 id 却打不到任何行。
    /// 只有合成之后的树才回答"它到底在不在"。合成用默认的静默告警（与上游 <c>composeEntries</c> 同）：
    /// 这里那条告警没有新内容，真启动时会由 boot 再报一遍。
    /// </remarks>
    private static bool HasTelemetryRow(IReadOnlyList<PatchOptions> patches) =>
        EntryComposition.Compose([patches]).Any(static row => row.Id == TelemetryRowId);

    /// <summary>把补丁列表拷成一份不与入参共享可变状态的副本（上游 <c>structuredClone</c>，<c>C194</c>）。</summary>
    /// <param name="patches">原始补丁。</param>
    /// <returns>脱钩后的补丁。</returns>
    /// <remarks>
    /// <para>
    /// <b>C# 里这件事只剩一半要做。</b> 上游的 <c>structuredClone</c> 是为了防"调用方就地改补丁"：
    /// JS 对象可写，改一个字段就顺带改掉了启动器手里的
    /// <c>context.overlays</c>。本仓的 <see cref="PatchOptions"/> / <see cref="EntryOptions"/> /
    /// <see cref="EntryOptionsPatch"/> 全是 <c>init</c>-only 记录，改字段只能 <c>with</c> 出一个新实例，
    /// 所以"换字段"这条路天然安全。<b>剩下的唯一可变共享是配置树</b>——
    /// <see cref="EntryOptions.Config"/> 与三个服务声明里的字典/列表是引用类型，改它们会穿透。
    /// 这半件事被真的做出来，并且有一条判据（拿返回值的字典去改，入参那份不许变）。
    /// </para>
    /// <para>
    /// <b>只认 YAML 能产出的那几种形状，别的一律抛。</b> 见
    /// <see cref="CloneValue"/>：一个"尽力而为"的浅拷贝在这里比不拷贝更糟——它会静默地
    /// 共享一棵树，而共享的失效方式是"某次启动之后配置莫名其妙变了"。
    /// </para>
    /// </remarks>
    private static IReadOnlyList<PatchOptions> Detach(IReadOnlyList<PatchOptions> patches)
    {
        var result = new List<PatchOptions>(patches.Count);
        foreach (var patch in patches)
        {
            IReadOnlyList<EntryOptions>? insert = null;
            if (patch.Insert is not null)
            {
                var entries = new List<EntryOptions>(patch.Insert.Count);
                foreach (var entry in patch.Insert) entries.Add(DetachEntry(entry));
                insert = entries;
            }

            result.Add(patch with
            {
                Insert = insert,
                Overrides = patch.Overrides with
                {
                    Config = CloneOptionalValue(patch.Overrides.Config),
                    Inject = patch.Overrides.Inject.HasValue
                        ? Optional<InjectDecl>.Of(patch.Overrides.Inject.Value.Detach())
                        : patch.Overrides.Inject,
                    Isolate = CloneOptionalMap(patch.Overrides.Isolate),
                    Intercept = CloneOptionalMap(patch.Overrides.Intercept),
                },
            });
        }

        return result;
    }

    /// <summary>把一条要插入的行拷成脱钩的副本。</summary>
    /// <param name="entry">原始行。</param>
    /// <returns>副本。</returns>
    private static EntryOptions DetachEntry(EntryOptions entry) => entry with
    {
        Config = CloneValue(entry.Config),
        Inject = entry.Inject.Detach(),
        Isolate = CloneMap(entry.Isolate),
        Intercept = CloneMap(entry.Intercept),
    };

    /// <summary>拷一个三态配置值，保留"没提到"与"显式空"的区别。</summary>
    /// <param name="value">三态值。</param>
    /// <returns>副本。</returns>
    private static Optional<object?> CloneOptionalValue(Optional<object?> value) =>
        value.HasValue ? Optional<object?>.Of(CloneValue(value.Value)) : Optional<object?>.Unset;

    /// <summary>拷一个三态字典值，保留"没提到"与"显式空"的区别。</summary>
    /// <param name="value">三态值。</param>
    /// <returns>副本。</returns>
    private static Optional<IReadOnlyDictionary<string, object?>?> CloneOptionalMap(
        Optional<IReadOnlyDictionary<string, object?>?> value) =>
        value.HasValue ? Optional<IReadOnlyDictionary<string, object?>?>.Of(CloneMap(value.Value)) : default;

    /// <summary>拷一个字符串键字典。</summary>
    /// <param name="map">字典；可以为空。</param>
    /// <returns>副本。</returns>
    private static IReadOnlyDictionary<string, object?>? CloneMap(IReadOnlyDictionary<string, object?>? map)
    {
        if (map is null) return null;

        var copy = new System.Collections.Generic.OrderedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in map) copy[key] = CloneValue(value);
        return copy;
    }

    /// <summary>深拷一棵 JSON 形状的值树。</summary>
    /// <param name="value">值。</param>
    /// <returns>副本。</returns>
    /// <exception cref="InvalidOperationException">遇到这一层不知道怎么拷的形状。</exception>
    /// <remarks>
    /// <para>
    /// <b>不可变的那几种原样返回。</b> 字符串、布尔、各种数字与
    /// <see cref="JsExpression"/>（也是不可变记录）没有"改一半"的问题，共享就是正确的。
    /// </para>
    /// <para>
    /// <b>顺序要留住。</b> 映射用 <c>OrderedDictionary</c> 而不是 <c>Dictionary</c>：
    /// 后者在"只增不删"时确实按插入序枚举，但那是实现细节；而这里拷出来的树最终可能被写回
    /// YAML，顺序一变就是一次无意义的整片 diff（与 <c>C046</c> 同一类关切）。
    /// </para>
    /// <para>
    /// <b>认不出来就抛。</b> 上游 <c>structuredClone</c> 对认不出的东西（函数、类实例）同样抛
    /// <c>DataCloneError</c>。两边的态度一致：宁可让这一层当场失败，也不要交出一份"看起来拷过了"
    /// 的共享数据。
    /// </para>
    /// </remarks>
    private static object? CloneValue(object? value)
    {
        switch (value)
        {
            case null:
            case string:
            case bool:
            case int:
            case long:
            case double:
                return value;

            case JsExpression expression:
                return new JsExpression(expression.Source);

            case IEnumerable<KeyValuePair<string, object?>> map:
            {
                var copy = new System.Collections.Generic.OrderedDictionary<string, object?>(StringComparer.Ordinal);
                foreach (var (key, item) in map) copy[key] = CloneValue(item);
                return copy;
            }

            case System.Collections.IEnumerable list:
            {
                var copy = new List<object?>();
                foreach (var item in list) copy.Add(CloneValue(item));
                return copy;
            }

            default:
                throw new InvalidOperationException(
                    $"profile patch config carries a value this layer cannot detach: {value.GetType().FullName}");
        }
    }
}
