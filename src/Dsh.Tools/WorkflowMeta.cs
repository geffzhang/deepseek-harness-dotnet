using System.Text.Json.Nodes;

namespace Dsh.Tools;

/// <summary>workflow 领域的错误（上游 <c>@deepseek-ai/dsh-workflow</c> 的 <c>WorkflowError</c>）。</summary>
/// <param name="Message">面向人的说明。</param>
/// <param name="Code">稳定的错误码（如 <c>META_INVALID</c>）。</param>
/// <param name="Fatal">组合器是否必须重新抛出，而不是把条目映射为 null。</param>
public sealed class WorkflowError(string message, string code, bool fatal = true) : Exception(message)
{
    /// <summary>稳定的错误码。</summary>
    public string Code { get; } = code;

    /// <summary>组合器是否必须重新抛出。</summary>
    public bool Fatal { get; } = fatal;

    /// <summary>错误类型在诊断里呈现的名字。</summary>
    public string Name => "WorkflowError";
}

/// <summary>一条工作流阶段（上游 <c>WorkflowPhase</c>）。</summary>
/// <param name="Title">阶段标题（非空）。</param>
/// <param name="Detail">补充说明；缺席为 <see langword="null"/>。</param>
/// <param name="Provider">指定 provider；缺席为 <see langword="null"/>。</param>
/// <param name="Model">指定模型；缺席为 <see langword="null"/>。</param>
public sealed record WorkflowPhase(string Title, string? Detail = null, string? Provider = null, string? Model = null);

/// <summary>校验后、规范化的工作流元数据（上游 <c>WorkflowMeta</c>）。</summary>
/// <param name="Name">名称（非空）。</param>
/// <param name="Description">描述（非空）。</param>
/// <param name="WhenToUse">适用场景；缺席为 <see langword="null"/>。</param>
/// <param name="Phases">阶段列表；缺席为 <see langword="null"/>（与"空数组"不同）。</param>
public sealed record WorkflowMeta(
    string Name,
    string Description,
    string? WhenToUse = null,
    IReadOnlyList<WorkflowPhase>? Phases = null);

/// <summary>
/// 工作流元数据校验（上游 <c>workflow/workflow-ptc/src/meta.ts</c> 的 <c>validateMeta</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 校验的是"调用方给的数据"，不是脚本。</b> 元数据以 schema 检过的 JSON 数据形式到来，
/// 从不求值；模型写的 JS 只在受限的 PTC 进程里跑。
/// <para>
/// <b>⚠️ 未知字段按名字拒绝，不是"接受后忽略"。</b> 拼错的 <c>whenToUse</c> 被静静忽略会让作者
/// 以为它生效了——所以 <c>meta.color is not a recognized field</c> 这类消息必须带上字段名。
/// </para>
/// <para>
/// <b>⚠️ 一次抛出要列全所有违规，不是只报第一条。</b> 作者改一次就该看到全部问题，而不是修一条
/// 再撞下一条。违规按字段遍历顺序收集、用 <c>"; "</c> 连接。
/// </para>
/// <para>
/// <b>⚠️ 返回值是规范化副本，绝不别名调用方对象。</b> 上游判据专门钉"改了输入不影响结果"——
/// 别名会让引擎在别处被外部改动影响。
/// </para>
/// </remarks>
public static class WorkflowMetaValidator
{
    private static readonly string[] KnownMetaFields = ["name", "description", "whenToUse", "phases"];
    private static readonly string[] KnownPhaseFields = ["title", "detail", "provider", "model"];

    /// <summary>校验调用方给的元数据；任何违规一次列全并抛 <c>META_INVALID</c>。</summary>
    /// <param name="value">开始请求里的元数据（按契约是普通 JSON 数据）。</param>
    /// <returns>由校验过的字段重建的规范化元数据。</returns>
    /// <exception cref="WorkflowError">形状不合契约；<see cref="WorkflowError.Code"/> 为 <c>META_INVALID</c>。</exception>
    public static WorkflowMeta Validate(JsonNode? value)
    {
        var (meta, violations) = ValidateShape(value);
        if (meta is null)
        {
            throw new WorkflowError($"invalid meta: {string.Join("; ", violations)}", "META_INVALID");
        }

        return meta;
    }

