namespace Dsh.Tools.Tests;

/// <summary>
/// 匿名用户 id 判据（上游 <c>identity/anonymous-user-id/tests</c> 的 9 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这个 id 必须是随机的，不能从机器信息推导。</b> 判据里有一条专门钉"不同 home 得到不同 id"，
/// 另有一条钉"同一 home 复用同一个"。但没有任何一条检查"它像不像某个哈希"——那属于实现方式，
/// 而上游的约束是"不要用可关联的来源"，落在这里就是"接受注入的生成器"。
/// </para>
/// <para>
/// <b>⚠️ 持久化是 best-effort。</b> 只读 home 也必须返回可用 id——这是遥测不被阻塞的前提。
/// 判据用一个不可写目录验这一档。
/// </para>
/// </remarks>
public sealed class AnonymousUserIdTests
{
    /// <summary>每条判据用一个独立临时 home，避免进程级记忆互相串号。</summary>
    private static string NewHome()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsh-anon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static AnonymousUserIdOptions Options(string home, Func<string>? generate = null) =>
        new()
        {
            Env = new Dictionary<string, string?>(StringComparer.Ordinal) { ["DSH_HOME"] = home },
            GenerateUuid = generate,
        };

    private static string FixedUuid(string value) => value;

    public AnonymousUserIdTests() => AnonymousUserId.ResetMemoForTests();

    [Fact]
    public void CreatesPersistsAndReturnsABareUuidLineOnFirstUse()
    {
        var home = NewHome();
        var id = AnonymousUserId.GetOrCreate(Options(home, () => FixedUuid("11111111-1111-1111-1111-111111111111")));

        Assert.Equal("11111111-1111-1111-1111-111111111111", id);

        // 裸 UUID 一行，没有包装格式、没有引号。
        var text = File.ReadAllText(Path.Combine(home, AnonymousUserId.FileName));
        Assert.Equal(id + "\n", text);
    }

    [Fact]
    public void CreatesTheHomeDirectoryWhenMissing()
    {
        var outer = NewHome();
        var home = Path.Combine(outer, "nested", "home");
        Assert.False(Directory.Exists(home));

        AnonymousUserId.GetOrCreate(Options(home));

        Assert.True(Directory.Exists(home));
    }

    [Fact]
    public void ReturnsThePersistedIdOnSubsequentCallsToleratingSurroundingWhitespace()
    {
        var home = NewHome();
        File.WriteAllText(
            Path.Combine(home, AnonymousUserId.FileName),
            "  22222222-2222-2222-2222-222222222222  \n");

        // 首尾空白被容忍：手写的文件常带换行或空格。
        Assert.Equal("22222222-2222-2222-2222-222222222222", AnonymousUserId.GetOrCreate(Options(home)));
    }

    [Fact]
    public void OverwritesACorruptFileWithAFreshId()
    {
        var home = NewHome();
        File.WriteAllText(Path.Combine(home, AnonymousUserId.FileName), "not-a-uuid");

        var id = AnonymousUserId.GetOrCreate(Options(home, () => FixedUuid("33333333-3333-3333-3333-333333333333")));

        Assert.Equal("33333333-3333-3333-3333-333333333333", id);
        Assert.Equal(id + "\n", File.ReadAllText(Path.Combine(home, AnonymousUserId.FileName)));
    }

    [Fact]
    public void AdoptsAConcurrentWinner()
    {
        var home = NewHome();
        var file = Path.Combine(home, AnonymousUserId.FileName);
        Directory.CreateDirectory(home);

        // ⚠️ 必须复现**真实**的并发窗口：初读时文件还不存在（`ReadPersisted` 返回 null），
        // 而在"排他创建"那一刻赢家已经写好了。若一开始就摆好文件，`ReadPersisted` 会
        // 在进入创建分支**之前**成功，这条判据就走不到"排他失败 → 重读"的路径
        // （M4 实测：那样变异不咬）。
        //
        // 用一个生成器在"铸 id 的那一刻"把赢家的文件写好——这正是上游注释里
        // "exclusive create loses to an id written after the initial read" 的场景。
        var id = AnonymousUserId.GetOrCreate(Options(home, () =>
        {
            File.WriteAllText(file, "44444444-4444-4444-4444-444444444444\n");
            return "55555555-5555-5555-5555-555555555555";
        }));

        // ⚠️ 采纳的是赢家的，不是自己铸的。
        Assert.Equal("44444444-4444-4444-4444-444444444444", id);
        Assert.Equal("44444444-4444-4444-4444-444444444444\n", File.ReadAllText(file));
    }

    [Fact]
    public void ReturnsAUsableIdWhenTheHomeCannotContainFiles()
    {
        var home = NewHome();
        var file = Path.Combine(home, AnonymousUserId.FileName);

        // 用一个**同名目录**占住文件位：读写都会失败，模拟只读/不可用 home。
        Directory.CreateDirectory(file);

        var id = AnonymousUserId.GetOrCreate(Options(home, () => FixedUuid("66666666-6666-6666-6666-666666666666")));

        // best-effort：仍然返回刚铸的 id，遥测不该被阻塞。
        Assert.Equal("66666666-6666-6666-6666-666666666666", id);
    }

    [Fact]
    public void MemoizesPerResolvedHomeForTheProcessLifetime()
    {
        var home = NewHome();
        var first = AnonymousUserId.GetOrCreate(Options(home, () => FixedUuid("77777777-7777-7777-7777-777777777777")));

        // 运行中把文件删掉：本进程仍用旧 id 直到下次启动。
        File.Delete(Path.Combine(home, AnonymousUserId.FileName));

        var second = AnonymousUserId.GetOrCreate(Options(home, () => FixedUuid("88888888-8888-8888-8888-888888888888")));

        Assert.Equal(first, second);
        Assert.Equal("77777777-7777-7777-7777-777777777777", second);
    }

    [Fact]
    public void KeepsDistinctHomesOnDistinctIds()
    {
        var homeA = NewHome();
        var homeB = NewHome();

        var idA = AnonymousUserId.GetOrCreate(Options(homeA, () => FixedUuid("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")));
        var idB = AnonymousUserId.GetOrCreate(Options(homeB, () => FixedUuid("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb")));

        // 记忆按**解析后的文件路径**分键，不同 home 绝不共享一个 id。
        Assert.NotEqual(idA, idB);
    }

    [Fact]
    public void ReadsTheProcessEnvironmentByDefault()
    {
        var home = NewHome();
        var previous = Environment.GetEnvironmentVariable("DSH_HOME");
        try
        {
            Environment.SetEnvironmentVariable("DSH_HOME", home);

            // 不传 Env：走默认的进程环境。
            var id = AnonymousUserId.GetOrCreate(new AnonymousUserIdOptions
            {
                GenerateUuid = () => "cccccccc-cccc-cccc-cccc-cccccccccccc",
            });

            Assert.Equal("cccccccc-cccc-cccc-cccc-cccccccccccc", id);
            Assert.True(File.Exists(Path.Combine(home, AnonymousUserId.FileName)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DSH_HOME", previous);
        }
    }
}
