namespace Dsh.Config;

using Dsh.Loader;

/// <summary>
/// 把"基础配置 ＋ 若干补丁层"合成为一份带来源注释的 YAML 文本（上游 <c>renderConfigDump</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的理由是"离线看"与"真启动"必须走同一套合成。</b> 上游把 <c>applyEntryPatches</c>
/// 导出给启动路径和 <c>dsh --dump-config</c> 共用，注释写得很硬：一份 dump 永远不能与真正
/// 启动时跑的东西走偏。本仓照抄这条约束：这里只调 <see cref="EntryPatcher.Apply"/>，绝不另写
/// "差不多"的合成。
/// </para>
/// <para>
/// <b>输出仍然是一份可加载的 YAML 文档。</b> 每个连续同源的段落前面有一行 <c># ==</c> 注释，
/// 说明这一段来自哪个文件、被哪些层改过。注释不影响加载，于是"给人看的来源"和
/// "给机器读的配置"是同一份文本，不需要两条输出通道（<c>T004</c>）。
/// </para>
/// <para>
/// <b>为什么放在 <c>Dsh.Config</c> 而不是单开一个 <c>Dsh.Boot.AppBoot</c>。</b>
/// 上游把它放在 <c>app-boot</c>，因为那个包同时拥有 YAML 方言与本函数；本仓把那套方言
/// （<see cref="YamlConfig"/> / <see cref="EntryDocument"/> / <see cref="EntryPatcher"/>）
/// 已经放在 <c>Dsh.Config</c>，而这个函数<b>只</b>需要方言 + 读文件，不需要 app-boot 的
/// 其余 3,000 行。开一个新工程只装一个渲染器，会让"配置层"与"启动装配"之间的边界变成
/// 一句空话（那份边界的判据还没落地）。登记在 <c>C176</c>。
/// </para>
/// <para>
/// <b>来源标注是位置 diff 出来的，不是记账出来的。</b> 补丁算法只会就地把行改掉或往末尾追加，
/// 所以"第 k 层之后"和"第 k-1 层之后"两个快照按下标一比，就知道哪一行是新来的、哪一行被改过。
/// 换一个会重排的实现，这套标注会静默错位——所以 <see cref="EntryPatcher"/> 的"只改写不重排"
/// 是这里的隐含前提。
/// </para>
/// </remarks>
public static class ConfigDump
{
    /// <summary>一层补丁及其在注释里的名字。</summary>
    /// <param name="Label">注释里显示的名字（文件基名或路径）。</param>
    /// <param name="Patches">这一层的补丁，按顺序应用。</param>
    public sealed record Layer(string Label, IReadOnlyList<PatchOptions> Patches);

    /// <summary>合成一份带来源注释的 YAML 文档。</summary>
    /// <param name="binName">读/解析错误与告警行里的前缀（上游是 <c>dsh</c>）。</param>
    /// <param name="absoluteConfigPath">基础配置文件（启动时 <c>include</c> 的那一个）。</param>
    /// <param name="layers">覆盖层，按应用顺序（后者赢）。</param>
    /// <param name="warn">被跳过的补丁的去处；为空时每行写一条到标准错误。</param>
    /// <returns>YAML 文本，末尾恒有一个换行。</returns>
    /// <exception cref="InvalidOperationException">配置文件读不出来。</exception>
    /// <exception cref="FormatException">配置文件不是合法 YAML、或顶层不是数组。</exception>
    public static string Render(
        string binName,
        string absoluteConfigPath,
        IReadOnlyList<Layer>? layers = null,
        Action<string>? warn = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(binName);
        ArgumentException.ThrowIfNullOrEmpty(absoluteConfigPath);

        layers ??= [];
        warn ??= line =>
        {
            // 显式 `\n`，不用 WriteLine：上游写的就是 `line + '\n'`，
            // 而标准错误在 Windows 上默认是 CRLF —— 那会让"逐字节比诊断"这条判据按平台漂移
            // （T001/T004 的输出契约是 LF）。
            Console.Error.Write(line + "\n");
        };

        var content = ReadConfig(binName, absoluteConfigPath);
        var baseRows = ParseConfig(binName, absoluteConfigPath, content);

        // 基础行的来源是**文件名**（不是路径）：dump 的第一段就是用户在 profile 目录里
        // 看到的那份文件，写全路径会让每一行注释都长到看不出来源。
        var baseLabel = Path.GetFileName(absoluteConfigPath);
        var origins = new List<Origin>(baseRows.Count);
        foreach (var _ in baseRows)
        {
            origins.Add(new Origin(baseLabel));
        }

        var composed = baseRows;
        var previous = CanonicalRows(baseRows);
        var previousWarningCount = 0;

        for (var count = 1; count <= layers.Count; count++)
        {
            var layer = layers[count - 1];

            // ⚠️ 快照 = 前 k 层**拍平后一次**应用，不是"逐层叠上去"。
            // 两者的差别是真实的：补丁算法只在**一次**调用里把插入的行放进索引，
            // 逐层重算会让第二层打到一个只有它自己看得见的子行——那棵树真启动时不存在。
            var warnings = new List<PatchWarning>();
            composed = EntryPatcher.Apply(baseRows, Flatten(layers, count), warnings.Add);

            // 每一层的告警列表是上一层的前缀延长（前面几层的补丁看到的前置状态一字不差），
            // 所以新尾巴属于刚加进来的这一层。
            for (var index = previousWarningCount; index < warnings.Count; index++)
            {
                warn($"{binName}: [{layer.Label}] {warnings[index]}");
            }

            previousWarningCount = warnings.Count;

            for (var index = 0; index < composed.Count; index++)
            {
                if (index >= previous.Count)
                {
                    // 追加行：它的来源就是刚加的这一层。
                    origins.Add(new Origin(layer.Label));
                }
                else if (!string.Equals(Canonical(composed[index]), previous[index], StringComparison.Ordinal))
                {
                    origins[index].PatchedBy.Add(layer.Label);
                }
            }

            previous = CanonicalRows(composed);
        }

        return Group(composed, origins, baseRows);
    }

