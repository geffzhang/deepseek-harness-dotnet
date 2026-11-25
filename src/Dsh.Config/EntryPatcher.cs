namespace Dsh.Config;

using Dsh.Loader;

/// <summary>
/// 把补丁列表作用到一份配置行列表上（上游 <c>applyEntryPatches</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是配置分层的唯一实现，必须只有一份。</b> 上游把这个函数导出，
/// 让"启动时挂载"与"<c>dsh --dump-config</c> 离线打印"共用它，注释写得很直白：
/// 一份 dump 永远不能与真正启动时跑的东西走偏。本仓把这个约束保留——
/// 谁要应用补丁，都走 <see cref="Apply"/>，不要另写一遍"差不多"的。
/// </para>
/// <para>
/// <b>入参永不被修改。</b> 上游为此先 <c>structuredClone(data)</c>，理由是
/// "就地打补丁会把早先的补丁值烤进缓存的那份解析结果里，于是重复应用（配置热重载）
/// 再也回退不了一条被删掉或改过的补丁"。本仓的 <see cref="EntryOptions"/> 是不可变 record，
/// 这一条大半天然成立；<b>但组里的行列表仍是可变的</b>（插入要往它里面加东西），
/// 所以列表本身仍然显式复制——只读 record 挡不住"往里塞一行"。
/// </para>
/// <para>
/// <b>插入的行当场进索引。</b> 一次补丁列表里，后面的补丁可以打前面刚插进去的行。
/// 分层顺序是"每个 bundle 一层 → 用户层 → <c>--patch</c> 覆盖层"，
/// 后一层必须能配置或禁用前一层插入的行。少了这一步，被插入的行就是补丁不到的死角，
/// 而且不报错。
/// </para>
/// <para>
/// <b>插入的行与补丁里的对象不是同一个。</b> 上游把 <c>insert</c> 的元素直接 <c>push</c> 进去，
/// 而 <c>structuredClone</c> 只作用于 <c>data</c>，于是后续补丁改这些行时会就地改到
/// 补丁文件对象上——同一份补丁被应用两次，第二次看到的是第一次改过的值。
/// 本仓插入时也复制，于是这件事不可能发生。这是本仓比上游严格的地方，不是缺口。
/// </para>
/// <para>
/// <b>补丁换掉一个组的 <c>config</c> 时，那段数据要读成行（<c>C179</c>）。</b>
/// 上游靠结构化类型免掉这一步；本仓不做就只剩"一堆字典"，而"一堆字典"在下一轮插入里
/// 会被当成空的（见 <c>ApplyOverride</c> 的注释）。同时<b>这些新行不进 id 索引</b>——
/// 上游的 <c>buildMap</c> 只在开头和插入后跑，替换进来的子行从来不在 <c>entryMap</c> 里，
/// 于是后一层补丁按 id 打它们是 "not found"（上游 <c>renderConfigDump</c> 的注释把这句写明了）。
/// 这条本仓照抄：不是缺口，是上游的单遍索引如此。
/// </para>
/// </remarks>
public static class EntryPatcher
{
    /// <summary>应用一批补丁。</summary>
    /// <param name="data">原始配置行（不会被修改）。</param>
    /// <param name="patches">补丁列表，按顺序应用；为空时原样返回一份新的列表。</param>
    /// <param name="warn">被跳过的补丁的去处；为空时不报告。</param>
    /// <returns>应用完的配置行列表。</returns>
    /// <remarks>
    /// <b>空补丁列表也返回新列表，不返回入参。</b> 上游写的是 <c>[...data]</c>，
    /// 它买的是"调用方可以随便改返回值"这件事。本仓返回的是一份新的
    /// <see cref="List{T}"/>（以只读接口交出），语义相同：调用方拿到的不是入参那份。
    /// </remarks>
    public static IReadOnlyList<EntryOptions> Apply(
        IReadOnlyList<EntryOptions> data,
        IReadOnlyList<PatchOptions>? patches,
        Action<PatchWarning>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        // 上游：`if (!patches?.length) return [...data]`
        if (patches is null || patches.Count == 0)
        {
            return [.. data];
        }

        var rows = CloneRows(data);
        var index = new Dictionary<string, Slot>(StringComparer.Ordinal);
        IndexRange(rows, 0, index);

        foreach (var patch in patches)
        {
            if (patch.Insert is { } insert)
            {
                ApplyInsert(rows, index, patch, insert, warn);
                continue;
            }

            ApplyOverride(index, patch, warn);
        }

        return rows;
    }

