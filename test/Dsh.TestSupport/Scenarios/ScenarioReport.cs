namespace Dsh.TestSupport.Scenarios;

using System.Text;
using Dsh.TestSupport.Json;

/// <summary>
/// 一次场景运行的机读报告。
/// </summary>
/// <remarks>
/// <para>
/// 判据④要"可机读、可回归"。可机读容易，可回归难——难点全在**确定性**上：
/// 报告里只要有一个会变的东西（时钟、耗时、绝对路径、GUID、字典枚举顺序），
/// 它就永远对不上自己上一次的输出，"回归"退化成"每次都是新的"。
/// 所以本类型刻意只有三个字段：<see cref="Id"/>、<see cref="Source"/>、<see cref="Checks"/>。
/// 没有时间戳，没有耗时，没有机器名。**耗时属于控制台输出，不属于报告。**
/// </para>
/// <para>
/// <b>为什么是 NDJSON 而不是一棵 JSON 树。</b> 一棵树在 git 里被 pretty-print 之后，
/// 改一条检查会让整份文件的 diff 变成几十行；压缩成一行的树又完全没法看。
/// 一行一条检查，diff 就精确落到"哪条检查变了"。这也与全仓的 JSONL 习惯一致。
/// </para>
/// <para>
/// <b>不排序。</b> 报告按调用方加入的顺序输出。排序看着"更规范"，但它会把
/// "检查顺序变了"这个真实信号抹掉——顺序本身是场景语义的一部分。
/// </para>
/// </remarks>
public sealed class ScenarioReport
{
    private readonly List<ScenarioCheck> _checks = [];

    /// <summary>创建报告。</summary>
    /// <param name="id">场景标识（同一批里应当唯一）。</param>
    /// <param name="source">来源标签。<b>必须是可重定位的相对标签</b>，不能是绝对路径。</param>
    public ScenarioReport(string id, string source)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(source);

        Id = id;
        Source = source;
    }

    /// <summary>场景标识。</summary>
    public string Id { get; }

    /// <summary>来源标签（夹具的相对路径或语料名）。</summary>
    public string Source { get; }

    /// <summary>已加入的检查，按加入顺序。</summary>
    public IReadOnlyList<ScenarioCheck> Checks => _checks;

    /// <summary>整体判定。</summary>
    /// <remarks>
    /// <para>三态，且规则刻意不对称：</para>
    /// <list type="bullet">
    /// <item><description>任一检查失败 → <see cref="ScenarioCheckStatus.Failed"/>；</description></item>
    /// <item><description>否则<b>至少有一条真的通过</b> → <see cref="ScenarioCheckStatus.Passed"/>；</description></item>
    /// <item><description>否则（空报告，或全被跳过）→ <see cref="ScenarioCheckStatus.Skipped"/>。</description></item>
    /// </list>
    /// <para>
    /// 第三条是关键：一份"什么都没验"的报告判成 <c>passed</c>，就是最标准的假绿——
    /// 它在 CI 里和"验过且通过"长得一模一样。判成 <c>skipped</c> 至少会让读报告的人停下来问一句
    /// "为什么一条都没跑"。
    /// </para>
    /// </remarks>
    public ScenarioCheckStatus Status
    {
        get
        {
            if (_checks.Exists(check => check.Status == ScenarioCheckStatus.Failed))
            {
                return ScenarioCheckStatus.Failed;
            }

            return _checks.Exists(check => check.Status == ScenarioCheckStatus.Passed)
                ? ScenarioCheckStatus.Passed
                : ScenarioCheckStatus.Skipped;
        }
    }

    /// <summary>失败的检查数。</summary>
    public int FailedCount => _checks.Count(check => check.Status == ScenarioCheckStatus.Failed);

    /// <summary>加入一条检查。</summary>
    /// <param name="check">检查结果。</param>
    /// <returns>自身，便于链式构建。</returns>
    public ScenarioReport Add(ScenarioCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        _checks.Add(check);
        return this;
    }

    /// <summary>
    /// 输出为 NDJSON：首行场景头、中间每行一条检查、末行判定。
    /// </summary>
    /// <returns>以 LF 结尾的 NDJSON 文本。</returns>
    public string ToJsonl()
    {
        var builder = new StringBuilder();

        builder.Append(JsJsonWriter.ToCompactJson(
            JsonObject.Create()
                .Set("type", new JsonString("scenario"))
                .Set("id", new JsonString(Id))
                .Set("source", new JsonString(Source))));

        foreach (var check in _checks)
        {
            builder.Append('\n');
            builder.Append(JsJsonWriter.ToCompactJson(ToJson(check)));
        }

        builder.Append('\n');
        builder.Append(JsJsonWriter.ToCompactJson(
            JsonObject.Create()
                .Set("type", new JsonString("verdict"))
                .Set("status", new JsonString(StatusName(Status)))
                .Set("total", JsonNumber.FromInt64(_checks.Count))
                .Set("passed", JsonNumber.FromInt64(_checks.Count(c => c.Status == ScenarioCheckStatus.Passed)))
                .Set("failed", JsonNumber.FromInt64(FailedCount))
                .Set("skipped", JsonNumber.FromInt64(_checks.Count(c => c.Status == ScenarioCheckStatus.Skipped)))));

        builder.Append('\n');
        return builder.ToString();
    }

    private static JsonObject ToJson(ScenarioCheck check)
    {
        var json = JsonObject.Create()
            .Set("type", new JsonString("check"))
            .Set("name", new JsonString(check.Name))
            .Set("status", new JsonString(StatusName(check.Status)));

        // 只有真实存在的字段才写。**空值不补 null**：多一个 "expected":null 就让报告多一列噪声，
        // 而且"字段缺失"与"字段为 null"在读报告的人眼里是两种意思。
        if (check.Location is { } location)
        {
            json.Set("location", JsonObject.Create()
                .Set("kind", new JsonString(location.Kind))
                .Set("index", JsonNumber.FromInt64(location.Index)));
        }

        if (check.Expected is { } expected)
        {
            json.Set("expected", new JsonString(expected));
        }

        if (check.Actual is { } actual)
        {
            json.Set("actual", new JsonString(actual));
        }

        if (check.Message is { } message)
        {
            json.Set("message", new JsonString(message));
        }

        return json;
    }

    private static string StatusName(ScenarioCheckStatus status) => status switch
    {
        ScenarioCheckStatus.Passed => "passed",
        ScenarioCheckStatus.Failed => "failed",
        _ => "skipped",
    };
}
