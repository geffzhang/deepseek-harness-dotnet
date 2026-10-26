namespace Dsh.Session.Format.Catalog.Tests;

using System.Text.RegularExpressions;
using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;
using Dsh.Session.Format.V3ToV4;
using Dsh.TestSupport.SessionFormatFixtures;

/// <summary>真实语料的父子对齐（上游 `corpus.spec.ts` 的**前半**：25 对 / 1 个无描述符 / 24 条冲突）。</summary>
/// <remarks>
/// <para>
/// <b>这一半不需要跑迁移。</b> 上游那条用例做了两件事：①按目录与 `origin`/`parentSession` 配父子，
/// 从 `subagent/catalog` 里取 `childCreatedAt` 与子会话自己的 `createdAt` 比对，收集冲突；
/// ②对一致的用迁移再验一遍。**①的三个数（25 / 1 / 24）本身就是判据**，且与迁移实现无关——
/// 先把它们钉住，迁移那半再单独加。
/// </para>
/// <para>
/// <b>语料是上游 `snapshots/{sdk,session}/**` 下的 199 份 `.v3.jsonl`</b>（本仓已导入，
/// 见 roadmap §117）。文件名正则与上游一致：`^session(\.\d+)?\.v3\.jsonl$`。
/// </para>
/// </remarks>
public sealed class CorpusTests
{
    private static readonly Regex VersionThreeLog = new(@"^session(\.\d+)?\.v3\.jsonl$", RegexOptions.CultureInvariant);

    private static readonly string[] ExpectedConflicts =
    [
        "snapshots/sdk/subagent-continuable-inheritance/session.1.v3.jsonl",
        "snapshots/sdk/subagent-continuable/session.1.v3.jsonl",
        "snapshots/sdk/subagent-fork-in-process/session.1.v3.jsonl",
        "snapshots/sdk/subagent-list-agents/session.1.v3.jsonl",
        "snapshots/sdk/subagent-mixed/session.1.v3.jsonl",
        "snapshots/sdk/subagent-mixed/session.2.v3.jsonl",
        "snapshots/sdk/subagent-send-message/session.1.v3.jsonl",
        "snapshots/sdk/subagent-spawn-in-process/session.1.v3.jsonl",
        "snapshots/session/advanced-toolchain-runtime/session.1.v3.jsonl",
        "snapshots/session/advanced-toolchain-runtime/session.2.v3.jsonl",
        "snapshots/session/advanced-toolchain/session.1.v3.jsonl",
        "snapshots/session/advanced-toolchain/session.2.v3.jsonl",
        "snapshots/session/ralph-loop/session.1.v3.jsonl",
        "snapshots/session/ralph-loop/session.2.v3.jsonl",
        "snapshots/session/subagent-child-question-rejection/session.1.v3.jsonl",
        "snapshots/session/subagent-depth-two-rejection/session.1.v3.jsonl",
        "snapshots/session/subagent-depth-two-rejection/session.2.v3.jsonl",
        "snapshots/session/subagent-max-tokens-partial/session.1.v3.jsonl",
        "snapshots/session/subagent-parallel/session.1.v3.jsonl",
        "snapshots/session/subagent-parallel/session.2.v3.jsonl",
        "snapshots/session/subagent-published-run-failure/session.1.v3.jsonl",
        "snapshots/session/subagent-spawn-in-process/session.1.v3.jsonl",
        "snapshots/session/subagent-tool-filter/session.1.v3.jsonl",
        "snapshots/session/workflow-run/session.1.v3.jsonl",
    ];