    private static void ApplyInsert(
        List<EntryOptions> rows,
        Dictionary<string, Slot> index,
        PatchOptions patch,
        IReadOnlyList<EntryOptions> insert,
        Action<PatchWarning>? warn)
    {
        // 复制每个元素（含它的组列表）：后面索引出来的位置必须可写，
        // 而补丁里的 `insert` 是只读的、也不该被改写。
        var incoming = CloneRows(insert);

        if (patch.Id is not { Length: > 0 } id)
        {
            // 没有 id：插到根。
            var at = rows.Count;
            rows.AddRange(incoming);
            IndexRange(rows, at, index);
            return;
        }

        if (!index.TryGetValue(id, out var slot))
        {
            warn?.Invoke(new PatchWarning(PatchWarningKind.InsertTargetMissing, id));
            return;
        }

        var target = slot.Value;
        if (!target.IsGroup)
        {
            warn?.Invoke(new PatchWarning(PatchWarningKind.InsertTargetNotGroup, id));
            return;
        }

        // 上游：`if (!Array.isArray(target.config)) target.config = []`，然后 push。
        // 也就是说"config 不是列表"时**原值被丢掉**，而不是报错。照抄：
        // 一个声明成组却把 config 写成字符串的行，本来也没有"往它里面插行"的合理语义。
        var existing = target.Config as IReadOnlyList<EntryOptions> ?? [];
        var merged = new List<EntryOptions>(existing.Count + incoming.Count);
        merged.AddRange(existing);
        merged.AddRange(incoming);

        slot.Value = target with { Config = merged };

        // 新插进来的行从此可被后续补丁命中。位置从 merged 的旧长度之后开始。
        IndexRange(merged, existing.Count, index);
    }

    private static void ApplyOverride(
        Dictionary<string, Slot> index,
        PatchOptions patch,
        Action<PatchWarning>? warn)
    {
        if (patch.Id is not { Length: > 0 } id)
        {
            warn?.Invoke(new PatchWarning(PatchWarningKind.MissingId, null));
            return;
        }

        if (!index.TryGetValue(id, out var slot))
        {
            warn?.Invoke(new PatchWarning(PatchWarningKind.OverrideTargetMissing, id));
            return;
        }

        var target = slot.Value;

        // 名字对不上就不打。id 在别的树里指的是另一行时，静默覆盖会把那行的配置改坏。
        if (!string.IsNullOrEmpty(patch.Name)
            && !string.Equals(patch.Name, target.Name, StringComparison.Ordinal))
        {
            warn?.Invoke(new PatchWarning(PatchWarningKind.NameMismatch, id, patch.Name, target.Name));
            return;
        }

        var overrides = patch.Overrides;

        // **组的 `config` 要读成行（`C179`）。** 上游那行是 `target[key] = value`，而
        // `EntryOptions` 在 JS 里是结构化类型：补丁文件里 `config: [{ id: child }]` 赋进去
        // 就已经是"一串行"，不需要转换。本仓从 YAML 拿到的是"字典的列表"，不转换的后果
        // 不是报错，而是**静默丢行**——后面任何一次往这个组插入，`ApplyInsert` 里那句
        // `as IReadOnlyList<EntryOptions> ?? []` 都会把它们当空的。
        //
        // 判据只能在这里：补丁自己不知道目标是不是组（上游夹具里换子行的那条补丁**不写**
        // `group`），所以 `PatchDocument` 无从判断。
        //
        // **不能无条件转。** 普通插件的 config 里也常有对象数组（见 `IndexRange` 的注释），
        // 那些不是配置行；把它们转成行等于让"改插件自己的数据"变成"改配置树"。
        var group = overrides.Group.HasValue ? overrides.Group.Value : target.Group;
        var config = overrides.Config.HasValue ? overrides.Config.Value : target.Config;
        if (group is true)
        {
            config = EntryDocument.TryRows(config) ?? config;
        }

        // ⚠️ **`disabled` 是「一个键、两种载体」，覆盖时必须整体替换。**
        // 上游只有一个字段：`target.disabled = patch.disabled`，而它的值可以是布尔、
        // 也可以是表达式对象 `{__jsExpr}`（`vendor/loader/src/config/entry.ts:19` 的
        // `disabled?: boolean | null`，运行时被 js tag 撑开）。写 `true` 就是把原来那个
        // 表达式**整个换掉**。
        //
        // 本仓把它拆成 `Disabled` 与 `DisabledExpression` 两个字段（让"是表达式"在类型上
        // 可见，见 `EntryOptions` 的注释），于是覆盖时要**同时处理两半**：
        // 只按字段逐个合并会留下「`Disabled = true` 而 `DisabledExpression` 还是旧表达式」
        // 这种**两个字段同时为真**的状态，而 `DisabledExpression` 非空时本意是它优先
        // ⇒ 打上去的 `true` 被旧表达式压掉，补丁**看起来命中却毫无效果**。
        //
        // 上游的 `dsh-headless` 正是这种情形：base 层把 `hmr` 的 disabled 写成
        // `!!js "!ctx.get('profileContext')"`，headless 层用 `disabled: true` 覆盖它。
        var (disabled, disabledExpression) = ResolveDisabled(overrides, target);
        slot.Value = target with
        {
            Config = config,
            Group = group,
            Disabled = disabled,
            DisabledExpression = disabledExpression,
            Inject = overrides.Inject.HasValue ? overrides.Inject.Value : target.Inject,
            Isolate = overrides.Isolate.HasValue ? overrides.Isolate.Value : target.Isolate,
            Intercept = overrides.Intercept.HasValue ? overrides.Intercept.Value : target.Intercept,
        };
    }

