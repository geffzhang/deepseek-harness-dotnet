namespace Dsh.Sdk.Client;

using System.Text.Json;

/// <summary>上游 <c>HarnessClientOptions</c> 的启动侧投影：调用方给的、尚未解析的输入。</summary>
/// <param name="DshBin">显式 dsh 入口（caller 相对）；缺省时用同版本已安装包。</param>
/// <param name="Profile">SDK profile 名；缺省 <c>sdk</c>。</param>
/// <param name="Patches">caller 相对的 patch 文件路径，按顺序。</param>
/// <param name="DshHome">caller 相对的 DSH_HOME；给定时写进子进程环境。</param>
/// <param name="ProcessCwd">caller 相对的子进程工作目录。</param>
/// <param name="Environment">显式的环境变量；<see langword="null"/> 表示读进程环境。</param>
/// <param name="InitializeTimeoutMs">握手超时；缺省 <see cref="SdkLaunchRules.DefaultInitializeTimeoutMs"/>。</param>
/// <param name="RequestTimeoutMs">单次请求超时；缺省表示不设。</param>
/// <param name="ShutdownTimeoutMs">关闭超时；缺省表示不设。</param>
/// <param name="DisposeEofGraceMs">stdin EOF 宽限；缺省表示不设。</param>
/// <param name="DisposeGraceMs">强制终止确认宽限；缺省表示不设。</param>
public sealed record SdkLaunchOptions(
    string? DshBin = null,
    string? Profile = null,
    IReadOnlyList<string>? Patches = null,
    string? DshHome = null,
    string? ProcessCwd = null,
    IReadOnlyDictionary<string, string?>? Environment = null,
    long? InitializeTimeoutMs = null,
    long? RequestTimeoutMs = null,
    long? ShutdownTimeoutMs = null,
    long? DisposeEofGraceMs = null,
    long? DisposeGraceMs = null);

/// <summary>一次解析好的 dsh node 入口（上游 <c>DshNodeLaunch</c>）。</summary>
/// <param name="NodeArgs">node 的参数序列（built 入口或 tsx loader + 源码入口）。</param>
/// <param name="Patches">入口自带的内部 patch（位于调用方 patch 之前）。</param>
/// <param name="Environment">入口模式要求的额外环境变量。</param>
public sealed record SdkNodeLaunch(
    IReadOnlyList<string> NodeArgs,
    IReadOnlyList<string> Patches,
    IReadOnlyDictionary<string, string> Environment);

/// <summary>一条确定的子进程启动规格（上游 <c>RuntimeProcessOptions</c>）。</summary>
/// <param name="Command">可执行文件。</param>
/// <param name="Args">argv（不含 command）。</param>
/// <param name="WorkingDirectory">工作目录；<see langword="null"/> 表示继承。</param>
/// <param name="Environment">惰性环境物化：<b>调用时</b>才读取，不是构造时的快照。</param>
/// <param name="Description">诊断用描述。</param>
/// <param name="InitializeTimeoutMs">握手超时。</param>
/// <param name="RequestTimeoutMs">单次请求超时；<see langword="null"/> 表示不设。</param>
/// <param name="ShutdownTimeoutMs">关闭超时；<see langword="null"/> 表示不设。</param>
/// <param name="DisposeEofGraceMs">EOF 宽限；<see langword="null"/> 表示不设。</param>
/// <param name="DisposeGraceMs">强制确认宽限；<see langword="null"/> 表示不设。</param>
public sealed record SdkRuntimeLaunch(
    string Command,
    IReadOnlyList<string> Args,
    string? WorkingDirectory,
    Func<IReadOnlyDictionary<string, string?>> Environment,
    string Description,
    long InitializeTimeoutMs,
    long? RequestTimeoutMs,
    long? ShutdownTimeoutMs,
    long? DisposeEofGraceMs,
    long? DisposeGraceMs);