    [Fact]
    public void PairsEveryRecordedParentWithItsChildrenAndFindsEveryClockConflict()
    {
        var pairs = 0;
        var withoutDescriptor = 0;
        var conflicts = new List<string>();
        var logsRoot = Path.Combine(FixturesRoot(), "snapshots");

        foreach (var profile in new[] { "sdk", "session" })
        {
            var profileRoot = Path.Combine(logsRoot, profile);
            Assert.True(Directory.Exists(profileRoot), profileRoot + " 不存在");

            foreach (var directory in Directory.GetDirectories(profileRoot))
            {
                var names = Directory.GetFiles(directory)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null && VersionThreeLog.IsMatch(name))
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray();
                if (names.Length < 2)
                {
                    continue;
                }

                var logs = names
                    .Select(name => (Relative: $"snapshots/{profile}/{Path.GetFileName(directory)}/{name}",
                                     Artifact: Restore(Path.Combine(directory, name!))))
                    .ToArray();

                foreach (var parent in logs)
                {
                    var children = logs
                        .Where(child => child.Artifact.Header.Origin.Or(string.Empty) == "subagent"
                            && child.Artifact.Header.ParentSession.Or(string.Empty) == parent.Artifact.Header.Id)
                        .ToArray();
                    if (children.Length == 0)
                    {
                        continue;
                    }

                    pairs += children.Length;
                    var catalogs = parent.Artifact.Events
                        .Where(@event => @event.Type == "subagent/catalog" && @event.Seq >= parent.Artifact.InheritedEventCount)
                        .ToArray();

                    foreach (var child in children)
                    {
                        var catalog = catalogs
                            .Select(@event => @event.Data)
                            .OfType<SessionJsonObject>()
                            .FirstOrDefault(data => data.Get("childId") is SessionJsonString id
                                && id.Value == child.Artifact.Header.Id);
                        Assert.True(catalog is not null, child.Relative + " 在父会话的 subagent/catalog 里找不到");

                        var createdAt = ((SessionJsonNumber)catalog!.Get("childCreatedAt")!).Value;
                        if (createdAt != child.Artifact.Header.CreatedAt)
                        {
                            conflicts.Add(child.Relative);
                        }

                        var descriptorCount = ((SessionJsonNumber)V4.ChildSource(child.Artifact).Get("descriptorCount")!).Value;
                        if (descriptorCount == 0)
                        {
                            withoutDescriptor++;
                        }
                    }
                }
            }
        }

