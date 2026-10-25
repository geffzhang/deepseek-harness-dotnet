namespace Dsh.TestSupport.Normalization;

using System.Text;
using System.Text.RegularExpressions;
using Dsh.TestSupport.Json;

/// <summary>
/// 会话转录与会话日志的归一化。
/// </summary>
/// <remarks>
/// <para>
/// 移植自 <c>packages/test-support/session-snapshot/src/normalize.ts</c>（666 行）。
/// 目标不是"清洗日志"，而是把一次运行里所有**必然不同**的东西换成稳定记号，同时**保留**
/// 所有语义载荷：会话 id、运行 cwd、RPC id、时间戳、目标生命周期时钟、hook 耗时。
/// 只要某个字段保留下来，它就变成回归信号；只要它被换成记号，噪声就不再触发假警报。
/// 这个取舍是归一化器唯一的设计问题，其余都是细节纪律。
/// </para>
/// <para>
/// <b>刻意缺席：<c>normalizeSessionSnapshots</c>。</b> 上游这个入口依赖
/// <c>prepareSessionSnapshotFixtureForComparison</c>（<c>llm-replay</c>），
/// 而后者要的是完整的会话格式目录——v0→v4 的 <c>decodeRow</c> / <c>encodeCurrentEvent</c> 迁移链。
/// 那条链属于另一批工作，不在本切片内。**故意不提供抛异常的空壳**：
/// 一个"能调用但必然失败"的方法会诱使调用方写兼容代码，而缺失的方法会立刻在编译期暴露。
/// 依赖它的比对入口（<c>normalizeSessionSnapshots</c>、<c>redactSessionSnapshotIds</c> 的组合）
/// 等格式目录到位后一并接上。
/// </para>
/// </remarks>
public static class SessionNormalizer
{
    private static readonly string[] PackedChunkRowTypes =
        ["text-chunks", "reasoning-chunks", "tool-call-chunks"];

    /// <summary>
    /// 归一化原始 stdout 转录（换行分隔的 JSON-RPC 帧）。
    /// </summary>
    /// <param name="rawStdout">采集到的 stdout（已按 UTF-8 解码）。</param>
    /// <param name="ctx">本次运行的易变值。</param>
    /// <param name="options">可选开关；<see langword="null"/> 等价于默认（canonical + legacy）。</param>
    /// <returns>NDJSON：每行一个紧凑帧，末尾带换行。</returns>
    /// <remarks>
    /// <para>
    /// JSON-RPC 的 <c>id</c> 被重写成"按首次出现顺序编号的 1, 2, 3 …"。请求与响应靠 id 关联，
    /// 所以重排必须**保持关联**：同一个不同 id 得到同一个序号。
    /// </para>
    /// <para>
    /// 非法 JSON 直接抛——这是刻意的协议 stdout 纯净性检查，不是疏忽。
    /// </para>
    /// </remarks>
    public static string NormalizeStdout(
        string rawStdout,
        NormalizeContext ctx,
        NormalizeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rawStdout);
        ArgumentNullException.ThrowIfNull(ctx);

        var settings = options ?? NormalizeOptions.Default;
        var lines = NonBlankLines(rawStdout);
        var idSequence = new Dictionary<string, long>(StringComparer.Ordinal);
        var frames = new List<JsonValue>(lines.Count);

        foreach (var line in lines)
        {
            var frame = JsonValue.Parse(line);
            if (frame is JsonObject record
                && record.Get("id") is { } id
                && id is not JsonNull)
            {
                // 键取 JSON.stringify(id) 而不是字符串化：数字 1 与字符串 "1" 是两个不同的 RPC id，
                // 混成一个序号会把请求和响应错配到一起。
                var key = JsJsonWriter.ToCompactJson(id);
                if (!idSequence.TryGetValue(key, out var stable))
                {
                    stable = idSequence.Count + 1;
                    idSequence.Add(key, stable);
                }

                record.Set("id", JsonNumber.FromInt64(stable));
            }

            frames.Add(Scrubber.ScrubValue(frame, ctx, settings.CwdPathMode, settings.IdentityMode));
        }