    /// <summary>合并 <c>disabled</c> 的两半：哪一半被补丁提到了，就把另一半清掉。</summary>
    /// <param name="overrides">补丁的覆盖部分。</param>
    /// <param name="target">被覆盖的行。</param>
    /// <returns>合并后的两半（互斥）。</returns>
    /// <remarks>
    /// <para>
    /// <b>两条规则，缺一条都会留下"两个字段同时为真"。</b>
    /// </para>
    /// <para>
    /// ① 补丁写了 <c>DisabledExpression</c>（`disabled: !!js …`）⇒ 布尔那半清空
    /// （上游把整个 `disabled` 换成了表达式对象，布尔值不复存在）。
    /// </para>
    /// <para>
    /// ② 补丁写了 <c>Disabled</c>（`disabled: true|false|null`）⇒ 表达式那半清空。
    /// <b>这条是本仓特有的：</b> 上游只有"一个字段"，写什么就是什么；
    /// 本仓拆成两半之后，只写布尔就会把旧表达式留在原地，而
    /// `DisabledExpression` 非空表示"它优先"⇒ 新写的布尔被静默忽略。
    /// </para>
    /// <para>
    /// <b>两半都没提到 ⇒ 原样保留</b>（补丁没碰这个键，与上游"没提到就不动"一致）。
    /// </para>
    /// </remarks>
    private static (bool? Disabled, string? Expression) ResolveDisabled(
        EntryOptionsPatch overrides,
        EntryOptions target)
    {
        // 表达式优先判：`disabled: !!js …` 在解析期只设 DisabledExpression。
        if (overrides.DisabledExpression.HasValue)
        {
            return (null, overrides.DisabledExpression.Value);
        }

        if (overrides.Disabled.HasValue)
        {
            return (overrides.Disabled.Value, null);
        }

        return (target.Disabled, target.DisabledExpression);
    }

    /// <summary>
    /// 从某个位置起给这一层的行建索引，并递归进组。
    /// </summary>
    /// <remarks>
    /// 上游：<c>if (entry.group &amp;&amp; Array.isArray(entry.config)) buildMap(entry.config)</c>。
    /// <b>只下钻声明成组的行</b>——普通插件的 config 里也可能恰好是对象数组，
    /// 那些不是配置行，把它们当行索引会让补丁打到插件自己的数据上。
    /// </remarks>
    private static void IndexRange(IList<EntryOptions> owner, int from, Dictionary<string, Slot> index)
    {
        for (var position = from; position < owner.Count; position++)
        {
            var row = owner[position];
            if (row.Id is { Length: > 0 } id)
            {
                index[id] = new Slot(owner, position);
            }

            if (row.IsGroup && row.Config is IList<EntryOptions> children)
            {
                IndexRange(children, 0, index);
            }
        }
    }

    /// <summary>复制所有会被写的行列表（组里的那些），行本身是不可变 record 可直接共享。</summary>
    /// <remarks>
    /// <b>不复制行、只复制列表</b>，因为补丁对行的改动只能产出新 record，
    /// 而"往列表里加一行"是唯一会就地改的动作。上游的 <c>structuredClone</c> 更重，
    /// 但它同时也复制了插件配置里的任意嵌套数据——那些东西补丁碰不到。
    /// </remarks>
    private static List<EntryOptions> CloneRows(IReadOnlyList<EntryOptions> rows)
    {
        var copy = new List<EntryOptions>(rows.Count);
        foreach (var row in rows)
        {
            copy.Add(row.IsGroup ? row with { Config = CloneConfig(row.Config) } : row);
        }

        return copy;

        static object? CloneConfig(object? config) =>
            config is IReadOnlyList<EntryOptions> children ? CloneRows(children) : config;
    }

    /// <summary>某个 id 对应的行在它所在列表里的位置。</summary>
    /// <remarks>
    /// <b>必须持有列表 + 下标，不能只持有行本身。</b> 上游就地改对象，所以一个引用就够；
    /// 本仓的 record 改一次换一个实例，父列表里那份得跟着换，
    /// 否则"补丁生效了"只体现在索引里，写回和后续补丁看到的还是旧行。
    /// </remarks>
    private sealed class Slot(IList<EntryOptions> owner, int position)
    {
        public EntryOptions Value
        {
            get => owner[position];
            set => owner[position] = value;
        }
    }
}