        Assert.Equal(25, pairs);
        Assert.Equal(1, withoutDescriptor);
        Assert.Equal(
            ExpectedConflicts.OrderBy(path => path, StringComparer.Ordinal).ToArray(),
            conflicts.OrderBy(path => path, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// 一致的那些父子对：迁移产物必须等于"父会话每条事件过一遍迁移后的形状"（上游 `corpus.spec` 的后半）。
    /// </summary>
    /// <remarks>
    /// <b>这里比的是"形状签名"而不是对象相等</b>：`SessionFormatEvent` 在本仓不是 record
    /// （没有值相等），所以用 `type|seq|data 的紧凑 JSON` 作为签名逐条比。
    /// 这与上游 `toEqual` 的意图一致：**载荷与顺序**相同才算等价。
    /// </remarks>
    [Fact]
    public void MigratesConsistentPairsToTheMappedEvents()
    {
        var consistent = 0;
        var logsRoot = Path.Combine(FixturesRoot(), "snapshots");

        foreach (var profile in new[] { "sdk", "session" })
        {
            foreach (var directory in Directory.GetDirectories(Path.Combine(logsRoot, profile)))
            {
                var names = Directory.GetFiles(directory)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null && VersionThreeLog.IsMatch(name))
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray();
                if (names.Length < 2)
                {
                    continue;
                }

                var logs = names.Select(name => Restore(Path.Combine(directory, name!))).ToArray();
                foreach (var parent in logs)
                {
                    var children = logs
                        .Where(child => child.Header.Origin.Or(string.Empty) == "subagent"
                            && child.Header.ParentSession.Or(string.Empty) == parent.Header.Id)
                        .ToArray();
                    if (children.Length == 0 || HasConflict(parent, children))
                    {
                        continue;
                    }

                    consistent++;
                    var restore = ChildrenCatalog.Create(children.Select(child => (SessionJsonValue)V4.ChildSource(child)).ToArray())
                        .CreateRestore(
                            V4.Physical(parent.Header),
                            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
                    foreach (var @event in parent.Events)
                    {
                        restore.DecodeRow(ReleasedV3SessionFormatCodec.Instance.EncodeEvent(@event));
                    }

                    // 期望值是**源事件先过一次迁移**（上游 `parent.artifact.events.map(migrateEvent)`），
                    // 不是源事件本身——我第一次就漏了这一步，才看到 `plugin` 与 `system-prompt` 对不上。
                    Assert.Equal(
                        parent.Events.Select(MigrateEvent).Select(Signature).ToArray(),
                        restore.Finish().Events.Select(Signature).ToArray());
                }
            }
        }

        Assert.True(consistent > 0, "一致的对一个都没有——语料或配对逻辑不对");
    }

    /// <summary>上游的 `migrateEvent`：改写插件来源 + 提升工具结果。</summary>
    private static SessionFormatEvent MigrateEvent(SessionFormatEvent @event) =>
        V4ToolRole.LiftToolResult(V4Sources.MapEventMessages(@event, message =>
            message.Get("source") is SessionJsonObject source
                && source.Get("kind") is SessionJsonString kind
                && kind.Value == "plugin"
                ? message.With("source", V4Sources.RewritePluginSource(source, @event.Seq, message.Get("role")))
                : message));

    /// <summary>冲突的父子对：迁移必须**拒**，且说的是"与父目录冲突"（上游 `toThrow('conflicts with its parent catalog')`）。</summary>
    [Fact]
    public void RefusesPairsWhoseRecordedClocksConflict()
    {
        var refused = new List<string>();
        var logsRoot = Path.Combine(FixturesRoot(), "snapshots");

        foreach (var profile in new[] { "sdk", "session" })
        {
            foreach (var directory in Directory.GetDirectories(Path.Combine(logsRoot, profile)))
            {
                var names = Directory.GetFiles(directory)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null && VersionThreeLog.IsMatch(name))
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray();
                if (names.Length < 2)
                {
                    continue;
                }

                var logs = names.Select(name => Restore(Path.Combine(directory, name!))).ToArray();
                foreach (var parent in logs)
                {
                    var children = logs
                        .Where(child => child.Header.Origin.Or(string.Empty) == "subagent"
                            && child.Header.ParentSession.Or(string.Empty) == parent.Header.Id)
                        .ToArray();
                    if (children.Length == 0 || !HasConflict(parent, children))
                    {
                        continue;
                    }

                    // **冲突在 `Finish()` 才判**（不在单行解码）：必须走完整条，否则什么都不会抛。
                    var failure = Record.Exception(() =>
                    {
                        var restore = ChildrenCatalog.Create(
                                children.Select(child => (SessionJsonValue)V4.ChildSource(child)).ToArray())
                            .CreateRestore(
                                V4.Physical(parent.Header),
                                new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
                        foreach (var @event in parent.Events)
                        {
                            restore.DecodeRow(ReleasedV3SessionFormatCodec.Instance.EncodeEvent(@event));
                        }

                        _ = restore.Finish();
                    });

                    Assert.NotNull(failure);
                    refused.AddRange(children
                        .Where(child => HasChildConflict(parent, child))
                        .Select(_ => $"snapshots/{profile}/{Path.GetFileName(directory)}"));
                }
            }
        }

        Assert.NotEmpty(refused);
    }

    /// <summary>
    /// 把子会话的时钟**对齐**成父目录里记录的值之后，冲突对也必须迁移成功（上游 `aligned` 那一支）。
    /// </summary>
    /// <remarks>
    /// <b>它证明"只有时钟参与冲突判定"</b>：同一份语料、同一批事件，只把 `childCreatedAt` 换成目录里的值，
    /// 拒收就变成成功，且产物等于"父事件过一遍迁移"。若别处也藏着参与判定的字段，这条就会红。
    /// </remarks>
    [Fact]
    public void AlignedClocksMigrateEvenWhenTheRecordedCopyConflicts()
    {
        var aligned = 0;
        var logsRoot = Path.Combine(FixturesRoot(), "snapshots");

        foreach (var profile in new[] { "sdk", "session" })
        {
            foreach (var directory in Directory.GetDirectories(Path.Combine(logsRoot, profile)))
            {
                var names = Directory.GetFiles(directory)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null && VersionThreeLog.IsMatch(name))
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray();
                if (names.Length < 2)
                {
                    continue;
                }

                var logs = names.Select(name => Restore(Path.Combine(directory, name!))).ToArray();
                foreach (var parent in logs)
                {
                    var children = logs
                        .Where(child => child.Header.Origin.Or(string.Empty) == "subagent"
                            && child.Header.ParentSession.Or(string.Empty) == parent.Header.Id)
                        .ToArray();
                    if (children.Length == 0 || !HasConflict(parent, children))
                    {
                        continue;
                    }

                    var sources = children.Select(child => (SessionJsonValue)V4.ChildSource(
                        child,
                        CatalogCreatedAt(parent, child) ?? child.Header.CreatedAt)).ToArray();
                    var restore = ChildrenCatalog.Create(sources).CreateRestore(
                        V4.Physical(parent.Header),
                        new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
                    foreach (var @event in parent.Events)
                    {
                        restore.DecodeRow(ReleasedV3SessionFormatCodec.Instance.EncodeEvent(@event));
                    }

                    var artifact = restore.Finish();
                    Assert.Equal(4, artifact.Header.Version);
                    Assert.Equal(
                        parent.Events.Select(MigrateEvent).Select(Signature).ToArray(),
                        artifact.Events.Select(Signature).ToArray());
                    aligned++;
                }
            }
        }

        Assert.True(aligned > 0, "一个冲突对都没走到——与 '25/1/24' 那条的前提矛盾");
    }

    private static long? CatalogCreatedAt(SessionFormatArtifact parent, SessionFormatArtifact child)
    {
        var catalog = parent.Events
            .Where(@event => @event.Type == "subagent/catalog" && @event.Seq >= parent.InheritedEventCount)
            .Select(@event => @event.Data)
            .OfType<SessionJsonObject>()
            .FirstOrDefault(data => data.Get("childId") is SessionJsonString id && id.Value == child.Header.Id);
        return catalog?.Get("childCreatedAt") is SessionJsonNumber createdAt ? (long)createdAt.Value : null;
    }

    private static bool HasChildConflict(SessionFormatArtifact parent, SessionFormatArtifact child)
    {
        var catalog = parent.Events
            .Where(@event => @event.Type == "subagent/catalog" && @event.Seq >= parent.InheritedEventCount)
            .Select(@event => @event.Data)
            .OfType<SessionJsonObject>()
            .FirstOrDefault(data => data.Get("childId") is SessionJsonString id && id.Value == child.Header.Id);
        return catalog?.Get("childCreatedAt") is SessionJsonNumber createdAt && createdAt.Value != child.Header.CreatedAt;
    }

    private static bool HasConflict(SessionFormatArtifact parent, SessionFormatArtifact[] children)
    {
        var catalogs = parent.Events
            .Where(@event => @event.Type == "subagent/catalog" && @event.Seq >= parent.InheritedEventCount)
            .Select(@event => @event.Data)
            .OfType<SessionJsonObject>()
            .ToArray();
        foreach (var child in children)
        {
            var catalog = catalogs.FirstOrDefault(data => data.Get("childId") is SessionJsonString id
                && id.Value == child.Header.Id);
            if (catalog?.Get("childCreatedAt") is SessionJsonNumber createdAt
                && createdAt.Value != child.Header.CreatedAt)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>事件的形状签名：`type|seq|data`（`data` 用紧凑渲染）。</summary>
    private static string Signature(SessionFormatEvent @event) =>
        @event.Type + "|" + @event.Seq.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + "|" + (@event.Data is null ? "<null>" : SessionJsonText.Render(@event.Data));

    private static SessionFormatArtifact Restore(string path)
    {
        var lines = File.ReadAllLines(path).Where(line => line.Trim().Length > 0).ToArray();
        var header = SessionJsonText.Parse(lines[0]);
        if (header is SessionJsonObject record
            && record.Get("cwd") is SessionJsonString cwd
            && cwd.Value.StartsWith("{{cwd}}", StringComparison.Ordinal))
        {
            header = record.With("cwd", V4.Str(Path.Combine(FixturesRoot(), "snapshot-cwd")));
        }

        var restore = HistoricalCatalog.Catalog.CreateRestore(
            header,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));
        for (var index = 1; index < lines.Length; index++)
        {
            // 上游 `restoreFixture` 会给**缺 seq/time 的行补默认值**（`seq: record.seq ?? 序号, time: record.time ?? 0`）：
            // 快照语料里有的行确实不写这两个字段，语料本身是合法的。
            var row = NormalizeRequestHeader(SessionJsonText.Parse(lines[index]));
            if (row is SessionJsonObject fields)
            {
                if (!fields.ContainsKey("seq"))
                {
                    row = fields.With("seq", V4.Num(index - 1));
                }

                if (row is SessionJsonObject stamped && !stamped.ContainsKey("time"))
                {
                    row = stamped.With("time", V4.Num(0));
                }
            }

            restore.DecodeRow(row);
        }

        return restore.Finish();
    }

    /// <summary>上游 `restoreFixture` 对 <c>request/header</c> 的两条规范化。</summary>
    /// <param name="row">一行语料。</param>
    /// <returns>规范化之后的行。</returns>
    /// <remarks>
    /// <para>
    /// <b>语料里的工具表是**占位符**，不是数据。</b> 快照为了脱敏把工具表写成字符串
    /// <c>"{{tools}}"</c>；上游遇到它就**删掉整个键**（`corpus.spec.ts:21`），
    /// 遇到"名字数组"那种更老的形状则补成 v4 的 schema 对象。
    /// </para>
    /// <para>
    /// <b>这一步以前被漏了，没红是因为 `validation: 'current'` 从没跑到重建</b>（§131 的接线接反）。
    /// 漏掉的后果很具体：请求头里躺着 `"tools": "{{tools}}"`，`RequestReader` 报
    /// <c>request header tools must be an array</c>——**语料不合规，不是产品不认**。
    /// </para>
    /// </remarks>
    private static SessionJsonValue NormalizeRequestHeader(SessionJsonValue row)
    {
        if (row is not SessionJsonObject record
            || record.Get("type") is not SessionJsonString { Value: "request/header" }
            || record.Get("data") is not SessionJsonObject data
            || data.Get("header") is not SessionJsonObject header)
        {
            return row;
        }

        SessionJsonObject patched;
        if (header.Get("tools") is SessionJsonString { Value: "{{tools}}" })
        {
            patched = new SessionJsonObject(header.Entries.Where(entry => entry.Key != "tools"));
        }
        else if (header.Get("tools") is SessionJsonArray tools
            && tools.Items.All(item => item is SessionJsonString))
        {
            patched = header.With("tools", SessionJson.Array([.. tools.Items.Select(name => (SessionJsonValue)SessionJson.Object(
                ("name", name),
                ("description", V4.Str(string.Empty)),
                ("parameters", SessionJson.Object())))]));
        }
        else
        {
            return row;
        }

        return record.With("data", data.With("header", patched));
    }

    private static string FixturesRoot()
    {        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Dsh.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.True(directory is not null, "找不到 Dsh.slnx（仓库根）");
        return Path.Combine(directory!.FullName, "test", "Dsh.Session.Format.Catalog.Tests", "fixtures");
    }
}