    private static (WorkflowMeta? Meta, List<string> Violations) ValidateShape(JsonNode? value)
    {
        var violations = new List<string>();
        if (value is not JsonObject record)
        {
            // null / 字符串 / 数组 / 标量 都落到这里。
            return (null, ["meta must be an object"]);
        }

        foreach (var pair in record)
        {
            if (!KnownMetaFields.Contains(pair.Key, StringComparer.Ordinal))
            {
                violations.Add($"meta.{pair.Key} is not a recognized field (name/description/whenToUse/phases)");
            }
        }

        if (!IsNonEmptyString(record, "name")) violations.Add("meta.name must be a non-empty string");
        if (!IsNonEmptyString(record, "description")) violations.Add("meta.description must be a non-empty string");
        if (record.TryGetPropertyValue("whenToUse", out var whenToUse) && whenToUse is not JsonValue)
        {
            violations.Add("meta.whenToUse must be a string");
        }
        else if (whenToUse is JsonValue whenValue && !TryGetString(whenValue, out _))
        {
            violations.Add("meta.whenToUse must be a string");
        }

        var phases = new List<WorkflowPhase>();
        if (record.TryGetPropertyValue("phases", out var phasesNode) && phasesNode is not null)
        {
            if (phasesNode is not JsonArray phaseArray)
            {
                violations.Add("meta.phases must be an array");
            }
            else
            {
                for (var index = 0; index < phaseArray.Count; index += 1)
                {
                    var phase = phaseArray[index];
                    if (phase is not JsonObject entry)
                    {
                        violations.Add($"meta.phases[{index}] must be an object");
                        continue;
                    }

                    foreach (var pair in entry)
                    {
                        if (!KnownPhaseFields.Contains(pair.Key, StringComparer.Ordinal))
                        {
                            violations.Add($"meta.phases[{index}].{pair.Key} is not a recognized field");
                        }
                    }

                    if (!IsNonEmptyString(entry, "title"))
                    {
                        violations.Add($"meta.phases[{index}].title must be a non-empty string");
                    }

                    if (entry.TryGetPropertyValue("detail", out var detail) && detail is not null
                        && (detail is not JsonValue detailValue || !TryGetString(detailValue, out _)))
                    {
                        violations.Add($"meta.phases[{index}].detail must be a string");
                    }

                    if (entry.TryGetPropertyValue("provider", out var provider) && provider is not null
                        && (provider is not JsonValue providerValue || !TryGetString(providerValue, out _)))
                    {
                        violations.Add($"meta.phases[{index}].provider must be a string");
                    }

                    if (entry.TryGetPropertyValue("model", out var model) && model is not null
                        && (model is not JsonValue modelValue || !TryGetString(modelValue, out _)))
                    {
                        violations.Add($"meta.phases[{index}].model must be a string");
                    }

                    if (violations.Count == 0)
                    {
                        phases.Add(new WorkflowPhase(
                            GetString(entry, "title")!,
                            GetOptionalString(entry, "detail"),
                            GetOptionalString(entry, "provider"),
                            GetOptionalString(entry, "model")));
                    }
                }
            }
        }

        if (violations.Count > 0) return (null, violations);

        return (new WorkflowMeta(
            GetString(record, "name")!,
            GetString(record, "description")!,
            GetOptionalString(record, "whenToUse"),
            record.ContainsKey("phases") ? phases : null), violations);
    }

    private static bool IsNonEmptyString(JsonObject record, string key) =>
        record.TryGetPropertyValue(key, out var node)
        && node is JsonValue value
        && TryGetString(value, out var text)
        && text.Length > 0;

    private static string? GetString(JsonObject record, string key) =>
        record.TryGetPropertyValue(key, out var node) && node is JsonValue value && TryGetString(value, out var text)
            ? text
            : null;

    private static string? GetOptionalString(JsonObject record, string key) =>
        record.TryGetPropertyValue(key, out var node) && node is JsonValue value && TryGetString(value, out var text)
            ? text
            : null;

    /// <summary>从 <see cref="JsonValue"/> 取字符串；非字符串返回 <see langword="false"/>。</summary>
    private static bool TryGetString(JsonValue value, out string text)
    {
        if (value.TryGetValue<System.Text.Json.JsonElement>(out var element))
        {
            if (element.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                text = element.GetString()!;
                return true;
            }

            text = string.Empty;
            return false;
        }

        if (value.TryGetValue<string>(out var direct))
        {
            text = direct;
            return true;
        }

        text = string.Empty;
        return false;
    }
}
