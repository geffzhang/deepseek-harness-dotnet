namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.HomePaths;

/// <summary>
/// profile 在磁盘上的位置与初始化（上游 <c>profile.ts</c> 的 <c>PROFILES_DIR</c> /
/// <c>PROFILE_PATCH_FILENAME</c> / <c>PROFILE_TEMPLATES</c> / <c>resolveProfileDir</c> / <c>initProfile</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>profile 是 <c>$DSH_HOME/profiles/&lt;name&gt;</c> 目录</b>，里面放 <c>package.json</c>
/// （依赖 ＋ <c>dsh.profile.bundles</c> 有序列表）、用户自己的补丁层 <c>cordis.patch.yml</c>，
/// 以及 pnpm 需要的 <c>pnpm-workspace.yaml</c>。
/// </para>
/// <para>
/// <b>名字是唯一一处"拒绝"：</b> 空串 / 含 <c>/</c> 或 <c>\</c> / <c>.</c> / <c>..</c> /
/// <c>node_modules</c>。最后那个理由是 Node 保留它做依赖查找——一个叫 <c>node_modules</c> 的
/// profile 会把整个解析器搞乱。判据落在这里而不是"解析之后看路径像不像"，因为
/// <c>..</c> 拼出来的路径**看起来完全合法**。
/// </para>
/// </remarks>
public static class ProfileLayout
{
    /// <summary>harness home 下装所有 profile 的目录名。</summary>
    public const string ProfilesDirectoryName = "profiles";

    /// <summary>profile 目录里用户自己那一层补丁的文件名（长驻表面会热重载它）。</summary>
    public const string PatchFileName = "cordis.patch.yml";

    /// <summary>profile 清单的文件名。</summary>
    public const string ManifestFileName = "package.json";

    /// <summary>pnpm 的 workspace 文件名（pnpm ≥10 从这里读配置，不读 <c>.npmrc</c>）。</summary>
    public const string WorkspaceFileName = "pnpm-workspace.yaml";

    /// <summary>没有出厂模板的 profile 名初始化时用的 bundle 列表（<c>dsh plugin</c> 的 init）。</summary>
    public static IReadOnlyList<string> DefaultBundles { get; } = ["@deepseek-ai/dsh-base"];

    /// <summary>
    /// dsh 安装里可以"由人打开"的可选 bundle：都声明了 <c>dsh.bundle.patch</c>、<c>icon</c> 与
    /// <c>./locale/*.json</c>，且不被任何出厂模板选中——插件管理器把它们列成"默认关闭"。
    /// </summary>
    /// <remarks>
    /// <b>顺序与内容照抄</b>（上游 <c>OPTIONAL_BUNDLES</c>）。这一层不用它，但它是
    /// "哪些 bundle 允许被打开"的唯一清单，抄进来比让下一个消费者再抄一遍可靠。
    /// </remarks>
    public static IReadOnlyList<string> OptionalBundles { get; } =
    [
        "@deepseek-ai/dsh-experimental-session-search",
        "@deepseek-ai/dsh-experimental-ralph-bundle",
        "@deepseek-ai/dsh-experimental-terminal-bundle",
        "@deepseek-ai/dsh-experimental-badge-skill-bundle",
        "@deepseek-ai/dsh-experimental-session-titles-bundle",
        "@deepseek-ai/dsh-experimental-agent-team-profile",
        "@deepseek-ai/dsh-experimental-voice-input-bundle",
        "@deepseek-ai/dsh-experimental-cot-translation-bundle",
        "@deepseek-ai/dsh-experimental-auto-review",
        "@deepseek-ai/dsh-experimental-inspector-profile",
        "@deepseek-ai/dsh-experimental-plugin-market-bundle",
        "@deepseek-ai/dsh-experimental-tool-worktree",
    ];

