namespace Dsh.Boot.AppBoot;

using Dsh.Config;

/// <summary>
/// profile 的 <c>package.json</c> 清单：读、写、以及三处"改写 bundle 列表"的归一化
/// （上游 <c>readProfileManifest</c> / <c>writeProfileManifest</c> / <c>withBundles</c> /
/// <c>dropRetiredBundles</c> / <c>normalizeShippedProfile</c> / <c>bundlePatchFiles</c> /
/// <c>bundlePatchPaths</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>清单在内存里就是"JSON 数据树"，不是强类型对象。</b> 上游 <c>ProfileManifest</c> 是
/// <c>Partial&lt;DshPackageManifest&gt;</c>，字段之外的东西原样留着（写回时也带回去）；
/// 本仓用 <c>Dictionary&lt;string, object?&gt;</c> 走同一条路，因为这里的约束是
/// "**用户手写的字段不能被我们吃掉**"——一个叫 <c>scripts</c> 的字段被丢掉，
/// 下次 <c>npm install</c> 就找不到它了。
/// </para>
/// <para>
/// <b>写回的两条格式契约</b>（上游 <c>JSON.stringify(manifest, undefined, 2) + '\n'</c>）：
/// 两空格缩进、末尾一个换行。缩进宽度决定这个文件在版本控制里的 diff 长什么样。
/// ⚠️ 一处已知差（<c>C180</c>）：<c>System.Text.Json</c> 会把非 ASCII 转成 <c>\uXXXX</c>
/// 而 Node 原样保留；纯 ASCII 的清单逐字节相同。
/// </para>
/// </remarks>
public static class ProfileManifest
{
    /// <summary>读一个 profile 目录的清单。</summary>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="dir">profile 目录。</param>
    /// <returns>清单数据树。</returns>
    /// <exception cref="InvalidOperationException">文件读不出来。</exception>
    /// <exception cref="FormatException">内容不是合法 JSON。</exception>
    /// <exception cref="InvalidOperationException">解析出来不是 JSON 对象。</exception>
    public static IReadOnlyDictionary<string, object?> Read(string binName, string dir)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentException.ThrowIfNullOrEmpty(dir);

        var path = Path.Join(dir, ProfileLayout.ManifestFileName);
        string raw;
        try
        {
            raw = File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 上游：`throw new Error(`${binName}: failed to read profile manifest ${path}: ${String(error)}`)`。
            throw new InvalidOperationException(
                $"{binName}: failed to read profile manifest {path}: {error.Message}", error);
        }

        // **解析失败不加前缀**：上游这里让 `JSON.parse` 的 SyntaxError 原样冒出去
        // （它是少数几条不带 `<bin>:` 前缀的错误之一）。照抄——判据只落在"抛"上。
        var parsed = JsonConfig.Load(raw);

