namespace Dsh.Infra;

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>校验、规范化后的 payload 运行时元数据。</summary>
public sealed record PrimaryRuntimeManifest(
    string DesktopVersion,
    string Platform,
    string Arch,
    string Python,
    string? PayloadDigest,
    string? Node,
    string? Pnpm,
    IReadOnlyDictionary<string, string> PythonPackages);

/// <summary>bundled 运行时解析出的绝对入口与库路径。</summary>
public sealed record WorkspaceDependencyPaths(
    string Python,
    string PythonPackages,
    string? Node,
    string? NodePackages,
    string? Pnpm,
    IReadOnlyDictionary<string, string> PythonDistributions);

/// <summary>payload 元数据解析与入口路径的纯规则。</summary>
public static class PrimaryRuntimeRules
{
    private static readonly Regex VersionPattern = new(@"^\d+\.\d+\.\d+(?:[-+][\w.-]+)?$", RegexOptions.CultureInvariant);
    private static readonly Regex DigestPattern = new(@"^[a-f0-9]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex DistributionNamePattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex DistributionVersionPattern = new(@"^\d[\w.!+-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex NormalizeSeparators = new(@"[-_.]+", RegexOptions.CultureInvariant);

    private static readonly string[] Platforms = ["win32", "darwin", "linux"];
    private static readonly string[] Architectures = ["x64", "arm64"];

    /// <summary>校验 payload JSON 并把旧 components 形状规范化成顶层版本。</summary>
    public static PrimaryRuntimeManifest Parse(JsonObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        const string invalid = "primary runtime: invalid metadata";

        var isLegacy = value.ContainsKey("components");
        JsonObject? legacyComponents = null;
        if (isLegacy && !TryObject(value["components"], out legacyComponents))
        {
            throw new ArgumentException(invalid);
        }
        var versions = isLegacy ? legacyComponents! : value;
        if (isLegacy && (value.ContainsKey("python") || value.ContainsKey("node") || value.ContainsKey("pnpm")))
        {
            throw new ArgumentException(invalid);
        }

        if (!TryString(value["desktopVersion"], out var desktopVersion) || desktopVersion.Length == 0
            || !TryString(value["platform"], out var platform) || !Platforms.Contains(platform, StringComparer.Ordinal)
            || !TryString(value["arch"], out var arch) || !Architectures.Contains(arch, StringComparer.Ordinal)
            || !TryString(versions["python"], out var python) || !VersionPattern.IsMatch(python))
        {
            throw new ArgumentException(invalid);
        }

        string? node = null;
        if (versions.ContainsKey("node"))
        {
            if (!TryString(versions["node"], out node!) || !VersionPattern.IsMatch(node)) throw new ArgumentException(invalid);
        }

        string? pnpm = null;
        if (versions.ContainsKey("pnpm"))
        {
            if (node is null
                || !TryString(versions["pnpm"], out pnpm!) || !VersionPattern.IsMatch(pnpm)) throw new ArgumentException(invalid);
        }

        string? digest = null;
        if (value.ContainsKey("payloadDigest"))
        {
            if (!TryString(value["payloadDigest"], out digest!) || !DigestPattern.IsMatch(digest)) throw new ArgumentException(invalid);
        }

        JsonObject rawPackages;
        if (value["pythonPackages"] is null)
        {
            rawPackages = isLegacy ? [] : throw new ArgumentException(invalid);
        }
        else if (!TryObject(value["pythonPackages"], out var parsedPackages))
        {
            throw new ArgumentException(invalid);
        }
        else
        {
            rawPackages = parsedPackages!;
        }
        var packages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, versionNode) in rawPackages)
        {
            if (!DistributionNamePattern.IsMatch(name)
                || !TryString(versionNode, out var version) || !DistributionVersionPattern.IsMatch(version))
            {
                throw new ArgumentException(invalid);
            }
            var normalized = NormalizeSeparators.Replace(name.ToLowerInvariant(), "-");
            if (!packages.TryAdd(normalized, version)) throw new ArgumentException(invalid);
        }

        if (isLegacy)
        {
            foreach (var name in new[] { "numpy", "pandas" })
            {
                if (!TryString(versions[name], out var legacyVersion) || !VersionPattern.IsMatch(legacyVersion))
                {
                    throw new ArgumentException(invalid);
                }
                if (packages.TryGetValue(name, out var mapped) && mapped != legacyVersion)
                {
                    throw new ArgumentException($"primary runtime: conflicting {name} distribution version");
                }
            }
        }

        return new PrimaryRuntimeManifest(
            desktopVersion, platform, arch, python, digest, node, pnpm, packages);
    }

    /// <summary>按目标平台解析解释器、pnpm 和 site-packages 入口。</summary>
    public static WorkspaceDependencyPaths Paths(string root, PrimaryRuntimeManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(manifest);
        var dependencies = Path.Combine(root, "dependencies");
        var windows = manifest.Platform == "win32";
        var minor = string.Join('.', manifest.Python.Split('.').Take(2));

        var node = manifest.Node is null ? null : Path.Combine(dependencies, "node", "bin", windows ? "node.exe" : "node");
        var nodePackages = manifest.Node is null ? null : Path.Combine(dependencies, "node", "node_modules");
        var pnpm = manifest.Pnpm is null ? null : Path.Combine(dependencies, "pnpm", "bin", "pnpm.mjs");
        var python = windows
            ? Path.Combine(dependencies, "python", "python.exe")
            : Path.Combine(dependencies, "python", "bin", "python3");
        var packages = windows
            ? Path.Combine(dependencies, "python", "Lib", "site-packages")
            : Path.Combine(dependencies, "python", "lib", $"python{minor}", "site-packages");

        return new WorkspaceDependencyPaths(python, packages, node, nodePackages, pnpm, manifest.PythonPackages);
    }

    private static bool TryString(JsonNode? node, out string value)
    {
        value = "";
        if (node is JsonValue jsonValue && jsonValue.TryGetValue(out value!)) return true;
        value = "";
        return false;
    }

    private static bool TryObject(JsonNode? node, out JsonObject? value)
    {
        value = node as JsonObject;
        return value is not null;
    }
}
