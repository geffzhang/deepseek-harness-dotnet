namespace Dsh.Session.Format.Catalog.Tests;

using System.Text.RegularExpressions;
using Dsh.Session.Format;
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
            var row = SessionJsonText.Parse(lines[index]);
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

    private static string FixturesRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Dsh.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.True(directory is not null, "找不到 Dsh.slnx（仓库根）");
        return Path.Combine(directory!.FullName, "test", "Dsh.Session.Format.Catalog.Tests", "fixtures");
    }
}