        return parsed as IReadOnlyDictionary<string, object?>
            ?? throw new InvalidOperationException($"{binName}: profile manifest {path} must hold a JSON object");
    }

    /// <summary>把一个清单写回 profile 目录（两空格 JSON ＋ 末尾换行）。</summary>
    /// <param name="dir">profile 目录。</param>
    /// <param name="manifest">要持久化的清单。</param>
    public static void Write(string dir, IReadOnlyDictionary<string, object?> manifest)
    {
        ArgumentException.ThrowIfNullOrEmpty(dir);
        ArgumentNullException.ThrowIfNull(manifest);

        File.WriteAllText(Path.Join(dir, ProfileLayout.ManifestFileName), JsonConfig.Dump(manifest) + "\n");
    }

    /// <summary>读出 <c>dsh.profile.bundles</c>；没有这一段时是空列表。</summary>
    /// <param name="manifest">清单。</param>
    /// <returns>有序 bundle 名。</returns>
    /// <exception cref="InvalidOperationException">这一段在，但不是字符串列表。</exception>
    /// <remarks>
    /// <b>上游这里不校验</b>：<c>bundles</c> 写成字符串时，`for (const x of bundles)` 会开始
    /// 逐个字符迭代，然后在下游某处炸得莫名其妙。本仓当场说清楚是哪一段。
    /// </remarks>
    public static IReadOnlyList<string> Bundles(IReadOnlyDictionary<string, object?> manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (!TryNested(manifest, "dsh", "profile", out var profile)) return [];
        if (!profile.TryGetValue("bundles", out var value) || value is null) return [];

        if (value is not IReadOnlyList<object?> rows)
        {
            throw new InvalidOperationException("dsh.profile.bundles must be a list of bundle names");
        }

        var bundles = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            if (row is not string name)
            {
                throw new InvalidOperationException("dsh.profile.bundles must be a list of bundle names");
            }

            bundles.Add(name);
        }

        return bundles;
    }

    /// <summary>把 <c>dsh.profile.bundles</c> 换成给定列表，保留其余所有字段。</summary>
    /// <param name="manifest">原清单。</param>
    /// <param name="bundles">新的 bundle 列表。</param>
    /// <returns>新清单（不修改入参）。</returns>
    public static IReadOnlyDictionary<string, object?> WithBundles(
        IReadOnlyDictionary<string, object?> manifest,
        IReadOnlyList<string> bundles)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(bundles);

        // `{ ...manifest, dsh: { ...manifest.dsh, profile: { ...manifest.dsh?.profile, bundles } } }`
        // ——注意 `dsh` 与 `dsh.profile` **总是**变成对象，哪怕原来没有。
        var dsh = CopyOf(manifest, "dsh");
        var profile = CopyOf(dsh, "profile");
        profile["bundles"] = new List<string>(bundles);
        dsh["profile"] = profile;

        var result = new Dictionary<string, object?>(manifest, StringComparer.Ordinal);
        result["dsh"] = dsh;
        return result;
    }

    /// <summary>从清单里删掉早期发行版带过、当前安装已不带的 bundle；删到了才写回。</summary>
    /// <param name="dir">profile 目录。</param>
    /// <param name="manifest">原清单。</param>
    /// <returns>清单（删到了就是新的那份，没删就是入参本身）。</returns>
    public static IReadOnlyDictionary<string, object?> DropRetiredBundles(
        string dir,
        IReadOnlyDictionary<string, object?> manifest)
    {
        var bundles = Bundles(manifest);
        var kept = new List<string>(bundles.Count);
        foreach (var bundle in bundles)
        {
            if (!ProfileLayout.RetiredBundles.Contains(bundle)) kept.Add(bundle);
        }

        // 长度没变就是一条都没删。上游用的是 `kept.length === bundles.length`。
        if (kept.Count == bundles.Count) return manifest;

        var normalized = WithBundles(manifest, kept);
        Write(dir, normalized);
        return normalized;
    }

    /// <summary>
    /// 把一个**精确等于**安装方拥有的 bundle 元组归一化到出厂模板；其余列表原样不动。
    /// </summary>
    /// <param name="name">profile 名。</param>
    /// <param name="dir">profile 目录。</param>
    /// <param name="manifest">原清单。</param>
    /// <returns>清单（归一化了就是新的那份）。</returns>
    /// <remarks>
    /// <b>判据是"逐位相等"而不是"包含"。</b> 用户在 headless 里多装了一个 bundle 之后，
    /// 那个列表就不再是"安装方拥有的样子"，于是不再被悄悄改回模板——否则用户每次启动
    /// 都要重新加一遍。
    /// </remarks>
    public static IReadOnlyDictionary<string, object?> NormalizeShippedProfile(
        string name,
        string dir,
        IReadOnlyDictionary<string, object?> manifest)
    {
        if (!ProfileLayout.Templates.TryGetValue(name, out var template)) return manifest;
        if (!TryNested(manifest, "dsh", "profile", out var profile)) return manifest;
        if (!profile.ContainsKey("bundles")) return manifest;

        if (!ProfileLayout.InstallationOwnedProfileTuples.TryGetValue(name, out var owned)) return manifest;

        var bundles = Bundles(manifest);
        if (!SameBundles(bundles, owned)) return manifest;

        var normalized = WithBundles(manifest, template);
        Write(dir, normalized);
        return normalized;
    }

    /// <summary>读出一个 bundle 声明的补丁文件（字符串一个、列表按序）。</summary>
    /// <param name="bundle">bundle 的 <c>dsh.bundle</c> 声明。</param>
    /// <returns>包内相对的补丁文件路径，按应用顺序。</returns>
    /// <exception cref="InvalidOperationException"><c>patch</c> 既不是字符串也不是字符串列表。</exception>
    public static IReadOnlyList<string> BundlePatchFiles(IReadOnlyDictionary<string, object?> bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);

        if (!bundle.TryGetValue("patch", out var patch))
        {
            throw new InvalidOperationException("dsh.bundle.patch must be a file path or a list of file paths");
        }

        // `typeof patch === 'string' ? [patch] : patch`：字符串包装成一项，其余原样交给下面的校验。
        if (patch is string single) return [single];

        if (patch is not IReadOnlyList<object?> rows)
        {
            throw new InvalidOperationException("dsh.bundle.patch must be a file path or a list of file paths");
        }

        var files = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            if (row is not string file)
            {
                throw new InvalidOperationException("dsh.bundle.patch must be a file path or a list of file paths");
            }

            files.Add(file);
        }

        return files;
    }

    /// <summary>把 <c>dsh.bundle</c> 声明解析成有序的绝对补丁文件路径。</summary>
    /// <param name="packageDir">bundle 包的绝对目录。</param>
    /// <param name="bundle">bundle 的 <c>dsh.bundle</c> 声明。</param>
    /// <returns>绝对路径，按应用顺序。</returns>
    /// <remarks>
    /// <b>必须归一化，不能只用 <see cref="Path.Join(string?, string?)"/>。</b>
    /// 上游用的是 Node 的 <c>join</c>，它会把 <c>./</c> 与 <c>../</c> 一起吃掉；而 <c>Path.Join</c>
    /// 只拼接、不归一化，于是包声明的 <c>./cordis.patch.yml</c> 会变成
    /// <c>&lt;dir&gt;\./cordis.patch.yml</c>。这个值是要**外露**的（它进 <c>ProfileLayer.patchPaths</c>，
    /// 也会出现在"读不了补丁"的诊断里），差一个 <c>./</c> 就是两种拼法。
    /// 打开文件不会因此失败（两端都容忍 <c>./</c>），所以这条缺陷曾经在**零判据**下活了两个切片
    /// ——§146 拿上游夹具一跑就现形（<c>C189</c>）。
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="packageDir"/> 不是绝对路径。</exception>
    public static IReadOnlyList<string> BundlePatchPaths(string packageDir, IReadOnlyDictionary<string, object?> bundle)
    {
        ArgumentException.ThrowIfNullOrEmpty(packageDir);
        if (!Path.IsPathFullyQualified(packageDir))
        {
            // 上游容忍相对基目录（结果也是相对的），但真实调用点上的 packageDir 永远来自
            // "解析到的包目录"。要求绝对，是为了不让"归一化"这件事只在一半输入上成立。
            throw new ArgumentException($"packageDir must be an absolute path: {packageDir}", nameof(packageDir));
        }

        var files = BundlePatchFiles(bundle);
        var paths = new List<string>(files.Count);
        foreach (var file in files)
        {
            paths.Add(Path.GetFullPath(Path.Join(packageDir, file), packageDir));
        }

        return paths;
    }

    /// <summary>按段读出一个嵌套对象；中途缺任何一段就返回 <see langword="false"/>。</summary>
    /// <param name="manifest">清单。</param>
    /// <param name="first">第一段的键。</param>
    /// <param name="second">第二段的键。</param>
    /// <param name="value">读到的对象。</param>
    /// <returns>是否读到。</returns>
    internal static bool TryNested(
        IReadOnlyDictionary<string, object?> manifest,
        string first,
        string second,
        out IReadOnlyDictionary<string, object?> value)
    {
        value = manifest;
        if (!manifest.TryGetValue(first, out var outer) || outer is not IReadOnlyDictionary<string, object?> outerMap)
        {
            return false;
        }

        if (!outerMap.TryGetValue(second, out var inner) || inner is not IReadOnlyDictionary<string, object?> innerMap)
        {
            return false;
        }

        value = innerMap;
        return true;
    }

    private static Dictionary<string, object?> CopyOf(IReadOnlyDictionary<string, object?> source, string key) =>
        source.TryGetValue(key, out var value) && value is IReadOnlyDictionary<string, object?> nested
            ? new Dictionary<string, object?>(nested, StringComparer.Ordinal)
            : new Dictionary<string, object?>(StringComparer.Ordinal);

    private static bool SameBundles(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count) return false;

        for (var index = 0; index < left.Count; index++)
        {
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal)) return false;
        }

        return true;
    }
}