/// <summary>读取 manifest 的接缝：输入包目录，返回原始 JSON 文本。</summary>
/// <remarks>
/// <b>⚠️ 上游按 file URL 读、本仓按目录读。</b> 路径形态是形状差（本仓无 <c>import.meta.resolve</c>），
/// 规则本身（版本校验、bin 两形、built/source 分支、缺失 fail-loud）逐条对齐。
/// 生产实现读真文件；判据用内存替身，不碰文件系统。
/// </remarks>
public interface ISdkManifestReader
{
    string Read(string packageDirectory);
}

/// <summary>
/// SDK dsh 启动解析（上游 <c>packages/sdk/client/src/launch.ts</c>）。
/// </summary>
public static class SdkLaunchRules
{
    /// <summary>握手默认上界：10 秒。</summary>
    public const long DefaultInitializeTimeoutMs = 10_000;

    /// <summary>从两份 manifest 解析并校验同版本的 dsh 可执行文件（绝对路径）。</summary>
    /// <exception cref="InvalidOperationException">版本不同、或缺可用 dsh 可执行文件。</exception>
    public static string ResolveDshBin(
        string dshManifestJson,
        string clientManifestJson,
        string dshPackageDirectory)
    {
        var dsh = ParseManifest(dshManifestJson);
        var client = ParseManifest(clientManifestJson);
        if (dsh.Version is null || dsh.Version != client.Version)
        {
            throw new InvalidOperationException(
                $"dsh SDK client {client.Version ?? "undefined"} requires the same dsh version, got {dsh.Version ?? "undefined"}");
        }

        var bin = dsh.Bin;
        if (string.IsNullOrEmpty(bin))
        {
            throw new InvalidOperationException("@deepseek-ai/dsh declares no dsh executable");
        }

        return Path.GetFullPath(bin, dshPackageDirectory);
    }

    /// <summary>
    /// 解析 built 或 source 入口：built 存在则直接用；否则要求源码三件套齐全，
    /// 走 tsx loader + 源码入口，并带 patch 与 <c>TSX_TSCONFIG_PATH</c>。
    /// </summary>
    /// <param name="manifestReader">读包 manifest 的接缝。</param>
    /// <param name="dshDirectory">dsh 包目录（绝对路径）。</param>
    /// <param name="clientManifestJson">client manifest 原始 JSON。</param>
    /// <param name="sourceLoader">可选 tsx loader；缺省用固定占位（上游 <c>import.meta.resolve</c>）。</param>
    /// <param name="fileExists">文件存在性探针；缺省用真文件系统。</param>
    public static SdkNodeLaunch ResolveNodeLaunch(
        ISdkManifestReader manifestReader,
        string dshDirectory,
        string clientManifestJson,
        string? sourceLoader = null,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(manifestReader);
        var exists = fileExists ?? File.Exists;
        var bin = ResolveDshBin(
            manifestReader.Read(dshDirectory), clientManifestJson, dshDirectory);

        if (exists(bin))
        {
            return new SdkNodeLaunch([bin], [], new Dictionary<string, string>());
        }

        var sourceBin = Path.GetFullPath(Path.Combine(dshDirectory, "src", "bin.ts"));
        var sourcePatch = Path.GetFullPath(
            Path.Combine(dshDirectory, "src", "sdk-source.cordis.patch.yml"));
        var sourceTsconfig = Path.GetFullPath(Path.Combine(dshDirectory, "tsconfig.json"));
        if (!exists(sourceBin) || !exists(sourcePatch) || !exists(sourceTsconfig))
        {
            throw new InvalidOperationException(
                $"@deepseek-ai/dsh is missing its built executable {bin} and complete source launch files "
                + $"{sourceBin}, {sourcePatch}, {sourceTsconfig}");
        }

        return new SdkNodeLaunch(
            ["--import", sourceLoader ?? DefaultSourceLoader, sourceBin],
            [sourcePatch],
            new Dictionary<string, string> { ["TSX_TSCONFIG_PATH"] = sourceTsconfig });
    }