    private static IReadOnlyList<PatchOptions> Flatten(IReadOnlyList<Layer> layers, int count)
    {
        var all = new List<PatchOptions>();
        for (var index = 0; index < count; index++)
        {
            all.AddRange(layers[index].Patches);
        }

        return all;
    }

    /// <summary>一行配置的规范形式，只用来判"这一层有没有改动它"。</summary>
    /// <remarks>
    /// <b>不能直接用 record 的相等。</b> <see cref="EntryOptions"/> 里 <c>Config</c> 是
    /// <see cref="object"/>，record 对集合字段是**引用比较**，而补丁每次产出的是新字典——
    /// 于是"值没变"的行会被判成"变了"，注释上多出一个假来源。
    /// 走一遍方言写回（<see cref="EntryDocument"/> + <see cref="YamlConfig.Dump"/>）得到的是
    /// 纯文本、键序固定、<c>!!js</c> 也照样写出的规范形式，比较它就是比较值。
    /// </remarks>
    private static string Canonical(EntryOptions row) =>
        YamlConfig.Dump(EntryDocument.Format([row]));

    private static List<string> CanonicalRows(IReadOnlyList<EntryOptions> rows)
    {
        var result = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            result.Add(Canonical(row));
        }

        return result;
    }

    /// <summary>按连续同源段分组渲染。</summary>
    /// <param name="composed">合成后的行。</param>
    /// <param name="origins">每行的来源。</param>
    /// <param name="baseRows">
    /// 基础配置里的行，用来还原**补丁覆盖后的键序**（`C377` ③）。
    /// 没有它们的话，补丁新加的键（比如 `disabled`）会被排到 `config` 之前，
    /// 而上游是"已存在的键保持原位、新键追加到末尾"。
    /// </param>
    private static string Group(
        IReadOnlyList<EntryOptions> composed,
        List<Origin> origins,
        IReadOnlyList<EntryOptions> baseRows)
    {
        var lines = new List<string>();
        string? currentLabel = null;
        var group = new List<EntryOptions>();

        void Flush()
        {
            if (currentLabel is null || group.Count == 0) return;

            lines.Add($"# == {currentLabel}");
            lines.Add(YamlConfig.Dump(EntryDocument.FormatForDump(group, baseRows)).TrimEnd());
            group.Clear();
        }

        for (var index = 0; index < composed.Count; index++)
        {
            var label = origins[index].PatchedBy.Count == 0
                ? origins[index].OriginLabel
                : $"{origins[index].OriginLabel}, patched by {string.Join(", ", origins[index].PatchedBy)}";

            if (!string.Equals(label, currentLabel, StringComparison.Ordinal))
            {
                Flush();
                currentLabel = label;
            }

            group.Add(composed[index]);
        }

        Flush();

        // 空配置（没有任何行）也照样以换行结尾：上游 `[].join('\n') + '\n'` 就是这个结果，
        // 而"空输出"和"一个空行"在管道里是两件不同的事。
        return string.Join("\n", lines) + "\n";
    }

    private static string ReadConfig(string binName, string absoluteConfigPath)
    {
        try
        {
            return File.ReadAllText(absoluteConfigPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 前缀与上游一致（`<bin>: failed to read config <path>: `），尾巴是平台自己的话。
            // 上游那段尾巴是 `Error: ENOENT: no such file or directory, open '...'`，
            // 这里换成 .NET 的异常消息——判据只落前缀（`C176`）。
            throw new InvalidOperationException(
                $"{binName}: failed to read config {absoluteConfigPath}: {error.Message}", error);
        }
    }

    private static IReadOnlyList<EntryOptions> ParseConfig(string binName, string absoluteConfigPath, string content)
    {
        object? parsed;
        try
        {
            parsed = YamlConfig.Load(content);
        }
        catch (FormatException error)
        {
            throw new FormatException(
                $"{binName}: failed to parse config {absoluteConfigPath}: {error.Message}", error);
        }

        if (parsed is not IReadOnlyList<object?> rows)
        {
            // 上游的文案就是这个；`EntryDocument.Parse` 的文案是另一句（不含路径），
            // 所以这一层自己先判形状——报错里必须带上"是哪个文件"。
            throw new FormatException(
                $"{binName}: config {absoluteConfigPath} must be a top-level YAML array of entries");
        }

        return EntryDocument.Parse(rows);
    }

    /// <summary>一行的来源：来自哪个文件、被哪些层改过。</summary>
    private sealed class Origin(string originLabel)
    {
        public string OriginLabel { get; } = originLabel;

        public List<string> PatchedBy { get; } = [];
    }
}