        return string.Join('\n', frames.Select(JsJsonWriter.ToCompactJson)) + "\n";
    }

    /// <summary>
    /// 归一化会话 JSONL 日志。
    /// </summary>
    /// <param name="rawLog">原始会话 <c>.jsonl</c> 内容。</param>
    /// <param name="ctx">本次运行的易变值。</param>
    /// <param name="options">可选开关；<see langword="null"/> 等价于默认。</param>
    /// <returns>JSONL：每行一条紧凑记录，末尾带换行。</returns>
    /// <remarks>
    /// 归零的时钟：头部 <c>createdAt</c>；历史 packed 行的 <c>time0</c> 与 <c>data.dt</c>；
    /// 内嵌 Assistant 流的 <c>time</c> / <c>time0</c> / <c>dt</c>；<c>hook/result.durationMs</c>；
    /// <c>job/*</c> 的 <c>startedAt</c> / <c>finishedAt</c>；<c>goal/change</c> 的
    /// <c>createdAt</c> / <c>updatedAt</c>；<c>subagent/catalog.childCreatedAt</c>；
    /// <c>feedback/message-put</c> 的条目时钟。
    /// </remarks>
    public static string NormalizeSessionLog(
        string rawLog,
        NormalizeContext ctx,
        NormalizeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(rawLog);
        ArgumentNullException.ThrowIfNull(ctx);

        var settings = options ?? NormalizeOptions.Default;
        var lines = NonBlankLines(rawLog);
        var parsed = new List<JsonValue>(lines.Count);
        foreach (var line in lines)
        {
            parsed.Add(JsonValue.Parse(line));
        }

        var jobTokens = BuildJobTokens(parsed, rawLog, settings.IdentityMode);
        var records = new List<JsonValue>(parsed.Count);
        foreach (var raw in parsed)
        {
            var record = jobTokens.Count == 0
                ? raw
                : ReplaceJobTokens(raw, jobTokens);

            if (record is JsonObject instance)
            {
                NormalizeEventClocks(instance);
            }

            records.Add(Scrubber.ScrubValue(record, ctx, settings.CwdPathMode, settings.IdentityMode));
        }

        return string.Join('\n', records.Select(JsJsonWriter.ToCompactJson)) + "\n";
    }

    /// <summary>
    /// 归一化并投影持久化的会话 JSONL，得到可直接入库的夹具。
    /// </summary>
    /// <param name="rawLog">持久化或已投影的会话 JSONL。</param>
    /// <param name="ctx">本次运行的易变值。</param>
    /// <param name="options">可选开关；<see langword="null"/> 等价于默认。</param>
    /// <returns>归一化后的提交态会话快照 JSONL。</returns>
    /// <remarks>
    /// 组合三件事：普通日志归一化 → 请求头脱敏与持久化信封投影 → 按逻辑事件一行。
    /// 事件顺序与源事件引用关系保持不动，持久化刷新边界不再影响行布局。
    /// </remarks>
    public static string NormalizeSessionSnapshot(
        string rawLog,
        NormalizeContext ctx,
        NormalizeOptions? options = null) =>
        ProjectSessionSnapshot(ScrubSessionSnapshot(NormalizeSessionLog(rawLog, ctx, options)));

    /// <summary>
    /// 把每条 <c>system/message</c> 的提示正文换成 <c>{{system}}</c>。
    /// </summary>
    /// <param name="rawLog">原始会话 <c>.jsonl</c> 内容。</param>
    /// <returns>提示正文已记号化的 JSONL；其余行逐字节不变。</returns>
    /// <remarks>
    /// 只换第一个文本块的 <c>text</c>，位置与类型都保留——夹具仍然能显示"每个提示版本一个 system 节点"。
    /// 空的 <c>content</c>（没有系统提示）保持为空。变换幂等。
    /// </remarks>
    public static string ScrubSystemPrompts(string rawLog) =>
        ScrubModelRequestContent(rawLog, system: true, tools: false);

    /// <summary>
    /// 把请求头快照里的工具 schema 换成 <c>{{tools}}</c>，但保留字段存在性。
    /// </summary>
    /// <param name="rawLog">原始会话 <c>.jsonl</c> 内容。</param>
    /// <returns>schema 体量已记号化的 JSONL；系统提示正文保持原样。</returns>
    /// <remarks>
    /// 日志里**出现过 <c>developer/message</c>** 时只保留工具名，不整体记号化：
    /// 历史"新增了哪个工具"的引用要能继续核对。这条规则看着细，却是夹具能不能自解释的分界。
    /// </remarks>
    public static string ScrubToolSchemas(string rawLog) =>
        ScrubModelRequestContent(rawLog, system: false, tools: true);

    /// <summary>把提示正文与工具 schema 一起记号化。</summary>
    /// <param name="rawLog">原始会话 <c>.jsonl</c> 内容。</param>
    /// <returns>体量已记号化的 JSONL；无内容的行逐字节不变。</returns>
    public static string ScrubModelRequestBulk(string rawLog) =>
        ScrubModelRequestContent(rawLog, system: true, tools: true);

    /// <summary>
    /// 投影持久化日志，同时把提示正文与 schema 体量记号化。
    /// </summary>
    /// <param name="rawLog">持久化或已投影的会话 JSONL。</param>
    /// <returns>提交态快照 JSONL。</returns>
    /// <remarks>
    /// 头部行**逐字节**输出（不重新序列化）；正文行去掉持久化信封，
    /// 并展开 <c>sourceEventSeqs</c> 区间而不改变引用顺序。
    /// </remarks>
    /// <exception cref="SessionLogFixtureException">首条非空记录不是会话头。</exception>
    public static string ScrubSessionSnapshot(string rawLog)
    {
        ArgumentNullException.ThrowIfNull(rawLog);

        var scrubbed = ScrubModelRequestBulk(rawLog);
        var lines = JsText.SplitOnLineFeed(scrubbed);
        var output = new string[lines.Length];
        var recordIndex = 0;

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (JsText.IsBlank(line))
            {
                output[index] = line;
                continue;
            }

            var record = JsonValue.Parse(line);
            if (recordIndex++ == 0)
            {
                if (record is not JsonObject header || header.GetString("type") != "session")
                {
                    throw new SessionLogFixtureException(
                        "session snapshot must start with a session header");
                }

                output[index] = line;
                continue;
            }

            if (record is JsonObject body)
            {
                OmitFixtureEnvelope(body);
                if (body.ContainsKey("sourceEventSeqs"))
                {
                    body.Set("sourceEventSeqs", SeqRanges.Decode(body.Get("sourceEventSeqs")!));
                }

                NormalizeFeedbackClocks(body);
            }

            output[index] = JsJsonWriter.ToCompactJson(record);
        }

        return string.Join('\n', output);
    }

    /// <summary>
    /// 比较用：去掉会话头的代次字段，并可把某一原始代次的交付标记记号化。
    /// </summary>
    /// <param name="rawLog">会话记录或事件组成的紧凑 JSON 行。</param>
    /// <param name="sourceVersion">
    /// 严格校验过的原生写入器输出的原始代次；不给则只去掉头部 <c>version</c>。
    /// </param>
    /// <returns>比较用记录，头部代次已省略。</returns>
    /// <remarks>
    /// 迁移之后"产物是哪一代"本身不再是回归信号：迁移器的正确性由内容决定，不由版本号决定。
    /// 但**来源代次**仍是信号——所以显式给 <paramref name="sourceVersion"/> 时，
    /// 只有那一个代次的交付标记会被记号化，其它代次保持记录值。
    /// </remarks>
    public static string NormalizeSessionFormatMetadata(string rawLog, int? sourceVersion = null)
    {
        ArgumentNullException.ThrowIfNull(rawLog);

        var lines = JsText.SplitOnLineFeed(rawLog);
        var output = new string[lines.Length];
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (JsText.IsBlank(line))
            {
                output[index] = line;
                continue;
            }

            var record = JsonValue.Parse(line);
            if (record is not JsonObject instance)
            {
                output[index] = line;
                continue;
            }

            var type = instance.GetString("type");
            if (type == "session" && instance.ContainsKey("version"))
            {
                instance.Remove("version");
            }
            else if (sourceVersion is not null && type == "session-log-deepseek/delivery-accepted")
            {
                if (instance.Get("data") is not JsonObject data
                    || data.Get("sessionFormatVersion") is not JsonNumber version
                    || !TryParseNumber(version.RawText, out var actual)
                    || actual != sourceVersion.Value)
                {
                    output[index] = line;
                    continue;
                }

                data.Set(
                    "sessionFormatVersion",
                    new JsonString(NormalizationTokens.SourceSessionFormatVersion));
            }
            else
            {
                output[index] = line;
                continue;
            }

            output[index] = JsJsonWriter.ToCompactJson(instance);
        }

        return string.Join('\n', output);
    }

    /// <summary>
    /// 把生成的临时工作区存成 <c>{{cwd}}</c>，其余会话值原样保留。
    /// </summary>
    /// <param name="rawLog">原始或已做刷新稳定的会话 JSONL 夹具。</param>
    /// <returns>已知 cwd 拼写都变成 <c>{{cwd}}</c> 的紧凑 JSONL。</returns>
    /// <exception cref="SessionLogFixtureException">cwd 没有基名（无法记号化）。</exception>
    /// <remarks>
    /// 只用于**在平台临时根下创建**的工作区。用户显式搬走的工作区保留真实路径——
    /// 那条路径本身就是那次运行的语义信息。
    /// </remarks>
    public static string TokenizeSessionFixtureCwd(string rawLog)
    {
        ArgumentNullException.ThrowIfNull(rawLog);

        var lines = JsText.SplitOnLineFeed(rawLog);
        string? firstLine = null;
        foreach (var line in lines)
        {
            if (!JsText.IsBlank(line))
            {
                firstLine = line;
                break;
            }
        }

        var cwd = string.Empty;
        if (firstLine is not null && JsonValue.Parse(firstLine) is JsonObject header
            && header.GetString("cwd") is { } declared)
        {
            cwd = declared;
        }

        var basename = LastPathSegment(cwd);
        if (basename.Length == 0)
        {
            throw new SessionLogFixtureException(
                "acp-snapshot: cannot tokenize a cwd without a basename");
        }

        var ctx = NormalizeContext.ForCwd(cwd);
        var output = new string[lines.Length];
        for (var index = 0; index < lines.Length; index++)
        {
            output[index] = JsText.IsBlank(lines[index])
                ? lines[index]
                : JsJsonWriter.ToCompactJson(
                    Scrubber.TokenizeFixtureValue(JsonValue.Parse(lines[index]), ctx, basename));
        }

        return string.Join('\n', output);
    }

    /// <summary>
    /// 从会话日志里提取每个快照模式 spill 路径，按 spill 文件名索引。
    /// </summary>
    /// <param name="content">要扫描的原始会话日志文本。</param>
    /// <returns>文件名 → 完整匹配路径；同名多次出现时**最后一次胜**，位置留在首次出现处。</returns>
    /// <remarks>
    /// 刷新回写要靠它把 spill 路径在多次运行之间保持稳定，否则每次刷新都会重写一遍路径。
    /// </remarks>
    public static SnapshotSpillPathMap ExtractSnapshotSpillPaths(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var map = new SnapshotSpillPathMap();
        foreach (Match match in JsPatterns.SnapshotSpillPath.Matches(content))
        {
            map.Set(match.Groups[1].Value, match.Value);
        }

        return map;
    }

    // ── 内部实现 ───────────────────────────────────────────────────────────────────────────

    /// <summary>按 LF 切行并丢掉空行（与上游 <c>split('\n').filter(trim().length &gt; 0)</c> 一致）。</summary>
    internal static List<string> NonBlankLines(string text)
    {
        var lines = JsText.SplitOnLineFeed(text);
        var result = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            if (!JsText.IsBlank(line))
            {
                result.Add(line);
            }
        }

        return result;
    }

    /// <summary>取路径的最后一段（<c>cwd.split(/[\\/]/).at(-1)</c>）。</summary>
    internal static string LastPathSegment(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var index = path.LastIndexOfAny(['\\', '/']);
        return index < 0 ? path : path[(index + 1)..];
    }

    /// <summary>一次性记录层：把所有事件时钟归零、把 <c>sourceEventSeqs</c> 展开。</summary>
    private static void NormalizeEventClocks(JsonObject record)
    {
        var type = record.GetString("type");

        if (type == "session")
        {
            // 会话头没有以毫秒计的 time 语义，只有 createdAt；这里**不**碰 time。
            if (record.ContainsKey("createdAt"))
            {
                record.Set("createdAt", JsonNumber.Zero);
            }
        }
        else if (type is not null && PackedChunkRowTypes.Contains(type, StringComparer.Ordinal))
        {
            if (record.ContainsKey("time0"))
            {
                record.Set("time0", JsonNumber.Zero);
            }

            // 即使被投影的行省略了 time0 锚点，data.dt 的相对间隔也必须归零。
            if (record.Get("data") is JsonObject packed && packed.Get("dt") is JsonArray deltas)
            {
                ZeroAll(deltas);
            }
        }
        else if (record.ContainsKey("time"))
        {
            record.Set("time", JsonNumber.Zero);
        }

        if (type is "assistant/message" or "assistant/attempt"
            && record.Get("data") is JsonObject assistant
            && assistant.Get("stream") is JsonArray stream)
        {
            foreach (var member in stream.Items)
            {
                if (member is not JsonObject timed)
                {
                    continue;
                }

                if (timed.Get("time") is JsonNumber)
                {
                    timed.Set("time", JsonNumber.Zero);
                }

                if (timed.Get("time0") is JsonNumber)
                {
                    timed.Set("time0", JsonNumber.Zero);
                }

                if (timed.Get("dt") is JsonArray memberDeltas)
                {
                    ZeroAll(memberDeltas);
                }
            }
        }

        if (type == "hook/result" && record.Get("data") is JsonObject hook
            && hook.ContainsKey("durationMs"))
        {
            hook.Set("durationMs", JsonNumber.Zero);
        }

        NormalizeFeedbackClocks(record);

        if (type is "job/registered" or "job/settled" && record.Get("data") is JsonObject job)
        {
            if (job.ContainsKey("startedAt"))
            {
                job.Set("startedAt", JsonNumber.Zero);
            }

            if (job.ContainsKey("finishedAt"))
            {
                job.Set("finishedAt", JsonNumber.Zero);
            }
        }

        if (type == "goal/change" && record.Get("data") is JsonObject goal)
        {
            if (goal.ContainsKey("createdAt"))
            {
                goal.Set("createdAt", JsonNumber.Zero);
            }

            if (goal.ContainsKey("updatedAt"))
            {
                goal.Set("updatedAt", JsonNumber.Zero);
            }
        }

        if (type == "subagent/catalog" && record.Get("data") is JsonObject catalog
            && catalog.ContainsKey("childCreatedAt"))
        {
            catalog.Set("childCreatedAt", JsonNumber.Zero);
        }

        if (record.ContainsKey("sourceEventSeqs"))
        {
            record.Set("sourceEventSeqs", SeqRanges.Decode(record.Get("sourceEventSeqs")!));
        }
    }

    /// <summary>归一化服务端持有的反馈时钟，不碰用户书写的载荷。</summary>
    private static void NormalizeFeedbackClocks(JsonObject record)
    {
        if (record.GetString("type") != "feedback/message-put"
            || record.Get("data") is not JsonObject data
            || data.Get("item") is not JsonObject item)
        {
            return;
        }

        if (item.ContainsKey("createdAt"))
        {
            item.Set("createdAt", JsonNumber.Zero);
        }

        if (item.ContainsKey("updatedAt"))
        {
            item.Set("updatedAt", JsonNumber.Zero);
        }
    }

    /// <summary>
    /// 收集作业 id → <c>{{id:N}}</c> 的映射。
    /// </summary>
    /// <remarks>
    /// 两处细节不能省：① 已经出现在原文里的 <c>{{id:N}}</c> 是**保留**编号，必须跳过；
    /// ② 只认"含 UUID 片段或以 16 位十六进制结尾"的 id——其它 id 是人类可读名，不是易变值，
    /// 换了反而丢掉语义。
    /// </remarks>
    private static List<KeyValuePair<string, string>> BuildJobTokens(
        List<JsonValue> parsed,
        string rawLog,
        IdentityMode identityMode)
    {
        var tokens = new List<KeyValuePair<string, string>>();
        if (identityMode != IdentityMode.Legacy)
        {
            return tokens;
        }

        var reserved = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in JsPatterns.ReservedIdToken.Matches(rawLog))
        {
            reserved.Add(match.Value);
        }

        var next = 1;
        foreach (var record in parsed)
        {
            if (record is not JsonObject instance
                || instance.GetString("type") is not ("job/registered" or "job/settled")
                || instance.Get("data") is not JsonObject data
                || data.GetString("jobId") is not { } jobId)
            {
                continue;
            }

            if (!JsPatterns.Uuid.IsMatch(jobId) && !JsPatterns.ShortJobId.IsMatch(jobId))
            {
                continue;
            }

            if (tokens.Any(pair => string.Equals(pair.Key, jobId, StringComparison.Ordinal)))
            {
                continue;
            }

            string token;
            do
            {
                token = $"{{{{id:{next++}}}}}";
            }
            while (reserved.Contains(token));

            tokens.Add(new KeyValuePair<string, string>(jobId, token));
        }

        return tokens;
    }

    /// <summary>递归替换作业 id。</summary>
    private static JsonValue ReplaceJobTokens(
        JsonValue value,
        List<KeyValuePair<string, string>> tokens)
    {
        switch (value)
        {
            case JsonString text:
            {
                var output = text.Value;
                foreach (var pair in tokens)
                {
                    output = JsText.ReplaceAll(output, pair.Key, pair.Value);
                }

                return new JsonString(output);
            }

            case JsonArray array:
            {
                var items = new List<JsonValue>(array.Count);
                foreach (var item in array.Items)
                {
                    items.Add(ReplaceJobTokens(item, tokens));
                }

                return new JsonArray(items);
            }

            case JsonObject instance:
            {
                var output = JsonObject.Create();
                foreach (var member in instance.Members)
                {
                    output.Set(member.Key, ReplaceJobTokens(member.Value, tokens));
                }

                return output;
            }

            default:
                return value;
        }
    }

    /// <summary>去掉持久化信封字段（<c>seq</c> / <c>time</c> / <c>seq0</c> / <c>time0</c>）。</summary>
    private static void OmitFixtureEnvelope(JsonObject record)
    {
        record.Remove("seq");
        record.Remove("time");
        record.Remove("seq0");
        record.Remove("time0");
    }

    /// <summary>投影成"一条事件一行"，独立于持久化刷新边界。</summary>
    private static string ProjectSessionSnapshot(string rawLog)
    {
        var lines = NonBlankLines(rawLog);

        // 上游写的是 [header, ...body, ''].join('\n')：没有非空行时 header 为 undefined，
        // 拼出来正好是一个换行。这里照抄这个退化结果，免得空输入在比较里凭空"多一行"或"少一行"。
        if (lines.Count == 0)
        {
            return "\n";
        }

        var builder = new StringBuilder();
        builder.Append(lines[0]);
        for (var index = 1; index < lines.Count; index++)
        {
            var record = JsonValue.Parse(lines[index]);
            if (record is JsonObject instance)
            {
                OmitFixtureEnvelope(instance);
            }

            builder.Append('\n').Append(JsJsonWriter.ToCompactJson(record));
        }

        builder.Append('\n');
        return builder.ToString();
    }

    /// <summary>把选定的模型请求载荷做记号化替换。</summary>
    private static string ScrubModelRequestContent(string rawLog, bool system, bool tools)
    {
        ArgumentNullException.ThrowIfNull(rawLog);

        var lines = JsText.SplitOnLineFeed(rawLog);
        var records = new JsonValue?[lines.Length];
        for (var index = 0; index < lines.Length; index++)
        {
            records[index] = JsText.IsBlank(lines[index]) ? null : JsonValue.Parse(lines[index]);
        }

        // 只要日志里出现过 developer 消息，工具名就要留着——否则"历史新增了哪个工具"无从核对。
        var retainToolNames = records.Any(
            record => record is JsonObject instance && instance.GetString("type") == "developer/message");

        var output = new string[lines.Length];
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            output[index] = line;

            if (records[index] is not JsonObject record
                || record.Get("data") is not JsonObject data)
            {
                continue;
            }

            var type = record.GetString("type");
            if (system && type == "system/message")
            {
                if (SystemPromptBlock(data) is not { } block)
                {
                    continue;
                }

                block.Set("text", new JsonString(NormalizationTokens.System));
                output[index] = JsJsonWriter.ToCompactJson(record);
            }
            else if (tools && type == "request/header")
            {
                if (data.Get("header") is not JsonObject header || !header.ContainsKey("tools"))
                {
                    continue;
                }

                header.Set("tools", ResolveTools(header.Get("tools"), retainToolNames));
                output[index] = JsJsonWriter.ToCompactJson(record);
            }
        }

        return string.Join('\n', output);
    }

    /// <summary>取 <c>system/message</c> 载荷的第一个文本块；没有则返回 <see langword="null"/>。</summary>
    private static JsonObject? SystemPromptBlock(JsonObject data)
    {
        if (data.Get("message") is not JsonObject message
            || message.Get("content") is not JsonArray content
            || content.Count == 0)
        {
            return null;
        }

        return content[0] is JsonObject block && block.Get("text") is JsonString ? block : null;
    }

    /// <summary>
    /// 决定 <c>tools</c> 字段写成什么。
    /// </summary>
    /// <remarks>
    /// 保留工具名时上游写的是 <c>tool.name</c>：若某个元素既不是字符串也没有 <c>name</c>，
    /// JS 得到 <c>undefined</c>，而 <c>JSON.stringify</c> 在**数组**里把 <c>undefined</c> 写成
    /// <c>null</c>。这里显式给 <see cref="JsonNull"/> 而不是跳过，正是为了那一处 <c>null</c>。
    /// </remarks>
    private static JsonValue ResolveTools(JsonValue? tools, bool retainToolNames)
    {
        if (!retainToolNames || tools is not JsonArray items)
        {
            return new JsonString(NormalizationTokens.Tools);
        }

        var names = new List<JsonValue>(items.Count);
        foreach (var tool in items.Items)
        {
            names.Add(tool switch
            {
                JsonString text => text,
                JsonObject instance => instance.Get("name") ?? JsonNull.Instance,
                _ => JsonNull.Instance,
            });
        }

        return new JsonArray(names);
    }

    private static void ZeroAll(JsonArray deltas)
    {
        for (var index = 0; index < deltas.Count; index++)
        {
            deltas.Set(index, JsonNumber.Zero);
        }
    }

    private static bool TryParseNumber(string rawText, out double value) =>
        double.TryParse(
            rawText,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out value);
}