    /// <summary>缺省 tsx loader 标记（上游 <c>import.meta.resolve('tsx/esm')</c>）。</summary>
    public const string DefaultSourceLoader = "tsx/esm";

    /// <summary>
    /// 把调用方选项 + 入口解析结果合成一条子进程规格。所有 filesystem 输入先按
    /// <paramref name="callerCwd"/> 绝对化；environment 是惰性的（调用时物化）。
    /// </summary>
    public static SdkRuntimeLaunch ResolveLaunch(
        SdkLaunchOptions options,
        string callerCwd,
        string command,
        SdkNodeLaunch nodeLaunch)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(nodeLaunch);
        callerCwd = Path.GetFullPath(callerCwd);

        var profile = options.Profile ?? "sdk";
        var patches = new List<string>(nodeLaunch.Patches);
        foreach (var patch in options.Patches ?? [])
        {
            patches.Add(Path.GetFullPath(patch, callerCwd));
        }

        var dshHome = options.DshHome is null ? null : Path.GetFullPath(options.DshHome, callerCwd);
        var args = new List<string>(nodeLaunch.NodeArgs) { "--profile", profile };
        foreach (var patch in patches)
        {
            args.Add("--patch");
            args.Add(patch);
        }

        return new SdkRuntimeLaunch(
            Command: command,
            Args: args,
            WorkingDirectory: options.ProcessCwd is null
                ? null
                : Path.GetFullPath(options.ProcessCwd, callerCwd),
            // ⚠️ 惰性：上游 `environment: () => ({...options.env ?? process.env, ...})`
            //    在子进程启动那一刻才物化；构造后改环境变量仍看得见（launch.spec.ts:132）。
            Environment: () =>
            {
                var result = new Dictionary<string, string?>();
                var source = options.Environment ?? ReadProcessEnvironment();
                foreach (var pair in source)
                {
                    result[pair.Key] = pair.Value;
                }
                foreach (var pair in nodeLaunch.Environment)
                {
                    result[pair.Key] = pair.Value;
                }
                if (dshHome is not null)
                {
                    result["DSH_HOME"] = dshHome;
                }
                return result;
            },
            // 上游 `JSON.stringify(profile)` 的等价物：手写 JSON 字符串引号，避免 AOT IL2026。
            Description: $"dsh profile \"{EscapeJsonString(profile)}\"",
            InitializeTimeoutMs: options.InitializeTimeoutMs ?? DefaultInitializeTimeoutMs,
            RequestTimeoutMs: options.RequestTimeoutMs,
            ShutdownTimeoutMs: options.ShutdownTimeoutMs,
            DisposeEofGraceMs: options.DisposeEofGraceMs,
            DisposeGraceMs: options.DisposeGraceMs);
    }

    private static IReadOnlyDictionary<string, string?> ReadProcessEnvironment()
    {
        var result = new Dictionary<string, string?>();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            result[(string)entry.Key] = (string?)entry.Value;
        }
        return result;
    }

    private sealed record PackageManifest(string? Version, string? Bin)
    {
        public static PackageManifest Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;

            string? bin = null;
            if (root.TryGetProperty("bin", out var b))
            {
                bin = b.ValueKind == JsonValueKind.String
                    ? b.GetString()
                    : b.ValueKind == JsonValueKind.Object && b.TryGetProperty("dsh", out var d)
                        && d.ValueKind == JsonValueKind.String
                            ? d.GetString()
                            : null;
            }

            return new PackageManifest(version, bin);
        }
    }

    private static PackageManifest ParseManifest(string json) => PackageManifest.Parse(json);

    /// <summary>
    /// 把 profile 名写成 JSON 字符串的内容（上游 <c>JSON.stringify</c>）。profile 来自调用方，
    /// 可能带引号或反斜杠；手写转义保持 wire 描述逐字正确，且不触发 AOT 的 IL2026。
    /// </summary>
    private static string EscapeJsonString(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default: builder.Append(ch); break;
            }
        }
        return builder.ToString();
    }
}
