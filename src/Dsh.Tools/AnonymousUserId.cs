namespace Dsh.Tools;

using System.Text.RegularExpressions;
using Dsh.HomePaths;

/// <summary>
/// 每个 harness home 一份的匿名用户 id，供遥测与反馈共用（上游
/// <c>identity/anonymous-user-id</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这个 id 是随机的，不是推导出来的。</b> 上游明确写着"never derived from the
/// hostname, network address, git remote, or any other identifying source"。
/// 任何"用机器信息哈希出来"的实现都会把它变成**可关联的指纹**——那正是匿名 id 要避免的事。
/// </para>
/// <para>
/// <b>⚠️ 作用域是 harness home，不是机器。</b> 共用同一个 <c>$DSH_HOME</c> 的所有进程
/// 报告同一个 id；删掉那个文件后，下次启动会铸一个新的身份。
/// </para>
/// <para>
/// <b>⚠️ 持久化是 best-effort。</b> 只读的 home 目录里写不进去时，**仍然返回一个可用 id**
/// 供本次运行使用——遥测与反馈不该因为磁盘只读而被阻塞。下次启动会铸新的（因为没存下来），
/// 这是已知且可接受的代价。
/// </para>
/// <para>
/// <b>⚠️ 一次进程内只碰一次磁盘。</b> 结果按**解析后的文件路径**做进程级记忆：
/// 运行中把文件删掉，本进程仍用旧 id 直到下次启动。
/// </para>
/// </remarks>
public static partial class AnonymousUserId
{
    /// <summary>harness home 里存 id 的文件名（一行裸 UUID，无包装格式）。</summary>
    public const string FileName = ".anonymous-user-id";

    /// <summary>UUID 形状（8-4-4-4-12 的十六进制，大小写都收）。</summary>
    /// <remarks>
    /// <b>⚠️ 只校验形状，不校验版本位。</b> 上游的 <c>UUID_PATTERN</c> 也不看版本——
    /// 它要回答的是"这一行看起来是不是一个 id"，而不是"它是不是 RFC 4122 v4"。
    /// 加严会让历史上写下的 id 在升级后突然变成"损坏"。
    /// </remarks>
    [GeneratedRegex(@"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
        RegexOptions.IgnoreCase)]
    private static partial Regex UuidPattern();

    /// <summary>进程级记忆：按**解析后的文件路径**分键，不同 home 互不串号。</summary>
    private static readonly Dictionary<string, string> Memo = new(StringComparer.Ordinal);
    private static readonly Lock Gate = new();

    /// <summary>
    /// 取这个 harness home 的匿名 id；首次使用时铸造并持久化。
    /// </summary>
    /// <param name="options">home 位置与 UUID 生成的接缝；每一项都有默认值。</param>
    /// <returns>稳定的 per-harness-home 匿名 id。</returns>
    /// <remarks>
    /// <b>并发首次启动靠"排他创建"定胜负</b>：写用 <c>wx</c>（已存在即失败），
    /// 输的那个重读赢家写下的 id。<b>已知的窄窗口</b>：重读若恰好落在赢家"创建成功但还没写入"
    /// 之间，本次运行会出现两个进程内 id；下次启动会收敛到持久化的那个——
    /// 上游注释写明这是可接受的。
    /// </remarks>
    public static string GetOrCreate(AnonymousUserIdOptions? options = null)
    {
        var settings = options ?? new AnonymousUserIdOptions();
        var env = settings.Env ?? ReadProcessEnvironment();
        var home = HomePath.ResolveDshHome(null, env);
        var file = Path.Join(home, FileName);

        lock (Gate)
        {
            if (Memo.TryGetValue(file, out var cached)) return cached;

            var id = ReadPersisted(file);
            if (id is null)
            {
                var generate = settings.GenerateUuid ?? (() => Guid.NewGuid().ToString());
                var created = generate();
                try
                {
                    Directory.CreateDirectory(home);
                    // `wx`：已存在即失败。这是并发首启的裁决方式，不是"顺便加个选项"。
                    WriteExclusive(file, created);
                    id = created;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 排他失败（已存在）与"只读 home"都落在这里：
                    // 先重读一次，采纳赢家的 id；读不到就把刚铸的写进去（非排他）。
                    id = ReadPersisted(file);
                    if (id is null)
                    {
                        try
                        {
                            File.WriteAllText(file, created + "\n");
                        }
                        catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException)
                        {
                            // best-effort：宁可本次运行用一个没存下来的 id，也不阻塞遥测。
                        }

                        id = created;
                    }
                }
            }

            Memo[file] = id;
            return id;
        }
    }

    /// <summary>从一个文件读持久化的 id；缺席或损坏时返回 <see langword="null"/>。</summary>
    /// <param name="file">文件路径。</param>
    /// <returns>合法 id 或 <see langword="null"/>。</returns>
    private static string? ReadPersisted(string file)
    {
        string text;
        try
        {
            text = File.ReadAllText(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        // 容忍首尾空白：手写的文件常带换行或空格。
        var value = text.Trim();
        return UuidPattern().IsMatch(value) ? value : null;
    }

    private static void WriteExclusive(string file, string id)
    {
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream);
        writer.Write(id + "\n");
    }

    /// <summary>读进程环境（默认注入源）。</summary>
    /// <returns>环境字典。</returns>
    private static Dictionary<string, string?> ReadProcessEnvironment()
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key)
            {
                result[key] = entry.Value as string;
            }
        }

        return result;
    }

    /// <summary>清空进程级记忆（判据用；生产代码不应调用）。</summary>
    internal static void ResetMemoForTests()
    {
        lock (Gate)
        {
            Memo.Clear();
        }
    }
}

/// <summary>定位与生成 id 的环境接缝；每一项都有默认值。</summary>
public sealed record AnonymousUserIdOptions
{
    /// <summary>用于解析 <c>DSH_HOME</c> 的环境；省略时读进程环境。</summary>
    public IReadOnlyDictionary<string, string?>? Env { get; init; }

    /// <summary>UUID 生成器；省略时用 <see cref="Guid.NewGuid"/>（测试接缝）。</summary>
    public Func<string>? GenerateUuid { get; init; }
}