    /// <summary>出厂的 profile 模板：名字 → 有序 bundle 列表。首次使用时会按它自动初始化。</summary>
    /// <remarks>
    /// <b><c>headless</c> 的模板是两条</b>（base ＋ headless），而
    /// <see cref="InstallationOwnedProfileTuples"/> 里那个三元组是**早期发行版装进去的样子**——
    /// 两者不同正是 <see cref="ProfileManifest.NormalizeShippedProfile"/> 存在的理由。
    /// </remarks>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Templates { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["acp"] = ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-acp-app"],
            ["web"] = ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app"],
            ["headless"] = ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-headless"],
            ["sdk"] = ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-sdk-app"],
            ["sdk-minimal"] = ["@deepseek-ai/dsh-sdk-minimal"],
        };

    /// <summary>安装方拥有的 bundle 元组——**精确等于**这些值时才归一化到出厂模板。</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> InstallationOwnedProfileTuples { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["headless"] = ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "@deepseek-ai/dsh-headless"],
        };

    /// <summary>早期发行版带过、当前安装已经不带的 bundle；读到就从清单里删掉。</summary>
    internal static IReadOnlySet<string> RetiredBundles { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "@deepseek-ai/dsh-experimental-schedule-bundle" };

    private const string PatchTemplate =
        "# Your patch layer for this dsh profile, applied after every bundle layer:\n"
        + "# a top-level YAML array of loader patch entries (id-targeted config\n"
        + "# overrides, disables, and insert lists; `!!js` expressions allowed).\n"
        + "[]\n";

    private const string PnpmWorkspaceTemplate =
        "packages:\n"
        + "  - .\n"
        + "\n"
        + "nodeLinker: hoisted\n"
        + "autoInstallPeers: false\n";

    /// <summary>把一个 profile 名字解析成目录。</summary>
    /// <param name="name">profile 名（<c>dsh --profile &lt;name&gt;</c>）。</param>
    /// <param name="home">harness home；为空时取 <see cref="HomePath.ResolveDshHome"/>。</param>
    /// <returns>绝对路径（**可能还不存在**）。</returns>
    /// <exception cref="InvalidOperationException">名字是穿透形状或 Node 的保留名。</exception>
    public static string ResolveProfileDir(string name, string? home = null)
    {
        ArgumentNullException.ThrowIfNull(name);

        // 顺序照抄上游：空串先判，然后是两种分隔符、两个点、保留名。
        // `name.Contains('/')` 用序号比较，与 JS 的 `includes` 一致（不做文化折叠）。
        if (name.Length == 0
            || name.Contains('/', StringComparison.Ordinal)
            || name.Contains('\\', StringComparison.Ordinal)
            || name == "."
            || name == ".."
            || name == "node_modules")
        {
            throw new InvalidOperationException($"dsh: invalid profile name {JsJsonText.Quote(name)}");
        }

        return Path.Join(home ?? HomePath.ResolveDshHome(), ProfilesDirectoryName, name);
    }

    /// <summary>
    /// 初始化一个 profile 目录：清单、空的用户补丁层、pnpm 设置。**已有的文件永不覆盖**，
    /// 所以对已初始化的 profile 重跑是空操作。
    /// </summary>
    /// <param name="dir">profile 目录（来自 <see cref="ResolveProfileDir"/>）。</param>
    /// <param name="bundles">初始的 <c>dsh.profile.bundles</c> 列表。</param>
    public static void InitProfile(string dir, IReadOnlyList<string> bundles)
    {
        ArgumentException.ThrowIfNullOrEmpty(dir);
        ArgumentNullException.ThrowIfNull(bundles);

        Directory.CreateDirectory(dir);

        var manifestPath = Path.Join(dir, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            // 键序是**契约**：`name` / `private` / `dependencies` / `dsh`，与上游对象字面量同序。
            // 上游 `JSON.stringify(manifest, undefined, 2) + '\n'`：两空格缩进、末尾一个换行。
            var manifest = new List<KeyValuePair<string, object?>>
            {
                new("name", $"dsh-profile-{ProfileNames.BaseName(dir)}"),
                new("private", true),
                new("dependencies", new Dictionary<string, object?>(StringComparer.Ordinal)),
                new("dsh", new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["profile"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["bundles"] = new List<string>(bundles),
                    },
                }),
            };
            File.WriteAllText(manifestPath, JsonConfig.Dump(manifest) + "\n");
        }

        var patchPath = Path.Join(dir, PatchFileName);
        if (!File.Exists(patchPath)) File.WriteAllText(patchPath, PatchTemplate);

        var workspacePath = Path.Join(dir, WorkspaceFileName);
        if (!File.Exists(workspacePath)) File.WriteAllText(workspacePath, PnpmWorkspaceTemplate);
    }
}
